using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.ObjectSpace;

// Remote commit (card P1.F26.5, D-164 "Change set and answer"): the commit of a remote ObjectSpace runs the cascades, the saving passes with the
// client's hook sides and the in-memory guards as a local one does, then builds the change set from the tracked state instead of stamping and
// writing, sends it as one operation and applies the per-entry answer: the saved rows' version and server-set values, rows that left the caller's
// read filter, and rows server hooks created. Nothing is stamped on the client: audit times, versions, numbers and soft-delete fields are the server's.
internal sealed partial class SpoObjectSpace
{
    // One entry of the change set as the client sent it, in the order of the entries, so the answer's index finds it again.
    private sealed record RemoteSent(SpoChangeOperation Operation, Tracked? Tracked, LinkChangeSet.Change? Link);

    private sealed record RemoteCommitted(List<LinkChangeSet.Change>? Links, HashSet<Tracked>? Hidden);

    // The server changes of the answer, handed to the after-commit phase (ServerChangesSource) once, before OnSaved (D-78).
    private SpoServerChanges? remoteServerChanges;

    private SpoServerChanges? TakeRemoteServerChanges(SpoCommitResult result)
    {
        var changes = remoteServerChanges;
        remoteServerChanges = null;
        return changes;
    }

    // The columns a save stamps or the server owns: never sent, and a client value for one would be refused by the server.
    private static bool ServerOwned(EntityInfo info, int column)
    {
        if (info.IsKeyColumn(column) || info.Table.Columns[column].IsDatabaseFilled || column == info.VersionColumn || column == info.CreatedColumn || column == info.ModifiedColumn
            || column == info.IsDeletedColumn || column == info.DeletedAtColumn || column == info.CreatedByColumn || column == info.ModifiedByColumn
            || column == info.DeletedByColumn || column == info.CreatedByIdColumn || column == info.ModifiedByIdColumn || column == info.DeletedByIdColumn)
            return true;
        for (var i = 0; i < info.Sequentials.Count; i++)
            if (info.Sequentials[i].Column == column)
                return true;
        return false;
    }

    // AUD-01 over the wire (card P1.F26.24b): with KeepSuppliedAuditTimes a local commit keeps an audit time or "by" value the code supplied. A remote
    // client never sends one, because they are server-set fields (D-164 (3)); it refuses the entry before the wire (SPO1218) instead of letting the
    // server stamp its own. Without the opt-in a supplied value is stamped over, as locally. The rules are the local commit's: on an insert a
    // non-default time or a non-null "by" value; on a later write a ModifiedAt or ModifiedBy the code changed, and a DeletedBy on a soft delete.
    private static void RefuseSuppliedAudit(int index, Tracked tracked, bool insert, bool softDelete)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        if (!info.KeepsSuppliedAuditTimes)
            return;
        if (insert)
        {
            Refuse(info.CreatedColumn, changedOnly: false);
            Refuse(info.CreatedByColumn, changedOnly: false);
        }
        Refuse(info.ModifiedColumn, changedOnly: !insert);
        Refuse(info.ModifiedByColumn, changedOnly: !insert);
        if (softDelete)
            Refuse(info.DeletedByColumn, changedOnly: false);

        void Refuse(int column, bool changedOnly)
        {
            if (column < 0 || info.ColumnProperties[column] is not { } property || (changedOnly && !info.IsChanged(entity, column)))
                return;
            var value = info.ValueOf(entity, column);
            if (value is not null && !(value is DateTime time && time == default))
                throw new SpoFieldRefusedException(index, info.Metadata.Id.Value, info.Metadata.ClrName, property.Number);
        }
    }

    // A field's value in its wire form: a reference as its target's key, an enum as the enum, which travels in its underlying type's form. The stored
    // form widens a uint enum to a long, which the other side would refuse for a uint field (card P1.F26.24).
    internal static SpoWireValue WireValueOf(EntityInfo info, SPOLiteObject entity, int column) => WireValueOf(info, column, info.ValueOf(entity, column));

    // The value a read answer carries (card P1.F26.28): as of load, so a change a server load hook made to its copy is not sent as the row.
    internal static SpoWireValue StoredWireValueOf(EntityInfo info, SPOLiteObject entity, int column) =>
        info.Slots(entity)[column] is var slot and >= 0 && entity.SpoIsChanged(slot)
            ? WireValueOf(info, column, EntityInfo.StoredOld(entity.SpoOldValue(slot)))
            : WireValueOf(info, entity, column);

    private static SpoWireValue WireValueOf(EntityInfo info, int column, object? value)
    {
        if (value is SPOLiteObject target)
            return SpoWireValue.From(target.SpoKeyObject);
        var property = info.PropertyAt(column);
        return SpoWireValue.From(value is not null && property.EnumUnderlyingType is not null && property.ClrType.IsEnum
            ? Enum.ToObject(property.ClrType, value)
            : info.ToStored(column, value));
    }

    // The fields the code set on the new object, AfterConstruction included; every other field has on the server the value the new object has
    // there too. A field the caller may not write is then refused only when the code set it, as locally (card P1.F26.20).
    private List<SpoWireField> InsertFields(Tracked tracked, Dictionary<SPOLiteObject, int>? pending)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var fields = new List<SpoWireField>(info.ColumnProperties.Count);
        var uploaded = UploadOf(entity) is not null; // card P1.F5d.10: what the upload says, the server takes from its own row
        for (var column = 0; column < info.ColumnProperties.Count; column++)
            if (info.ColumnProperties[column] is { } property && !ServerOwned(info, column) && info.IsChanged(entity, column)
                && !(uploaded && FileOwnership.IsSetByServer(RootIdOf(info), property.Number)))
                fields.Add(new SpoWireField(property.Number, ChangeFieldValue(tracked, column, pending)));
        return fields;
    }

    private List<SpoWireField> UpdateFields(Tracked tracked, Dictionary<SPOLiteObject, int>? pending)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var fields = new List<SpoWireField>();
        for (var column = 0; column < info.ColumnProperties.Count; column++)
            if (info.ColumnProperties[column] is { } property && !ServerOwned(info, column) && info.IsChanged(entity, column))
                fields.Add(new SpoWireField(property.Number, ChangeFieldValue(tracked, column, pending)));
        return fields;
    }

    // Card P1.F26.28: a soft delete carries the fields the code changed on the object, as a local soft delete writes them. A deleting hook that runs
    // on the server too (side Both) runs there again on the server's copy, so what the client's run of it changed is sent as it was before the hook:
    // the server's run makes the same change once, where sending it would make it twice. The values around that hook, per object of this attempt.
    private Dictionary<Tracked, (Dictionary<int, (object? Stored, SpoWireValue Wire)> Before, Dictionary<int, (object? Stored, SpoWireValue Wire)> After)>? remoteDeleting;

    // The changed fields of a soft-deleted object before its deleting hook, or null when the server does not run the hook again.
    // Empty when an earlier run of the hook made every change: a second try after a failed commit, or a run in a nested ObjectSpace.
    private Dictionary<int, (object? Stored, SpoWireValue Wire)>? RemoteDeletingBefore(Tracked tracked, bool changedBefore) =>
        tracked.Info.HasSoftDelete && !tracked.Purge && (tracked.Info.HooksFor(SpoHookSide.Server) & DeletingHooks) != 0
            ? changedBefore ? ChangedValues(tracked) : [] : null;

    private void RemoteDeletingAfter(Tracked tracked, Dictionary<int, (object? Stored, SpoWireValue Wire)> before) =>
        (remoteDeleting ??= [])[tracked] = (before, ChangedValues(tracked));

    private Dictionary<int, (object? Stored, SpoWireValue Wire)> ChangedValues(Tracked tracked)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var values = new Dictionary<int, (object? Stored, SpoWireValue Wire)>();
        for (var column = 0; column < info.ColumnProperties.Count; column++)
            if (info.ColumnProperties[column] is not null && !ServerOwned(info, column) && info.IsChanged(entity, column))
                values[column] = (Comparable(info, entity, column), WireValueOf(info, entity, column));
        return values;
    }

    // A stored reference supplies its key. A pending one is identified by its attached object, since its key is still zero.
    private object? Comparable(EntityInfo info, SPOLiteObject entity, int column) =>
        PendingTarget(info, entity, column) ?? info.ToStored(column, info.ValueOf(entity, column));

    private SPOLiteObject? PendingTarget(EntityInfo info, SPOLiteObject entity, int column) =>
        pendingKeys is { Count: > 0 } && HeldTarget(info, entity, column) is { } target && IsKeyPending(target) ? target : null;

    private static bool Same(EntityInfo info, int column, object? a, object? b) =>
        info.ColumnProperties[column]!.ReferencedType is not null ? Equals(a, b) : info.SameValue(column, a, b);

    // The fields of a soft-delete entry: the changed ones, each that the client's run of a server-side deleting hook set (and nothing changed since)
    // as it was before the hook, or left out when the hook changed a field the code had not.
    private List<SpoWireField> DeleteFields(Tracked tracked, Dictionary<SPOLiteObject, int>? pending)
    {
        if (remoteDeleting is null || !remoteDeleting.TryGetValue(tracked, out var around))
            return UpdateFields(tracked, pending);
        var (info, entity) = (tracked.Info, tracked.Entity);
        var fields = new List<SpoWireField>();
        for (var column = 0; column < info.ColumnProperties.Count; column++)
        {
            if (info.ColumnProperties[column] is not { } property || ServerOwned(info, column) || !info.IsChanged(entity, column))
                continue;
            var hadBefore = around.Before.TryGetValue(column, out var before);
            var bySide = around.After.TryGetValue(column, out var after) && !(hadBefore && Same(info, column, before.Stored, after.Stored))
                && Same(info, column, Comparable(info, entity, column), after.Stored);
            if (!bySide)
                fields.Add(new SpoWireField(property.Number, ChangeFieldValue(tracked, column, pending)));
            else if (hadBefore)
                fields.Add(new SpoWireField(property.Number, before.Stored is SPOLiteObject target
                    ? PendingReference(tracked, target, pending) : before.Wire));
        }
        return fields;
    }

    private SpoWireValue ChangeFieldValue(Tracked tracked, int column, Dictionary<SPOLiteObject, int>? pending) =>
        PendingTarget(tracked.Info, tracked.Entity, column) is { } target
            ? PendingReference(tracked, target, pending)
            : WireValueOf(tracked.Info, tracked.Entity, column);

    private SpoWireValue PendingReference(Tracked owner, SPOLiteObject target, Dictionary<SPOLiteObject, int>? pending) =>
        pending is not null && pending.TryGetValue(target, out var index)
            ? SpoWireValue.FromPendingKey(index)
            : throw KeyPendingNotSaved(owner.Entity, target);

    private SpoWireValue ChangeKey(Tracked row, Dictionary<SPOLiteObject, int>? pending) =>
        IsKeyPending(row) ? PendingReference(row, row.Entity, pending) : SpoWireValue.From(row.Key.ValueAt(0));

    // The version the row must still have: the one this object was loaded or last saved with (D-31); none without versioning.
    private static long? ExpectedVersion(Tracked tracked) =>
        tracked.Info.HasVersion ? (long)tracked.Info.OriginalValue(tracked.Entity, tracked.Info.VersionColumn)! : null;

    /// <summary>
    /// Builds the change set from the tracked state: inserts (targets before their referrers), then updates, restores and deletes, then the
    /// many-to-many links (removals first, as a local commit writes them). A link entry names the end of the association's first column.
    /// </summary>
    private (SpoChangeSet Set, List<RemoteSent> Sent) BuildChangeSet()
    {
        var entries = new List<SpoRemoteChange>();
        var sent = new List<RemoteSent>();

        var orderedAdded = OrderedInserts(excluded is null && model.NonPersistentEntities.Count == 0 ? added : added.FindAll(static t => !t.SkipsDatabase), out _);
        Dictionary<SPOLiteObject, int>? pendingKeysByIndex = null;
        if (model.HasGeneratedKeys)
            for (var index = 0; index < orderedAdded.Count; index++)
                if (IsKeyPending(orderedAdded[index]))
                    (pendingKeysByIndex ??= new(ReferenceEqualityComparer.Instance)).Add(orderedAdded[index].Entity, index);
        foreach (var tracked in orderedAdded)
        {
            RefuseSuppliedAudit(entries.Count, tracked, insert: true, softDelete: false);
            entries.Add(new SpoChangeInsert
            {
                Entity = tracked.Info.Metadata.Id.Value,
                Key = IsKeyPending(tracked) ? SpoWireValue.Null : ChangeKey(tracked, pendingKeysByIndex),
                // Only a company the application chose (SetCompanyOf) travels; else the server takes the owner's or the current one.
                Company = TryGetCompany(tracked.Entity, out var company) ? (Guid)company : null,
                Upload = UploadOf(tracked.Entity),
                Fields = InsertFields(tracked, pendingKeysByIndex),
            });
            sent.Add(new RemoteSent(SpoChangeOperation.Added, tracked, null));
        }

        List<Tracked>? writes = null;
        List<Tracked>? removals = null;
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.IsNew || tracked.SkipsDatabase)
                continue;
            if (tracked.PendingDelete && (!tracked.Info.HasSoftDelete || tracked.Purge))
                (removals ??= []).Add(tracked);
            else if (tracked.PendingDelete || tracked.PendingRestore || tracked.Entity.SpoHasChanges)
                (writes ??= []).Add(tracked);
        }
        if (writes is not null)
            foreach (var tracked in Ordered(writes, targetsFirst: true))
            {
                var (entity, info) = (tracked.Entity, tracked.Info);
                if (!tracked.PendingDelete && !tracked.PendingRestore && !entity.SpoHasChanges)
                    continue;
                var (id, key, version) = (info.Metadata.Id.Value, SpoWireValue.From(tracked.Key.ValueAt(0)), ExpectedVersion(tracked));
                RefuseSuppliedAudit(entries.Count, tracked, insert: false, softDelete: tracked.PendingDelete);
                if (tracked.PendingDelete)
                {
                    // A soft delete: the changes the code made first travel with it, as a local soft delete writes them (card P1.F26.28).
                    entries.Add(new SpoChangeDelete { Entity = id, Key = key, Version = version, Fields = DeleteFields(tracked, pendingKeysByIndex) is { Count: > 0 } changed ? changed : null });
                    sent.Add(new RemoteSent(SpoChangeOperation.Deleted, tracked, null));
                }
                else if (tracked.PendingRestore)
                {
                    entries.Add(new SpoChangeRestore { Entity = id, Key = key, Version = version, Fields = UpdateFields(tracked, pendingKeysByIndex) is { Count: > 0 } changed ? changed : null });
                    sent.Add(new RemoteSent(SpoChangeOperation.Restored, tracked, null));
                }
                else
                {
                    entries.Add(new SpoChangeUpdate { Entity = id, Key = key, Version = version, Fields = UpdateFields(tracked, pendingKeysByIndex) });
                    sent.Add(new RemoteSent(SpoChangeOperation.Updated, tracked, null));
                }
            }

        if (linkChanges is { Count: > 0 })
            foreach (var pass in new[] { false, true })
                foreach (var change in linkChanges.All())
                {
                    if (change.Added != pass || !TryTracked(change.First, out var first) || !TryTracked(change.Second, out var second) || first.SkipsDatabase || second.SkipsDatabase)
                        continue;
                    var (id, key, association, target) = (first.Info.Metadata.Id.Value, ChangeKey(first, pendingKeysByIndex), change.Link.AssociationName,
                        ChangeKey(second, pendingKeysByIndex));
                    entries.Add(change.Added
                        ? new SpoChangeLink { Entity = id, Key = key, Association = association, Target = target }
                        : new SpoChangeUnlink { Entity = id, Key = key, Association = association, Target = target });
                    sent.Add(new RemoteSent(SpoChangeOperation.Added, null, change));
                }

        if (removals is not null)
            foreach (var tracked in Ordered(removals, targetsFirst: false))
            {
                entries.Add(new SpoChangeDelete { Entity = tracked.Info.Metadata.Id.Value, Key = SpoWireValue.From(tracked.Key.ValueAt(0)), Version = ExpectedVersion(tracked) });
                sent.Add(new RemoteSent(SpoChangeOperation.Deleted, tracked, null));
            }
        remoteDeleting = null; // the hooks run again on the next attempt
        return (new SpoChangeSet { RequestId = SpoGuid.NewVersion7(), Entries = entries, AuditReason = AuditReason, AuditCorrelationId = AuditCorrelationId }, sent);
    }

    /// <summary>
    /// The remote half of a commit: sends the change set and decodes the whole answer before any object is touched, so a malformed answer changes
    /// nothing here. Fills <paramref name="pending"/> from the answer (each saved row with its version), keeps the server changes for the
    /// after-commit phase, and returns the links that were written and the objects that left the caller's read filter.
    /// </summary>
    private async ValueTask<RemoteCommitted> CommitRemoteAsync(
        bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, CancellationToken ct)
    {
        var (set, sent) = BuildChangeSet();
        if (sent.Count == 0)
            return new RemoteCommitted(null, null);
        Checkpoint(ct); // the last point where cancellation is observed (D-29)
        ct = RemoteSendToken(ct);
        SpoRemoteCommitAnswer answer;
        try
        {
            answer = await remote!.CommitAsync(async, set, ct).ConfigureAwait(false);
        }
        catch (SpoRemoteCommitLostException lost)
        {
            // The answer is lost and the server could not say what became of the request: the commit may have happened (D-164).
            var written = new List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>();
            var summary = new List<SpoChangeSummary>();
            foreach (var (operation, tracked, _) in sent)
                if (tracked is not null)
                {
                    written.Add((tracked, null, operation));
                    summary.Add(new SpoChangeSummary(tracked.Info.Metadata.ClrName, ResultKeyOf(tracked), operation));
                }
            throw new SpoCommitUncertainException(summary, BuildResult(written, null, false), lost.InnerException ?? lost, set.RequestId);
        }
        // Card P1.F26.24b: the server names the entry of a failure, and the client its own row of it; the tracked object is this side's, as locally.
        catch (SpoConcurrencyException conflict) when (conflict.Object is null && SentObject(sent, conflict.Entity, conflict.Key) is { } tracked)
        {
            throw new SpoConcurrencyException(conflict.Entity, conflict.Key, tracked.Entity);
        }
        catch (SpoReferencedObjectException referenced) when (referenced.Object is null && SentObject(sent, referenced.Entity, referenced.Key) is { } tracked)
        {
            throw referenced.WithObject(tracked.Entity);
        }
        return DecodeAnswer(answer, sent, pending);
    }

    // The tracked object of the change set with that class and key; null when the client sent no such row.
    private static Tracked? SentObject(List<RemoteSent> sent, string entity, SpoKeyValue key)
    {
        foreach (var (_, tracked, _) in sent)
            if (tracked is not null && string.Equals(tracked.Info.Metadata.ClrName, entity, StringComparison.Ordinal) && tracked.Key == key)
                return tracked;
        return null;
    }

    private RemoteCommitted DecodeAnswer(SpoRemoteCommitAnswer answer, List<RemoteSent> sent, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending)
    {
        if (answer.Entries.Count != sent.Count)
            throw Invalid();
        var byIndex = new SpoRemoteEntryAnswer?[sent.Count];
        foreach (var entry in answer.Entries)
        {
            if (entry.Index < 0 || entry.Index >= sent.Count || byIndex[entry.Index] is not null)
                throw Invalid();
            byIndex[entry.Index] = entry;
        }

        var decoded = new List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>(sent.Count);
        var changes = new List<SpoServerChangeEntry>();
        List<(Tracked Tracked, object Key)>? generated = null;
        HashSet<(string Identity, SpoKeyValue Key)>? generatedIdentities = null;
        List<(Tracked Tracked, SpoServerChangeEntry Values)>? softDeleted = null;
        List<(SPOLiteObject Entity, Guid Company)>? companies = null;
        List<LinkChangeSet.Change>? links = null;
        HashSet<Tracked>? hidden = null;
        for (var i = 0; i < sent.Count; i++)
        {
            var (operation, tracked, link) = sent[i];
            var entry = byIndex[i]!;
            if (tracked is null)
            {
                // A link has no row: it is saved or it had nothing to do, and it cannot leave the caller's read filter.
                if (entry.Status == SpoRemoteEntryStatus.SavedHidden || entry.Row is not null)
                    throw Invalid();
                (links ??= []).Add(link!.Value);
                continue;
            }
            var info = tracked.Info;
            var key = tracked.Key;
            var keyPending = IsKeyPending(tracked);
            if (keyPending)
            {
                if (operation != SpoChangeOperation.Added)
                    throw Invalid();
                if (entry.Status == SpoRemoteEntryStatus.Unchanged)
                {
                    if (entry.Row is not null)
                        throw Invalid();
                    continue;
                }
                if (entry.Status == SpoRemoteEntryStatus.SavedHidden)
                {
                    if (entry.Row is not null)
                        throw Invalid();
                }
                else
                {
                    var assigned = entry.Row is { } inserted ? RowKey(info, inserted) : throw Invalid();
                    if (IsUnsetKey(assigned))
                        throw Invalid();
                    key = new SpoKeyValue(assigned);
                    if (map.ContainsKey((info.Identity, key))
                        || !(generatedIdentities ??= []).Add((info.Identity, key)))
                        throw Invalid();
                    (generated ??= []).Add((tracked, assigned));
                }
            }
            // Only a soft delete keeps its row, and so its version; a hard delete has none.
            var hasVersion = info.HasVersion && !(operation == SpoChangeOperation.Deleted && !info.HasSoftDelete);
            long? version = null;
            if (entry.Status == SpoRemoteEntryStatus.Unchanged)
            {
                if (entry.Row is not null)
                    throw Invalid();
            }
            else if (entry.Row is { } row)
            {
                var (fields, withheld) = DecodeServerFields(info, row, key);
                // The company the server stamped on a saved insert (card P1.F26.35): kept, so GetCompanyOf needs no round trip afterwards.
                if (operation == SpoChangeOperation.Added && entry.Status == SpoRemoteEntryStatus.Saved && row.Company is { } stamped)
                    (companies ??= []).Add((tracked.Entity, stamped));
                if (hasVersion)
                    version = row.Version ?? throw Invalid();
                else if (row.Version is not null)
                    throw Invalid();
                if (entry.Status == SpoRemoteEntryStatus.Saved && operation != SpoChangeOperation.Deleted
                    && (keyPending || fields.Count > 0 || version is not null || withheld is not null))
                    changes.Add(new SpoServerChangeEntry(operation switch
                    {
                        SpoChangeOperation.Added => SpoServerChangeOperation.Inserted,
                        SpoChangeOperation.Restored => SpoServerChangeOperation.Restored,
                        _ => SpoServerChangeOperation.Updated,
                    }, info.Metadata.Id.Value, key, version, fields, keyPending ? i : -1) { Withheld = withheld });
                // A soft delete keeps its row: the flag, time, user and version the server stamped go onto the object before it leaves this
                // ObjectSpace, as a local commit stamps them on it (card P1.F26.24).
                else if (entry.Status == SpoRemoteEntryStatus.Saved && operation == SpoChangeOperation.Deleted && info.HasSoftDelete)
                    (softDeleted ??= []).Add((tracked, new SpoServerChangeEntry(SpoServerChangeOperation.Deleted, info.Metadata.Id.Value, tracked.Key, version, fields, -1)));
            }
            else if (entry.Status == SpoRemoteEntryStatus.Saved && hasVersion)
                throw Invalid(); // a saved row's new version is the one thing the next commit cannot do without
            if (entry.Status == SpoRemoteEntryStatus.SavedHidden)
                (hidden ??= []).Add(tracked);
            decoded.Add((tracked, version, operation));
        }

        // The rows server hooks created, decoded as read rows (card P1.F26.21): of a class this model knows that can have objects, exactly that class,
        // never soft-deleted, the company present and active, every field a field access cannot withhold present (a withheld one is marked not granted);
        // never a row the client already holds (tracked, or pending in this commit), and each once.
        var createdKeys = new HashSet<(string, SpoKeyValue)>();
        foreach (var row in answer.Created ?? [])
        {
            var info = (row.Entity is { } id && id != Guid.Empty ? model.FindEntity(id) : null) ?? throw Invalid();
            var boxed = BoxRow(info, row, rejectDeleted: true, exactClass: true);
            var key = info.KeyOf(boxed);
            if (map.ContainsKey((info.Identity, key)) || generatedIdentities?.Contains((info.Identity, key)) == true || !createdKeys.Add((info.Identity, key)))
                throw Invalid();
            var fields = new List<SpoServerFieldValue>(boxed.Count);
            List<int>? withheld = null;
            for (var column = 0; column < boxed.Count; column++)
            {
                if (info.IsKeyColumn(column) || (info.HasVersion && column == info.VersionColumn))
                    continue;
                var number = info.PropertyAt(column).Number;
                if (boxed.Denied?[column] == true)
                    (withheld ??= []).Add(number);
                else
                    fields.Add(new SpoServerFieldValue(number, boxed.Values[column]));
            }
            changes.Add(new SpoServerChangeEntry(SpoServerChangeOperation.Inserted, info.Metadata.Id.Value, key, info.HasVersion ? row.Version : null, fields, -1)
            {
                Withheld = withheld,
                Company = row.Company,
            });
        }

        // The whole answer is decoded and checked: only now is an object touched.
        foreach (var (tracked, key) in generated ?? [])
            AcceptGeneratedKey(tracked.Info, tracked.Entity, [key]);
        foreach (var (entity, company) in companies ?? [])
            CompaniesW.AddOrUpdate(entity, company);
        foreach (var (tracked, values) in softDeleted ?? [])
        {
            var columns = new int[values.Fields.Count];
            for (var f = 0; f < columns.Length; f++)
                columns[f] = tracked.Info.FindColumnByNumber(values.Fields[f].Field); // Safe: DecodeServerFields refused an unknown number.
            WriteServerValues(tracked.Info, tracked.Entity, values, columns);
        }
        pending.AddRange(decoded);
        remoteServerChanges = changes.Count == 0 ? null : new SpoServerChanges(changes);
        return new RemoteCommitted(links, hidden);
    }

    // The values a saved entry's row carries: fields the model knows, once each, never the key or the version; stored as the columns hold them. The
    // row is of the entry's class and key, its company (when it names one) is active, and the fields it lists as withheld are fields a field access
    // can withhold that it does not also send (card P1.F26.21). Everything is checked before any object is touched.
    private (List<SpoServerFieldValue> Fields, List<int>? Withheld) DecodeServerFields(EntityInfo info, SpoRemoteRow row, SpoKeyValue expectedKey)
    {
        if (!Equals(RowKey(info, row), expectedKey.ValueAt(0)))
            throw Invalid();
        if (row.Entity is { } id && id != info.Metadata.Id.Value)
            throw Invalid();
        CheckRowCompany(info, row, required: false);
        var fields = new List<SpoServerFieldValue>(row.Fields.Count);
        var present = new bool[info.ColumnProperties.Count];
        foreach (var field in row.Fields)
        {
            var column = info.FindColumnByNumber(field.Number);
            if (column < 0 || column == info.KeyColumns[0] || column == info.VersionColumn || present[column])
                throw Invalid();
            present[column] = true;
            fields.Add(new SpoServerFieldValue(field.Number, info.ToStored(column, field.Value.ToClr(info.ColumnProperties[column]!))));
        }
        var withheld = WithheldColumns(info, row, present);
        return (fields, withheld?.ConvertAll(column => info.PropertyAt(column).Number));
    }
}
