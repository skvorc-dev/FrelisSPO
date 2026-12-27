using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// ReloadObject and the space-wide Refresh (P1.F5.5, D-80, D-106, D-110): read first, then discard and apply.
internal sealed partial class SpoObjectSpace
{
    public void ReloadObject(SPOLiteObject obj) => ReloadCoreAsync(false, obj, default).GetAwaiter().GetResult();

    public Task ReloadObjectAsync(SPOLiteObject obj, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obj);
        cancellationToken.ThrowIfCancellationRequested();
        return ReloadCoreAsync(true, obj, cancellationToken);
    }

    public void Refresh() => RefreshCoreAsync(false, default).GetAwaiter().GetResult();

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RefreshCoreAsync(true, cancellationToken);
    }

    /// <summary>
    /// Reads the object's row by key, past the identity map, and only then drops the object's changes and applies the row.
    /// </summary>
    /// <remarks>
    /// A cancelled or failed read leaves the object exactly as it was. A row that is gone, or soft-deleted and so not visible, is
    /// SPO1092: the changes are dropped then and the object leaves the ObjectSpace. A new object has no row (SPO1093) and stays as
    /// it is. The row is applied while loading, so <c>OnLoading</c> and <c>OnLoaded</c> run again and the version is the row's.
    /// A "commit" kind of call for the rules of D-123: refused from every hook (SPO1085).
    /// </remarks>
    private async Task ReloadCoreAsync(bool async, SPOLiteObject obj, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Commit, "ReloadObject");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "ReloadObjectAsync").ConfigureAwait(false);
            CheckLink();
            if (parent is null)
                await EnsureOpenAsync(async, ct);
            var tracked = TrackedOf(obj);
            var info = tracked.Info;
            if (tracked.IsNew)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ReloadNewObject, CoreMessages.ObjectSpaceReloadNewObject(info.Metadata.ClrName));

            // A nested ObjectSpace copies again what an ancestor holds, with no statement (D-82, card P1.F5b.3); only an object that none
            // holds is read from the database.
            if (tracked is NestedTracked copy && HeldAbove(copy, out var from))
            {
                if (from is null)
                {
                    LeaveBecauseRowIsGone(copy);
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.ReloadRowGone, CoreMessages.ObjectSpaceReloadRowGone(info.Metadata.ClrName), copy.Key);
                }
                var unmarking = WatchesHiddenReferences && (copy.PendingDelete || cascaded is not null) ? MarkedForDelete() : null;
                var restored = CopyAgain(copy, from, unmarking);
                RaiseReloadPropertyChanges(copy.Entity, restored);
                TellReloaded(copy.Entity);
                return;
            }
            // Card P1.F5b.4: nothing of a non-persistent class is stored, so only an ancestor can hold a newer copy.
            if (info.IsNonPersistent)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentNotQueryable, CoreMessages.ObjectSpaceNonPersistentNotQueryable(info.Metadata.ClrName));
            if (parent is not null)
                await EnsureOpenAsync(async, ct);

            TraceAs(Diagnostics.SpoTraceOperation.Get, info);
            IReadOnlyList<object?>? row;
            Guid? loadedCompany = null;
            if (remote is not null)
                row = await ReadRemoteRowAsync(async, info, tracked.Key, ct);
            else
            {
                IReadOnlyList<object?>? stored;
                if (NeedsRowCompanyForReadAudit(info))
                    (stored, loadedCompany) = async ? await rowScope.ReadRowWithCompanyAsync(connection, info.Table, tracked.Key, ct) : rowScope.ReadRowWithCompany(connection, info.Table, tracked.Key);
                else
                    stored = async ? await rowScope.ReadRowAsync(connection, info.Table, tracked.Key, ct) : rowScope.ReadRow(connection, info.Table, tracked.Key);
                await OpenRowAsync(async, info, stored, ct); // D-93, card P1.F16.4
                row = RowOf(info, stored);
            }
            if (row is null || !IsVisible(tracked, row))
            {
                LeaveBecauseRowIsGone(tracked);
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ReloadRowGone, CoreMessages.ObjectSpaceReloadRowGone(info.Metadata.ClrName), tracked.Key);
            }
            if (loadedCompany is { } company)
                CompaniesW.AddOrUpdate(tracked.Entity, company);

            if (AuditsReads(info) && Audit.AuditEntryBuilder.KeyTextOf(info, tracked.Entity) is { } readKey)
                await RecordSingleRowReadAuditAsync(async, info, "refresh", readKey, loadedCompany ?? KnownRowCompany(info, tracked.Entity), ct);
            var marked = WatchesHiddenReferences && (tracked.PendingDelete || cascaded is not null) ? MarkedForDelete() : null;
            RefreshFromRow(tracked, row, marked);
            // D-180: a row that names another target leaves the reference unloaded; its field is filled again.
            if (Fills(info))
                await FillAtLoadAsync(async, [tracked.Entity], ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    private List<(SPOLiteObject Entity, List<string> Names)>? RepairReferencesAfterReload(List<Tracked>? marked)
    {
        if (marked is null)
            return null;
        List<(SPOLiteObject Entity, List<string> Names)>? restored = null;
        ResolveReferencesToUnmarked(marked, ref restored);
        return restored;
    }

    // The row of a tracked object is gone, or hidden: the object leaves the ObjectSpace, and the state events say so.
    private void LeaveBecauseRowIsGone(Tracked tracked)
    {
        ForgetCascadesOf(tracked);
        var names = LeaveSpace(tracked);
        Note(SpoObjectsChangeKind.Removed, tracked.Entity);
        Raise(tracked.Entity, names);
        RaiseStateChanges();
    }

    // A tracked object takes the values of its row, read just now (ReloadObject, and GetForUpdate for an object without changes).
    private void RefreshFromRow(Tracked tracked, IReadOnlyList<object?> row, List<Tracked>? marked = null)
    {
        // D-83: the reloaded object's collections are the database's again (unloaded until the next load), and a reference
        // whose key the row changed moves the object between the loaded collections of the old and the new target.
        var targets = ReferenceTargets(tracked);
        var undeleted = tracked.PendingDelete;
        var restored = ApplyRow(tracked, row, marked);
        try
        {
            RunReloadedHook(tracked);
        }
        finally
        {
            UnloadCollections(tracked);
            Ungroup(tracked); // loaded on its own now: its next lazy load is for it alone (D-83)
            FollowReloadedReferences(tracked, targets);
            if (undeleted)
                RejoinUndeleted(tracked);
            // A row a nested ObjectSpace read itself again: what it saw of its ancestors before means nothing now.
            if (tracked is NestedTracked copy)
                (copy.Source, copy.Stamp, copy.Seen) = (null, 0, null);
            RaiseReloadPropertyChanges(tracked.Entity, restored);
        }
        TellReloaded(tracked.Entity);
    }

    private static void RaiseReloadPropertyChanges(SPOLiteObject entity, List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        RaisePropertiesChanged(restored);
        entity.SpoRaisePropertyChanged(string.Empty);
    }

    private void TellReloaded(SPOLiteObject entity)
    {
        if (ObjectReloaded is { } reloaded)
        {
            eventArgsCreated++;
            Notify(reloaded, new SpoObjectEventArgs(entity), "ObjectReloaded");
        }
        RaiseStateChanges();
    }

    /// <summary>
    /// The whole ObjectSpace: every pending change is discarded and every tracked stored object is read again, one keyed query per
    /// entity type, in chunks under the provider's parameter limit.
    /// </summary>
    /// <remarks>
    /// All rows are read before anything is touched, so a cancelled or failed refresh leaves every object as it was. Then new objects
    /// leave the ObjectSpace and delete marks are cleared (as on <c>Rollback</c>), each row is applied with the loading hooks, and a
    /// tracked object whose row is gone leaves the ObjectSpace without an error: one missing row does not stop the refresh of a list.
    /// </remarks>
    private async Task RefreshCoreAsync(bool async, CancellationToken ct)
    {
        var nested = Enter(CallKind.Commit, "Refresh");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "RefreshAsync").ConfigureAwait(false);
            CheckLink();
            if (parent is null)
                await EnsureOpenAsync(async, ct);
            Notify(Refreshing, "Refreshing");

            // Phase 1: read. Nothing in memory changes here.
            var stored = new Dictionary<EntityInfo, List<Tracked>>();
            Dictionary<Tracked, Tracked?>? above = null; // what a nested ObjectSpace copies again from its ancestors; null when it is gone there
            foreach (var tracked in map.Values)
                if (!tracked.IsNew)
                {
                    if (tracked is NestedTracked copy && HeldAbove(copy, out var from))
                    {
                        (above ??= [])[tracked] = from;
                        continue;
                    }
                    if (tracked.Info.IsNonPersistent)
                        continue; // nothing of it is stored: a refresh leaves it as it is (card P1.F5b.4)
                    if (!stored.TryGetValue(tracked.Info, out var ofType))
                        stored[tracked.Info] = ofType = [];
                    ofType.Add(tracked);
                }

            if (parent is not null && stored.Count > 0)
                await EnsureOpenAsync(async, ct);

            var rows = new Dictionary<Tracked, IReadOnlyList<object?>>();
            foreach (var (info, ofType) in stored)
            {
                var keyColumn = info.Table.Columns[info.KeyColumns[0]].Name;
                var perBatch = remote is not null ? Math.Max(1, RemoteSession!.Limits.MaxInItems)
                    : Math.Min(Math.Max(1, model.MaxParameters), KeysPerStatement(new SpoQuery(info.Table, null, [], null, null)));
                var byKey = new Dictionary<SpoKeyValue, Tracked>(ofType.Count);
                List<object>? auditRows = AuditsReads(info) ? [] : null;
                foreach (var tracked in ofType)
                    byKey[tracked.Key] = tracked;
                for (var start = 0; start < ofType.Count; start += perBatch)
                {
                    Checkpoint(ct); // a statement boundary (D-81)
                    if (remote is not null)
                    {
                        foreach (var (owner, row) in await RefreshRemoteAsync(async, info, ofType.Skip(start).Take(perBatch).Select(static t => t.Key).ToList(), byKey, ct))
                            rows[owner] = row;
                        continue;
                    }
                    TraceAs(Diagnostics.SpoTraceOperation.Query, info);
                    var keys = new List<IReadOnlyList<object>>(Math.Min(perBatch, ofType.Count - start));
                    for (var i = start; i < ofType.Count && i < start + perBatch; i++)
                        keys.Add([ofType[i].Key.ValueAt(0)]);
                    // No soft-delete filter in SQL: whether a deleted row is visible depends on how its object was loaded.
                    var query = new SpoQuery(info.Table, new SpoKeyInPredicate([keyColumn], keys), [new SpoOrdering(keyColumn, false)], null, null);
                    var reread = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
                    await OpenRowsAsync(async, info, reread, ct); // D-93, card P1.F16.4
                    foreach (var read in reread)
                        if (RowOf(info, read) is { } row && byKey.TryGetValue(info.KeyOf(row), out var owner))
                        {
                            rows[owner] = row;
                            if (auditRows is not null && IsVisible(owner, row))
                                auditRows.Add(owner.Entity);
                        }
                }
                if (auditRows is { Count: > 0 })
                    await RecordEntityListReadAuditAsync(async, info, "refresh", null, auditRows, ct);
            }

            // Phase 2: discard and apply. No statement runs from here on.
            DropLoadGroups(); // the lists of the loads before the refresh batch nothing any more (D-83)
            linkChanges = null; // every pending change is discarded, and every collection is unloaded below
            loadedWithout = null;
            List<(SPOLiteObject Entity, List<string>? Names)>? gone = null;
            List<(SPOLiteObject Entity, List<(SPOLiteObject Entity, List<string> Names)>? Restored)>? reloaded = null;
            try
            {
                foreach (var tracked in map.Values.ToArray())
                {
                    if (tracked.IsNew)
                    {
                        Forget(tracked);
                        Note(SpoObjectsChangeKind.Removed, tracked.Entity);
                    }
                    else if (tracked.Info.IsNonPersistent && !(above is not null && above.TryGetValue(tracked, out var heldAbove) && heldAbove is not null))
                        continue;
                    else if (above is not null && above.TryGetValue(tracked, out var from) && from is not null)
                        (reloaded ??= []).Add((tracked.Entity, CopyAgain((NestedTracked)tracked, from))); // Safe: only copies were put there.
                    else if (rows.TryGetValue(tracked, out var row) && IsVisible(tracked, row))
                    {
                        var restored = ApplyRow(tracked, row);
                        (reloaded ??= []).Add((tracked.Entity, restored));
                        try
                        {
                            RunReloadedHook(tracked);
                        }
                        finally
                        {
                            UnloadCollections(tracked); // every collection is what the database says again (D-83)
                            if (tracked is NestedTracked copy)
                                (copy.Source, copy.Stamp, copy.Seen) = (null, 0, null);
                        }
                    }
                    else
                    {
                        (gone ??= []).Add((tracked.Entity, LeaveSpace(tracked)));
                        Note(SpoObjectsChangeKind.Removed, tracked.Entity);
                    }
                }
                retiredKeys.Clear();
                PruneMovedReferences();
                cascaded = null;
                ReleasedFiles = null;
            }
            finally
            {
                if (reloaded is not null)
                    foreach (var (entity, restored) in reloaded)
                        RaiseReloadPropertyChanges(entity, restored);
                if (gone is not null)
                    foreach (var (entity, names) in gone)
                        Raise(entity, names);
                RaiseStateChanges();
            }
            // D-180: a row that names another target leaves the reference unloaded; the fields of every tracked object are filled again.
            if (FillsRelated)
                await FillAtLoadAsync(async, [.. map.Values.Where(static t => t.Info.FillReferences.Length > 0).Select(static t => (object)t.Entity)], ct);
            if (Refreshed is { } refreshed)
            {
                eventArgsCreated++;
                Notify(refreshed, new SpoRefreshedEventArgs(gone is null ? [] : gone.ConvertAll(static g => g.Entity)), "Refreshed");
            }
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    // A soft-deleted row is visible only to an object that was loaded as deleted (IncludeDeleted); to any other it is gone.
    private static bool IsVisible(Tracked tracked, IReadOnlyList<object?> row)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        if (!info.HasSoftDelete || row[info.IsDeletedColumn] is not true)
            return true;
        return entity.SpoHasSystemFields && entity.SystemIsDeleted;
    }

    /// <summary>
    /// Applies a freshly read row to a tracked object: its changes and its delete mark are dropped, the row is written while loading
    /// (the setters only store), and the loading hooks run again. The loaded values are the new baseline.
    /// </summary>
    private List<(SPOLiteObject Entity, List<string> Names)>? ApplyRow(Tracked tracked, IReadOnlyList<object?> row, List<Tracked>? marked = null)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var hooks = HooksOf(info) & SpoHookMask.OnLoading;
        entity.SpoBeginLoading();
        try
        {
            if (hooks != 0)
                RunLoadHook(entity, hooks & SpoHookMask.OnLoading, detachOnFailure: false);
            NoteReload(info, entity); // in front of the write: a row applied only in part was written too
            WriteRow(info, entity, row);
        }
        catch
        {
            // The row was not applied (a hook or a value conversion threw): the object is out of loading with its changes as they were.
            entity.SpoAbortLoading();
            throw;
        }
        entity.SpoEndLoading();
        if (tracked.PendingDelete)
            Note(SpoObjectsChangeKind.Undeleted, entity);
        (tracked.PendingDelete, tracked.Purge, tracked.PendingRestore) = (false, false, false);
        ForgetCascadesOf(tracked);
        if (tracked is NestedTracked copy)
            copy.PendingCompany = null;
        return RepairReferencesAfterReload(marked);
    }

    private void RunReloadedHook(Tracked tracked)
    {
        if ((HooksOf(tracked.Info) & SpoHookMask.OnLoaded) != 0)
            RunLoadHook(tracked.Entity, SpoHookMask.OnLoaded, detachOnFailure: false);
    }

    // A reload writes every column of the row past the setters, so each slot takes a new change version (D-82, card P1.F5b.2a).
    private static void NoteReload(EntityInfo info, SPOLiteObject entity)
    {
        foreach (var slot in info.Slots(entity))
            if (slot >= 0)
                entity.SpoNoteWrite(slot);
    }

    /// <summary>
    /// A stored object leaves the ObjectSpace because its row is gone: its changes are dropped (the old values come back), it is no
    /// longer in the identity map and belongs to no ObjectSpace. Returns the restored property names, for the notifications.
    /// </summary>
    private List<string>? LeaveSpace(Tracked tracked)
    {
        (tracked.PendingDelete, tracked.Purge, tracked.PendingRestore) = (false, false, false);
        var names = RestoreOldValues(tracked);
        LeaveCollections(tracked); // after the old values are back: it leaves the collection of the object it refers to (D-83)
        ForgetLinks(tracked);
        Ungroup(tracked);
        map.Remove((tracked.Info.Identity, tracked.Key));
        tracked.Forgotten = true;
        tracked.Entity.SpoDetach();
        return names;
    }

    private static void Raise(SPOLiteObject entity, List<string>? names)
    {
        if (names is null)
            return;
        foreach (var name in names)
            entity.SpoRaisePropertyChanged(name);
    }
}
