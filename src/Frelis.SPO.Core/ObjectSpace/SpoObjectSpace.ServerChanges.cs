using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    // D-80, card P1.F11.2a: what the server side of a commit (or of a whole block) changed. Only exists while a server-change sink is
    // registered, or while a server applies a change set (card P1.F26.6, SpoObjectSpace.ServerApply.cs); otherwise the field stays null and
    // the commit path does nothing extra.
    private sealed class ServerCapture
    {
        /// <summary>The objects whose slot writes are being recorded.</summary>
        public List<SPOLiteObject> Objects { get; } = [];

        /// <summary>Objects a server hook created: they have no mask, and their entry lists every field.</summary>
        public HashSet<SPOLiteObject> Created { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private ServerCapture? serverCapture;

    // The baseline: the saving passes are settled and the server phase has not begun. From here on every real slot write of an object
    // of the commit sets its bit in the third mask. An object that already has one (an earlier commit of the block) keeps it.
    private void BeginServerCapture()
    {
        if (model.ServerChangeSinks.Count == 0)
            return;
        var capture = serverCapture ??= new ServerCapture();
        for (var i = 0; i < added.Count; i++)
            Begin(capture, added[i]);
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.SkipsDatabase && IsPending(tracked))
                Begin(capture, tracked);

        static void Begin(ServerCapture capture, Tracked tracked)
        {
            if (tracked.SkipsDatabase || tracked.Entity.SpoHasServerCapture || capture.Created.Contains(tracked.Entity))
                return;
            tracked.Entity.SpoBeginServerCapture();
            capture.Objects.Add(tracked.Entity);
        }
    }

    // An object this commit inserted that was never captured was created behind the baseline, by a server hook.
    private void NoteServerCreated(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written)
    {
        if (serverCapture is not { } capture)
            return;
        for (var i = 0; i < written.Count; i++)
            if (written[i].Operation == SpoChangeOperation.Added && !written[i].Tracked.Entity.SpoHasServerCapture)
                capture.Created.Add(written[i].Tracked.Entity);
    }

    private void EndServerCapture()
    {
        if (serverCapture is not { } capture)
            return;
        foreach (var entity in capture.Objects)
            entity.SpoEndServerCapture();
        serverCapture = null;
    }

    // Behind the commit, before the hooks: builds the entries from the objects' current values, hands them to the sinks, ends the capture.
    private void TellServerChanges(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written, ref List<Exception>? failures)
    {
        if (serverCapture is null)
            return;
        // A server apply (card P1.F26.6) captures without a sink and has read its answer inside the commit: nothing to tell.
        if (model.ServerChangeSinks.Count == 0)
        {
            EndServerCapture();
            return;
        }
        List<SpoServerChangeEntry>? entries = null;
        try
        {
            entries = BuildServerEntries(written);
        }
#pragma warning disable CA1031 // a filter that throws is reported with the other after-commit failures (D-124)
        catch (Exception ex)
#pragma warning restore CA1031
        {
            (failures ??= []).Add(ex);
        }
        finally
        {
            EndServerCapture();
        }
        if (entries is null)
            return;
        var changes = new SpoServerChanges(entries);
        var outer = BeginUserCode(UserCode.AfterCommit, "ISpoServerChangeSink.ServerChanged");
        try
        {
            foreach (var sink in model.ServerChangeSinks)
                try
                {
                    sink.ServerChanged(changes);
                }
#pragma warning disable CA1031 // every sink runs whatever an earlier one threw (D-124)
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(ex);
                }
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private List<SpoServerChangeEntry>? BuildServerEntries(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written)
    {
        var capture = serverCapture!;
        var seam = IsSystem ? null : rowScope.Seam;
        var grants = IsSystem ? null : rowScope.Grants;
        List<SpoServerChangeEntry>? entries = null;
        var inserted = 0;
        for (var i = 0; i < written.Count; i++)
        {
            var (tracked, version, operation) = written[i];
            var (info, entity) = (tracked.Info, tracked.Entity);
            // A row the context may not read is not told about, and nothing counts it.
            if (!ReadableAsServerChange(tracked, operation, seam))
                continue;
            var everything = capture.Created.Contains(entity) || !entity.SpoHasServerCapture;
            var answer = grants?.Of(info);
            var slots = info.Slots(entity);
            List<SpoServerFieldValue>? fields = null;
            for (var column = 0; column < slots.Length; column++)
            {
                var slot = slots[column];
                if (slot < 0 || column == info.VersionColumn || info.IsKeyColumn(column))
                    continue;
                if (!everything && !entity.SpoIsServerChanged(slot))
                    continue;
                if (answer is not null && answer.ReadDenied[column])
                    continue;
                // Card P1.F5e.5: a delayed value nobody read is not part of the change (reading it here would load it), as a denied one is not.
                if (entity.SpoIsDelayedUnloaded(slot) || entity.SpoIsNotGranted(slot))
                    continue;
                var value = info.ToStored(column, info.ValueOf(entity, column));
                if (value is SPOLiteObject target)
                    value = target.SpoKeyObject;
                (fields ??= []).Add(new SpoServerFieldValue(info.PropertyAt(column).Number, value));
            }

            var hasVersion = info.HasVersion && operation is not (SpoChangeOperation.Purged) && !(operation == SpoChangeOperation.Deleted && !info.HasSoftDelete);
            long? kept = hasVersion ? version ?? entity.SystemVersion : null;
            var gone = operation is SpoChangeOperation.Deleted or SpoChangeOperation.Purged or SpoChangeOperation.Restored;
            if (fields is null && kept is null && !gone && !(operation == SpoChangeOperation.Added && info.Metadata.KeyGeneratedByDatabase))
                continue; // nothing the server side changed
            var kind = operation switch
            {
                SpoChangeOperation.Added => SpoServerChangeOperation.Inserted,
                SpoChangeOperation.Updated => SpoServerChangeOperation.Updated,
                SpoChangeOperation.Deleted => SpoServerChangeOperation.Deleted,
                SpoChangeOperation.Restored => SpoServerChangeOperation.Restored,
                _ => SpoServerChangeOperation.Purged,
            };
            (entries ??= []).Add(new SpoServerChangeEntry(
                kind, info.Metadata.Id.Value, tracked.Key, kept, fields is null ? [] : fields, operation == SpoChangeOperation.Added ? inserted++ : -1));
        }
        return entries;
    }

    // The read filters of the data layer, evaluated in memory on the values as they will be stored (D-88).
    private bool ReadableAsServerChange(Tracked tracked, SpoChangeOperation operation, QueryFilterSeam? seam)
    {
        if (seam is null || seam.Filters(tracked.Info, SpoOperation.Read).Count == 0)
            return true;
        foreach (var evaluator in Evaluators(seam, tracked.Info, SpoOperation.Read))
            if (!MatchesAsWritten(evaluator, tracked, insert: operation == SpoChangeOperation.Added))
                return false;
        return true;
    }

    // ---- Apply (card P1.F11.2b): the client side of the server changes ----

    /// <summary>
    /// Where a client ObjectSpace gets the server changes of its commit; asked in the after-commit phase, before <c>OnSaved</c> and
    /// <c>OnDeleted</c> (D-78). Null for an ObjectSpace with a direct connection, whose objects already hold the values. A remote
    /// ObjectSpace of a later plan sets it; the tests set it to play the two sides.
    /// </summary>
    internal Func<SpoCommitResult, SpoServerChanges?>? ServerChangesSource { get; set; }

    /// <summary>
    /// Writes the values the server side of a commit set onto this ObjectSpace's objects: through the system path (no change bit, no
    /// changing or changed hook), then accepted as saved. Every entry is checked first, so an unknown entity or field applies nothing.
    /// </summary>
    internal void ApplyServerChanges(SpoServerChanges changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var nested = Enter(CallKind.Commit, "ApplyServerChanges");
        try
        {
            ApplyServerChangesCore(changes);
            List<Exception>? failures = null;
            RaiseCollectionNotes(ref failures);
            AnnounceAfterCommitNotes(ref failures);
            if (failures is not null)
                throw new AggregateException(failures);
        }
        finally
        {
            collectionNotes = null;
            Leave(nested);
        }
    }

    private void ApplyServerChangesCore(SpoServerChanges changes)
    {
        var plan = new (SpoServerChangeEntry Entry, EntityInfo Info, int[] Columns, int[]? Withheld)[changes.Entries.Count];
        for (var i = 0; i < plan.Length; i++)
        {
            var entry = changes.Entries[i];
            var info = model.FindEntity(entry.EntityId) ?? throw UnknownServerChange("entity " + entry.EntityId.ToString("D"));
            var columns = new int[entry.Fields.Count];
            for (var f = 0; f < columns.Length; f++)
                if ((columns[f] = info.FindColumnByNumber(entry.Fields[f].Field)) < 0)
                    throw UnknownServerChange($"field {entry.Fields[f].Field} of {info.Metadata.ClrName}");
            int[]? withheld = null;
            if (entry.Withheld is { } numbers)
            {
                withheld = new int[numbers.Count];
                for (var f = 0; f < withheld.Length; f++)
                    if ((withheld[f] = info.FindColumnByNumber(numbers[f])) < 0)
                        throw UnknownServerChange($"field {numbers[f]} of {info.Metadata.ClrName}");
            }
            plan[i] = (entry, info, columns, withheld);
        }

        // Removing and bringing in objects raises collection events, so every object that stays is written and accepted before those run:
        // what a handler changes is then pending, never accepted as the server's (card P1.GENKEY-ID). PropertyChanged waits in the queue.
        for (var pass = 0; pass < 3; pass++)
            foreach (var (entry, info, columns, withheld) in plan)
            {
                var gone = entry.Operation is SpoServerChangeOperation.Deleted or SpoServerChangeOperation.Purged;
                if (!map.TryGetValue((info.Identity, entry.Key), out var tracked) || tracked.Forgotten)
                {
                    // An object the client does not hold: one a server hook created is brought in, a cascaded child it never loaded is ignored.
                    if (pass == 2 && entry.Operation == SpoServerChangeOperation.Inserted)
                        Bring(info, entry, columns, withheld);
                    continue;
                }
                if (pass != (gone ? 1 : 0))
                    continue;
                var entity = tracked.Entity;
                WriteServerValues(info, entity, entry, columns);
                if (gone || tracked.IsNew || tracked.PendingRestore || tracked.PendingDelete || entity.SpoHasChanges)
                    AcceptApplied(tracked, gone);
                if (!gone)
                    MarkWithheld(info, entity, columns, withheld);
            }
    }

    // Card P1.F26.21: a field the server set that the context may not read reads as not granted (SPO1169), never as the value the client held; a
    // field the server sent a value for is granted again. Only a remote commit answer lists withheld fields, and only a remote ObjectSpace grants a
    // field again, so the marks of a local ObjectSpace stay as they were.
    private void MarkWithheld(EntityInfo info, SPOLiteObject entity, int[] written, int[]? withheld)
    {
        if (withheld is null && !(IsRemote && entity.SpoHasNotGranted))
            return;
        var slots = info.Slots(entity);
        var bits = new ulong[(slots.Max() >> 6) + 1];
        for (var column = 0; column < slots.Length; column++)
            if (slots[column] is var slot and >= 0 && entity.SpoIsNotGranted(slot, original: true))
                bits[slot >> 6] |= 1UL << (slot & 63);
        foreach (var column in written)
            if (slots[column] is var slot and >= 0)
                bits[slot >> 6] &= ~(1UL << (slot & 63));
        foreach (var column in withheld ?? [])
            if (slots[column] is var slot and >= 0)
            {
                bits[slot >> 6] |= 1UL << (slot & 63);
                entity.SpoNoteWrite(slot); // the server set it: the value held here is not the object's any more
            }
        entity.SpoSetNotGranted(bits);
    }

    private static SpoObjectSpaceException UnknownServerChange(string detail) =>
        new(SpoObjectSpaceException.ServerChangesUnknown, CoreMessages.ObjectSpaceServerChangesUnknown(detail));

    // The system path: setters only store while the object is loading, so no bit is set and no hook runs (D-106). PropertyChanged, which a
    // bound view needs, is queued: it is raised once the commit has accepted everything (card P1.GENKEY-ID).
    private void WriteServerValues(EntityInfo info, SPOLiteObject entity, SpoServerChangeEntry entry, int[] columns)
    {
        entity.SpoBeginLoading();
        try
        {
            var slots = info.Slots(entity);
            for (var f = 0; f < columns.Length; f++)
            {
                if (slots[columns[f]] is var slot and >= 0)
                    entity.SpoNoteWrite(slot); // written past the setter's tracking
                SetStored(info, entity, columns[f], entry.Fields[f].Value);
            }
            if (entry.Version is { } version && info.HasVersion)
                entity.SystemVersion = version;
        }
        finally
        {
            entity.SpoAbortLoading();
        }
        var notes = afterCommitNotes ??= [];
        for (var f = 0; f < columns.Length; f++)
            notes.Add((entity, info.PropertyAt(columns[f]).ClrName));
        if (entry.Version is not null && info.HasVersion)
            notes.Add((entity, info.PropertyAt(info.VersionColumn).ClrName));
    }

    private static void SetStored(EntityInfo info, SPOLiteObject entity, int column, object? value)
    {
        var property = info.PropertyAt(column);
        property.SetValue!(entity, value is null || property.EnumUnderlyingType is null
            ? value
            : Convert.ChangeType(value, property.EnumUnderlyingType, System.Globalization.CultureInfo.InvariantCulture));
    }

    // The commit's own acceptance for an object the client still held as pending (a direct commit has done it before this runs).
    private void AcceptApplied(Tracked tracked, bool deleted)
    {
        tracked.Entity.SpoAcceptChanges();
        tracked.IsNew = false;
        tracked.PendingRestore = false;
        added.Remove(tracked);
        if (!deleted)
            return;
        if (model.Links.Count > 0)
            AfterLinksCommitted(null, [tracked]);
        Queue(CollectionNote.Left, tracked);
        Ungroup(tracked);
        map.Remove((tracked.Info.Identity, tracked.Key));
        tracked.Entity.SpoDetach();
    }

    // A saved object the server created: built under IsLoading, so no AfterConstruction, then tracked and put into the loaded collections.
    private void Bring(EntityInfo info, SpoServerChangeEntry entry, int[] columns, int[]? withheld)
    {
        // Safe: every model entity derives from SPOLiteObject and IsUsable requires the generated factory.
        var entity = (SPOLiteObject)info.Metadata.CreateInstance!();
        Join(entity, SlotCountOf(info, entity), readOnly: false);
        entity.SpoBeginLoading();
        try
        {
            entity.SystemSetIdValue(entry.Key.ValueAt(0));
            for (var f = 0; f < columns.Length; f++)
                SetStored(info, entity, columns[f], entry.Fields[f].Value);
            if (entry.Version is { } version && info.HasVersion)
                entity.SystemVersion = version;
        }
        catch
        {
            entity.SpoAbortLoading();
            entity.SpoDetach();
            throw;
        }
        entity.SpoEndLoading();
        MarkWithheld(info, entity, columns, withheld);
        if (entry.Company is { } company)
            CompaniesW.AddOrUpdate(entity, company);
        var tracked = new Tracked(info, entity, entry.Key, isNew: false);
        MapW[(info.Identity, entry.Key)] = tracked;
        Queue(CollectionNote.Joined, tracked);
    }
}
