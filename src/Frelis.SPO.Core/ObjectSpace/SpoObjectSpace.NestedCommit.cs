using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// The commit of a nested ObjectSpace (D-82, card P1.F5b.2b): the saving passes run in the child, the parent hears of it, every object is
// checked, and then the changes are merged into the parent's instances. No statement runs here; only the root writes.
internal sealed partial class SpoObjectSpace
{
    // What one commit of a child brings to its parent: the child's records that are new, changed (a restore or a chosen company among them) and
    // marked for delete.
    // Links are the many-to-many changes of the child (card P1.F5b.7): pairs of the child's instances, in the order they were made.
    private sealed record NestedChanges(List<NestedTracked> Inserted, List<NestedTracked> Updated, List<NestedTracked> Deleted, List<LinkChangeSet.Change> Links);

    // While the changes of this ObjectSpace are merged into its parent, the parent's setter hooks and handlers may not call it.
    private bool merging;

    private async Task<SpoCommitResult> CommitNestedAsync(bool async, CancellationToken ct)
    {
        var nested = Enter(CallKind.Commit, "CommitChanges");
        if (rowScope.AllTenants)
        {
            Leave(nested);
            throw SpoObjectSpaceException.AllTenantsReadOnlyError();
        }
        var merged = false;
        var phase = SpoCommitPhase.Preparing;
        LastCommitWasCancelled = false;
        try
        {
            // No database call, so a sync commit of a child runs in a browser too; the async flag only decides that.
            ct = BeginCall(nested, ct, async: true, "CommitChangesAsync");
            if (RootSpace.readAuditState?.Owed is not null)
                await PayMemoryCommitReadAuditAsync(async, ct).ConfigureAwait(false);
            ApplyKeyRules();
            if (Committing is not null)
            {
                RaiseCommitting();
                ApplyKeyRules();
            }
            phase = SpoCommitPhase.Saving;
            if (await RunSavingPassesAsync(async, ct))
                ApplyKeyRules();
            if (RootSpace.readAuditState?.Owed is not null)
                await PayMemoryCommitReadAuditAsync(async, ct).ConfigureAwait(false);
            Checkpoint(ct);
            var changes = CollectNestedChanges();
            List<Exception>? failures = null;
            var result = SpoCommitResult.Empty;
            var target = parent!; // Safe: only a nested ObjectSpace commits here.
            try
            {
                RaiseNestedCommitting(changes);
                if (RootSpace.readAuditState?.Owed is not null)
                    await PayMemoryCommitReadAuditAsync(async, ct).ConfigureAwait(false);
                Checkpoint(ct);
                CheckNested(changes);
                phase = SpoCommitPhase.Writing;
                merging = true;
                var (merge, committed) = Merge(changes, ref failures);
                result = merge;
                merging = false;
                merged = true; // from here on nothing is undone
                RaiseCollectionNotes(ref failures);
                target.RaiseMergeNotes(ref failures);
                try
                {
                    target.RaiseStateChanges();
                }
#pragma warning disable CA1031 // the merge stands: a handler's failure is reported with the others (D-124)
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(failure);
                }
                if (committed is not null)
                    target.RaiseAfterCommit(target.NestedCommitted, committed, "NestedCommitted", ref failures);
            }
            finally
            {
                merging = false;
                collectionNotes = null;
                target.mergeNotes = null;
                target.objectChanges = null;
            }
            try
            {
                RaiseStateChanges();
            }
#pragma warning disable CA1031 // as above
            catch (Exception failure)
#pragma warning restore CA1031
            {
                (failures ??= []).Add(failure);
            }
            if (failures is not null)
                throw new SpoAfterCommitException(failures, result, CoreMessages.NestedMergeHandlersFailed(failures.Count));
            return result;
        }
        catch (Exception failure) when (!merged)
        {
            LastCommitWasCancelled = IsCancellation(failure);
            RaiseCommitOutcome(failure, LastCommitWasCancelled, phase);
            throw;
        }
        finally
        {
            EndExclusion();
            objectChanges = null;
            Leave(nested);
        }
    }

    private NestedChanges CollectNestedChanges()
    {
        var changes = new NestedChanges([], [], [], []);
        // Safe casts: every record of a nested ObjectSpace is a NestedTracked (AddCore, NewLoaded).
        for (var i = 0; i < added.Count; i++)
            if (!added[i].Excluded)
                changes.Inserted.Add((NestedTracked)added[i]);
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.IsNew || tracked.Excluded)
                continue;
            if (tracked.PendingDelete)
                changes.Deleted.Add((NestedTracked)tracked);
            else if (tracked.PendingRestore || tracked.Entity.SpoHasChanges || tracked is NestedTracked { PendingCompany: not null })
                changes.Updated.Add((NestedTracked)tracked);
        }
        // An end that skips the database stays with the child, as the root leaves such a link for the commit that writes it.
        if (linkChanges is { Count: > 0 })
            foreach (var change in linkChanges.All())
                if (TryTracked(change.First, out var first) && TryTracked(change.Second, out var second) && !first.SkipsDatabase && !second.SkipsDatabase)
                    changes.Links.Add(change);
        return changes;
    }

    // NestedCommitting on the parent. Observe only: a handler may read either ObjectSpace and change neither.
    private void RaiseNestedCommitting(NestedChanges changes)
    {
        var target = parent!;
        if (target.NestedCommitting is not { } handler)
            return;
        var args = new SpoNestedCommittingEventArgs(this, Entities(changes.Inserted), Entities(changes.Updated), Entities(changes.Deleted));
        target.eventArgsCreated++;
        target.Notify(handler, args, "NestedCommitting"); // the tree's rules for an event: both may be read, nothing changed

        static SPOLiteObject[] Entities(List<NestedTracked> records) => [.. records.Select(static r => r.Entity)];
    }

    // ---- Pass 1: everything is checked and nothing is written ----

    private void CheckNested(NestedChanges changes)
    {
        var choices = map.Values.OfType<NestedTracked>().Where(static t => t is { PendingCompany: not null, PendingDelete: false, Excluded: false }).ToList();
        // The parent saved the object since the company was chosen: as SetCompanyOf, the commit refuses to move a saved row. An object
        // deleted above is a conflict instead, found below.
        foreach (var held in choices)
            if (!HasNoRow(held) && !IsDeletedAbove(held))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.CompanyOfSavedRow, CoreMessages.CompanyOfSavedRow(held.Info.Metadata.ClrName));
        List<SpoNestedConflict>? conflicts = null;
        string? firstEntity = null;
        var inserting = new HashSet<Tracked>(changes.Inserted, ReferenceEqualityComparer.Instance);
        var deleting = new HashSet<Tracked>(changes.Deleted, ReferenceEqualityComparer.Instance);
        foreach (var held in changes.Inserted)
        {
            if (parent!.map.ContainsKey(held.MapKey) || ChainSource(held.Info.Identity, held.Id, out _, includeNew: true) is not null)
                Report(held, null, SpoNestedConflictKind.KeyInUse);
            for (var column = 0; column < held.Info.ColumnProperties.Count; column++)
                if (CheckReference(held, column, inserting) is { } kind)
                    Report(held, column, kind);
        }

        foreach (var held in changes.Updated)
        {
            if (KeyTakenAbove(held))
            {
                Report(held, null, SpoNestedConflictKind.KeyInUse);
                continue;
            }
            if (IsDeletedAbove(held))
            {
                Report(held, null, SpoNestedConflictKind.Deleted);
                continue;
            }
            var slots = held.Info.Slots(held.Entity);
            for (var column = 0; column < slots.Length; column++)
            {
                if (!IsMerged(held, column))
                    continue;
                if (IsChangedAbove(held, slots[column]) || DiffersAbove(held, column))
                    Report(held, column, SpoNestedConflictKind.Changed);
                if (CheckReference(held, column, inserting) is { } kind)
                    Report(held, column, kind);
            }
            // A restore is a change of the delete mark.
            if (held.PendingRestore && held.Info.HasSoftDelete && slots[held.Info.IsDeletedColumn] is var deleted and >= 0
                && !held.Entity.SpoIsChanged(deleted) && IsChangedAbove(held, deleted))
                Report(held, held.Info.IsDeletedColumn, SpoNestedConflictKind.Changed);
        }

        foreach (var held in changes.Deleted)
        {
            if (KeyTakenAbove(held))
            {
                Report(held, null, SpoNestedConflictKind.KeyInUse);
                continue;
            }
            var changed = IsAnyChangedAbove(held);
            for (var column = 0; !changed && column < held.Info.ColumnProperties.Count; column++)
                changed = DiffersAbove(held, column);
            if (changed)
                Report(held, null, SpoNestedConflictKind.ChangedBeforeDelete);
            // What the child changed goes up with the delete.
            for (var column = 0; column < held.Info.ColumnProperties.Count; column++)
                if (CheckReference(held, column, inserting) is { } kind)
                    Report(held, column, kind);
        }

        // A link the parent cannot take: an added link to an object that is deleted above (a removed link of one goes with its delete).
        foreach (var change in changes.Links)
        {
            if (!change.Added)
                continue;
            foreach (var end in new[] { change.First, change.Second })
                if (TrackedOf(end) is NestedTracked { IsNew: false } copy && !deleting.Contains(copy) && IsDeletedAbove(copy))
                    Report(copy, null, SpoNestedConflictKind.ReferenceDeleted, LinkProperty(copy, change.Link.AssociationName));
        }

        if (conflicts is not null)
            throw new SpoNestedConflictException(conflicts, firstEntity!); // Safe: set with the first conflict.

        void Report(NestedTracked held, int? column, SpoNestedConflictKind kind, string? property = null)
        {
            firstEntity ??= held.Info.Metadata.ClrName;
            (conflicts ??= []).Add(new SpoNestedConflict(held.Entity, column is { } at ? held.Info.PropertyAt(at).ClrName : property, kind));
        }
    }

    // The name of the collection property an association has on the object's class.
    private static string? LinkProperty(Tracked held, string associationName) =>
        held.Info.Metadata.Associations.FirstOrDefault(a => a.AssociationName == associationName)?.Name;

    // A row the child read itself whose key a new object of an ancestor has: the child's changes are not that object's.
    private bool KeyTakenAbove(NestedTracked held) =>
        held.Source is null && ChainSource(held.Info.Identity, held.Id, out _, includeNew: true) is { IsNew: true };

    // Whether the column's value goes into the parent: the child changed it. A key never changes on a saved object.
    private static bool IsMerged(NestedTracked held, int column) =>
        !held.Info.IsKeyColumn(column) && held.Info.Slots(held.Entity)[column] is var slot and >= 0 && held.Entity.SpoIsChanged(slot);

    // A row the child read itself, which an ancestor loaded for itself: the two reads may differ although neither wrote anything, so the
    // ancestor's value is compared with what the child read.
    private bool DiffersAbove(NestedTracked held, int column)
    {
        if (held.Source is not null || held.Info.IsKeyColumn(column) || held.Info.Slots(held.Entity)[column] is not (var slot and >= 0))
            return false;
        for (var above = parent; above is not null; above = above.parent)
        {
            if (!above.map.TryGetValue(held.MapKey, out var record))
                continue;
            var info = held.Info;
            return ReferenceEquals(record.Info, info) && !record.Entity.SpoIsNotGranted(slot) && !record.Entity.SpoIsDelayedUnloaded(slot) && !held.Entity.SpoIsOriginalUnknown(slot)
                && !info.SameValue(column, StoredValue(info, record.Entity, column), info.OriginalValue(held.Entity, column));
        }
        return false;
    }

    private static object? StoredValue(EntityInfo info, SPOLiteObject entity, int column) =>
        info.ValueOf(entity, column) is var value && value is SPOLiteObject target ? target.SpoKeyObject : info.ToStored(column, value);

    // The reference of a column that the merge would write: the kind of conflict, or null when the parent can take it.
    private SpoNestedConflictKind? CheckReference(NestedTracked held, int column, HashSet<Tracked> inserting)
    {
        var (info, entity) = (held.Info, held.Entity);
        var property = info.PropertyAt(column);
        if (property.ReferencedType is not { } targetType || (!held.IsNew && !IsMerged(held, column)) || model.FindEntity(targetType) is not { } target)
            return null;
        var association = ReferenceOf(info, property);
        var known = association?.GetValue(entity) as SPOLiteObject;
        if (KeyValue(property.GetValue!(entity)) is not { } key)
            return null;
        if (key is string { Length: 0 })
            return SpoNestedConflictKind.ReferenceKeyEmpty;
        var targetKey = new SpoKeyValue(key);
        if (map.TryGetValue((target.Identity, targetKey), out var own))
        {
            if (own.IsNew)
                return inserting.Contains(own) ? null : SpoNestedConflictKind.ReferenceUnknown;
            return own is NestedTracked copy && IsDeletedAbove(copy) ? SpoNestedConflictKind.ReferenceDeleted : null;
        }
        if (ChainHides(target.Identity, targetKey))
            return SpoNestedConflictKind.ReferenceDeleted;
        // An object that was never saved and that nobody above holds: a new object that was deleted again, or one of another ObjectSpace.
        return known is { SpoIsReadOnly: false, SpoIsCommitted: false } && ChainSource(target.Identity, targetKey, out _, includeNew: true) is null
            ? SpoNestedConflictKind.ReferenceUnknown
            : null;
    }

    private static AssociationMetadata? ReferenceOf(EntityInfo info, PropertyMetadata property)
    {
        foreach (var association in info.Metadata.Associations)
            if (association.Kind == AssociationKind.Reference && association.ForeignKeyFieldNumbers.Count == 1
                && association.ForeignKeyFieldNumbers[0] == property.Number)
                return association;
        return null;
    }

    private static object? KeyValue(object? value) => value is SPOLiteObject target ? target.SpoKeyObject : value;

    // ---- Pass 2: the merge. Nothing is checked here, and an exception of application code does not stop it ----

    private (SpoCommitResult Result, SpoNestedCommittedEventArgs? Args) Merge(NestedChanges changes, ref List<Exception>? failures)
    {
        var target = parent!;
        // What each changed copy has not seen of the objects above it, taken before anything is written: it stays a conflict for later.
        var unseen = new bool[]?[changes.Updated.Count];
        for (var i = 0; i < unseen.Length; i++)
            unseen[i] = UnseenSlots(changes.Updated[i]);

        var inserted = new Tracked[changes.Inserted.Count];
        var updated = new Tracked[changes.Updated.Count];
        List<SPOLiteObject>? deleted = null;
        List<SpoLinkChange>? mergedLinks = null;
        // What the result lists apart: the restores and the purges of the child (card P1.F5b.7); Accept clears the mark.
        var restored = new bool[changes.Updated.Count];
        for (var i = 0; i < restored.Length; i++)
            restored[i] = changes.Updated[i].PendingRestore;
        List<SPOLiteObject>? purged = null;
        // The setters of the parent run the application's hooks and handlers: they may read and change the parent, as in a saving pass.
        var outer = target.BeginUserCode(UserCode.Passes, "CommitChanges");
        target.deferReferenceCollectionMoves = true;
        try
        {
            // The new objects and the targets first, so every reference finds the parent's instance.
            for (var i = 0; i < inserted.Length; i++)
                inserted[i] = InsertIntoParent(changes.Inserted[i]);
            for (var i = 0; i < updated.Length; i++)
                updated[i] = ParentRecordOf(changes.Updated[i])!; // Safe: an object deleted above is a conflict, found by CheckNested.
            foreach (var record in inserted)
                target.LinkReferences(record, ref failures);
            for (var i = 0; i < updated.Length; i++)
                ApplyToParent(changes.Updated[i], updated[i], ref failures);
            foreach (var held in changes.Deleted)
                if (ParentRecordOf(held) is { } record)
                {
                    // A soft delete writes the changed fields with the mark (D-123), so they go up in front of it.
                    var onlyByHook = held.ChangedByDeletingOnly && !held.Entity.SpoTouched && !record.Entity.SpoHasChanges;
                    ApplyToParent(held, record, ref failures);
                    if (onlyByHook)
                        record.Entity.SpoClearTouched();
                    try
                    {
                        DeleteInParent(held, record, onlyByHook);
                    }
#pragma warning disable CA1031 // as for a collection's handler above
                    catch (Exception failure)
#pragma warning restore CA1031
                    {
                        (failures ??= []).Add(failure);
                    }
                    DropRemovedFromCollections(held, record);
                    (held.Purge ? purged ??= [] : deleted ??= []).Add(record.Entity);
                }
            MergeChosenCompanies();
            // The links last: both ends have their instance of the parent by now.
            if (changes.Links.Count > 0)
                mergedLinks = MergeLinks(changes, inserted);
        }
        finally
        {
            target.deferReferenceCollectionMoves = false;
            target.EndUserCode(outer);
        }

        // The child: what it brought is clean, and each copy now stands for the parent's instance, with the versions of this moment.
        for (var i = 0; i < inserted.Length; i++)
            Accept(changes.Inserted[i], inserted[i], null);
        for (var i = 0; i < updated.Length; i++)
            Accept(changes.Updated[i], updated[i], unseen[i]);
        added.RemoveAll(static t => !t.IsNew);
        foreach (var held in changes.Deleted)
        {
            Queue(CollectionNote.Left, held); // notify after every deleted object has left the child
            if (model.Links.Count > 0)
                Queue(CollectionNote.LinksLeft, held);
            Ungroup(held);
            map.Remove(held.MapKey);
            held.Entity.SpoDetach();
            Note(SpoObjectsChangeKind.Removed, held.Entity);
        }
        retiredKeys.Clear();
        PruneMovedReferences();
        cascaded = null;
        ReleasedFiles = null;
        PruneCandidates();

        // The result is the child's own return value and the event's: one instance (card P1.F5b.7).
        List<SPOLiteObject>? onlyUpdated = null, onlyRestored = null;
        for (var i = 0; i < updated.Length; i++)
            (restored[i] ? onlyRestored ??= [] : onlyUpdated ??= []).Add(updated[i].Entity);
        var result = new SpoCommitResult([.. inserted.Select(static r => r.Entity)], onlyUpdated, deleted, onlyRestored, purged, mergedLinks, pending: false, nested: true);
        if (target.NestedCommitted is null)
            return (result, null);
        target.eventArgsCreated++;
        var gone = deleted is null && purged is null ? [] : (deleted ?? []).Concat(purged ?? []).ToList();
        return (result, new SpoNestedCommittedEventArgs(this, result, [.. inserted.Select(static r => r.Entity)], [.. updated.Select(static r => r.Entity)], gone));
    }

    // The parent's collections follow the merge, but their handlers run behind it (card P1.NESTCOLL; the notes are the parent's own): a handler that edits an object of
    // either ObjectSpace then edits it after the child's accept, so the edit stays pending instead of being cleared with the merged changes.
    private void QueueMergeNote(Action<List<Exception>> note) => (mergeNotes ??= []).Add(note);

    bool ISpoObjectOwner.DeferReferenceCollectionMove(SPOLiteObject item, SPOLiteObject? oldTarget, SPOLiteObject? newTarget,
        string associationName)
    {
        if (!deferReferenceCollectionMoves)
            return false;
        QueueMergeNote(thrown =>
        {
            if (oldTarget is not null && !item.SpoReferencePointsToCore(associationName, oldTarget))
                Tell(oldTarget.SpoFindCollectionCore(associationName), item, joined: false, thrown);
            // A removal handler may have changed the reference again. Do not join the abandoned collection. Neither does an object that
            // left meanwhile: the child deleted what the parent had only created.
            if (newTarget is not null && item.SpoOwner is not null && item.SpoReferencePointsToCore(associationName, newTarget))
                JoinMergeCollection(newTarget, associationName, item, thrown);
        });
        return true;
    }

    // The merge stands: the queued changes, in the order they were made. A handler that throws joins the failures; the others still run.
    private void RaiseMergeNotes(ref List<Exception>? failures)
    {
        if (mergeNotes is not { } notes)
            return;
        mergeNotes = null;
        var thrown = new List<Exception>();
        var outer = BeginUserCode(UserCode.AfterCommit, "CollectionChanged");
        try
        {
            foreach (var note in notes)
                note(thrown);
        }
        finally
        {
            EndUserCode(outer);
        }
        if (thrown.Count > 0)
            (failures ??= []).AddRange(thrown);
    }

    // The links of the child become pending links of the parent, as pairs of its instances: the parent's loaded collections follow, as when the
    // application adds or removes a link there. The same pair twice is one change; an add and a remove of one pair cancel (LinkChangeSet). A new
    // link to an object the child deletes is left out. A removed one is not: a soft delete keeps the links the object still has.
    private List<SpoLinkChange>? MergeLinks(NestedChanges changes, Tracked[] inserted)
    {
        var target = parent!;
        var made = new Dictionary<SPOLiteObject, SPOLiteObject>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < inserted.Length; i++)
            made[changes.Inserted[i].Entity] = inserted[i].Entity;
        List<LinkChangeSet.Change>? merged = null;
        foreach (var change in changes.Links)
        {
            if (EndInParent(change.First, made, !change.Added) is not { } first || EndInParent(change.Second, made, !change.Added) is not { } second)
                continue;
            var (link, joined) = (change.Link, change.Added);
            var pending = target.linkChanges ??= new();
            pending.Record(link, first, second, joined);
            // Opposite changes cancel in the set. The loaded collections still need the resulting move
            // unless a handler changes this pair again, including between the two notifications.
            var expected = pending.PendingChange(link, first, second);
            var name = link.AssociationName;
            target.QueueMergeNote(thrown =>
            {
                if (target.linkChanges?.PendingChange(link, first, second) != expected)
                    return;
                TellLinkEnd(first, name, second, joined, thrown);
                if (target.linkChanges?.PendingChange(link, first, second) == expected)
                    TellLinkEnd(second, name, first, joined, thrown);
            });
            (merged ??= []).Add(new LinkChangeSet.Change(link, first, second, joined));
        }
        linkChanges = null; // what the child brought is the parent's now
        return LinkChangesOf(merged);
    }

    // One end of a merged link: a new object's collection is made for it when it was not read yet.
    private static void TellLinkEnd(SPOLiteObject end, string name, SPOLiteObject other, bool joined, List<Exception> thrown)
    {
        if (joined)
            JoinMergeCollection(end, name, other, thrown);
        else
            Tell(end.SpoFindCollectionCore(name), other, joined: false, thrown);
    }

    // The parent's instance of one end of a child's link; null when it is gone above or, for a link that is not removed, when
    // the child deletes it.
    private SPOLiteObject? EndInParent(SPOLiteObject end, Dictionary<SPOLiteObject, SPOLiteObject> made, bool removed)
    {
        if (made.TryGetValue(end, out var created))
            return created;
        // Safe: the end was found tracked when the changes were collected, and a record of a nested ObjectSpace is a NestedTracked.
        var held = (NestedTracked)TrackedOf(end);
        if (held.IsNew || (held.PendingDelete && !removed))
            return null;
        return ParentRecordOf(held)?.Entity;
    }

    private bool[]? UnseenSlots(NestedTracked held)
    {
        bool[]? unseen = null;
        var slots = held.Info.Slots(held.Entity);
        foreach (var slot in slots)
            if (slot >= 0 && !held.Entity.SpoIsChanged(slot) && IsChangedAbove(held, slot))
                (unseen ??= new bool[slots.Max() + 1])[slot] = true;
        return unseen;
    }

    private void Accept(NestedTracked held, Tracked record, bool[]? unseen)
    {
        held.Entity.SpoAcceptChanges(); // a new object's Id is fixed from here on: the parent holds it (D-110)
        held.IsNew = false;
        held.PendingRestore = false;
        var slots = held.Info.Slots(held.Entity);
        var seen = new long[slots.Max() + 1];
        foreach (var slot in slots)
            if (slot >= 0)
                seen[slot] = unseen is not null && unseen[slot] ? -1 : record.Entity.SpoSlotVersion(slot);
        held.Source = record;
        // An unsaved object is the parent's from here on: its company is asked there, so a later choice there counts.
        if (HasNoRow(record))
            companyTable?.Remove(held.Entity);
        held.Seen = seen;
        held.Stamp = record.Entity.SpoChangeVersion;
    }

    // A new object of the child becomes a new object of the parent: the generated factory and slot copy, no AfterConstruction.
    private Tracked InsertIntoParent(NestedTracked held)
    {
        var target = parent!;
        var (info, source) = (held.Info, held.Entity);
        // Safe: every model entity derives from SPOLiteObject, and an object that was created has the generated factory.
        var entity = (SPOLiteObject)info.Metadata.CreateInstance!();
        target.Join(entity, target.SlotCountOf(info, entity), readOnly: false);
        entity.SpoBeginLoading();
        held.Id.SetOn(entity);
        entity.SpoCopyFrom(source);
        CloneArrays(info, entity);
        entity.SpoAbortLoading(); // not a loaded object: it stays new
        CopyCompany(source, entity);
        var record = target.AddCore(entity);
        entity.SpoFreezeId(); // the child's object refers to it by this Id
        var slots = info.Slots(entity);
        foreach (var slot in slots)
            if (slot >= 0 && source.SpoIsChanged(slot))
                entity.SpoMarkWritten(slot, KeyValue(source.SpoOldValue(slot)));
        target.Note(SpoObjectsChangeKind.Created, entity);
        return record;
    }

    // The two instances never share an array that could be edited in place; called while the copy is loading.
    private static void CloneArrays(EntityInfo info, SPOLiteObject entity)
    {
        foreach (var property in info.ColumnProperties.Where(static p => p.ClrType == typeof(byte[])))
            if (property.GetValue!(entity) is byte[] bytes) // Safe: a stored property has a getter and a setter.
                property.SetValue!(entity, bytes.Clone());
    }

    // The company this child chose for its copy of an unsaved object goes to the parent's object, which alone is committed.
    private void MergeChosenCompanies()
    {
        foreach (var tracked in map.Values)
            if (tracked is NestedTracked { PendingCompany: { } company, PendingDelete: false, Excluded: false } held && ParentRecordOf(held) is { } record)
            {
                parent!.ChooseCompany(record, company); // Safe: only a nested ObjectSpace commits here.
                held.PendingCompany = null;
            }
    }

    private void CopyCompany(SPOLiteObject from, SPOLiteObject to)
    {
        if (TryGetCompany(from, out var company))
            parent!.CompaniesW.AddOrUpdate(to, company);
    }

    // A new object's references were copied as keys: each learns the instance this ObjectSpace holds, and joins that object's collection.
    private void LinkReferences(Tracked record, ref List<Exception>? failures)
    {
        var (info, entity) = (record.Info, record.Entity);
        var refers = false;
        foreach (var property in info.ColumnProperties)
        {
            if (property.ReferencedType is not { } targetType || model.FindEntity(targetType) is not { } target
                || ReferenceOf(info, property) is not { } association || KeyValue(property.GetValue!(entity)) is not { } key)
                continue;
            refers = true;
            if (!map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var known) || known.Forgotten || !targetType.IsInstanceOfType(known.Entity))
                continue;
            association.SetValue(entity, known.Entity); // a system write: the key does not change
            var (owner, name) = (known.Entity, association.AssociationName);
            QueueMergeNote(thrown =>
            {
                if (entity.SpoReferencePointsToCore(name, owner))
                    JoinMergeCollection(owner, name, entity, thrown);
            });
        }
        if (refers)
            ((ISpoObjectOwner)this).OnReferenceChanged(entity);
    }

    private static void JoinMergeCollection(SPOLiteObject owner, string name, SPOLiteObject item, List<Exception> thrown)
    {
        try
        {
            owner.SpoJoinCollection(name, item);
        }
#pragma warning disable CA1031 // a collection's handler threw: the merge stands, so the failure is reported behind it
        catch (Exception failure)
#pragma warning restore CA1031
        {
            thrown.Add(failure);
        }
    }

    // The parent's record the child's changes go into: the one it was copied from when the parent holds it, else the parent's own for the key,
    // else one made now. Null when the object is gone above.
    private Tracked? ParentRecordOf(NestedTracked held)
    {
        var target = parent!;
        if (held.Source is { } source && ReferenceEquals(source.Entity.SpoOwner, target))
            return source;
        if (held.Source is { Entity.SpoOwner: null })
            return null; // never another object that took the key meanwhile
        if (target.map.TryGetValue(held.MapKey, out var record))
            return record;
        var info = held.Info;
        Tracked? from = null;
        // A nested parent copies what an ancestor holds, as it would on its own first touch.
        var entity = target.parent is null ? null : target.CopyFromChain(info, held.Id, includeNew: true, out from);
        if (entity is null)
        {
            // Nobody above holds it: the parent takes the row as the child read it, so the root's version check is the child's.
            entity = (SPOLiteObject)info.Metadata.CreateInstance!(); // Safe: as above.
            target.Join(entity, target.SlotCountOf(info, entity), readOnly: false);
            entity.SpoBeginLoading();
            held.Id.SetOn(entity);
            entity.SpoCopyFrom(held.Entity);
            var slots = info.Slots(entity);
            for (var column = 0; column < slots.Length; column++)
                if (IsMerged(held, column))
                    info.PropertyAt(column).SetValue!(entity, KeyValue(held.Entity.SpoOldValue(slots[column]))); // Safe: a stored property has a setter.
            CloneArrays(info, entity);
            entity.SpoEndLoading();
        }
        CopyCompany(held.Entity, entity);
        var loaded = target.NewLoaded(info, entity, held.Id, from);
        target.MapW[held.MapKey] = loaded;
        return loaded;
    }

    // The changed values go into the parent's instance through its setters, so its change bits, old values and events work as for the
    // application's own writes.
    private void ApplyToParent(NestedTracked held, Tracked record, ref List<Exception>? failures)
    {
        var target = parent!;
        var (info, source, entity) = (held.Info, held.Entity, record.Entity);
        var slots = info.Slots(source);
        Dictionary<PropertyMetadata, (ValueTypeMetadata ValueType, object?[] Parts)>? members = null;
        List<(int Slot, object? Old)>? memberSlots = null;
        for (var column = 0; column < slots.Length; column++)
        {
            if (!IsMerged(held, column))
                continue;
            // A value the child set back to what the parent holds changes nothing there. It still counts as a write for the other
            // children, exactly where writing it would have.
            if (IsSetBack(held, record, column))
            {
                if (!entity.SpoIsChanged(slots[column]))
                    entity.SpoNoteWrite(slots[column]);
                continue;
            }
            var property = info.PropertyAt(column);
            var value = property.GetValue!(source); // Safe: a stored property has a getter and a setter.
            // A member of a complex value type is set with the value's other members below.
            if (info.CollectMember(entity, property, value, ref members))
            {
                (memberSlots ??= []).Add((slots[column], property.GetValue!(entity)));
                continue;
            }
            if (property.ReferencedType is { } targetType)
                value = target.ReferenceValue(targetType, KeyValue(value));
            else if (value is byte[] bytes)
                value = bytes.Clone(); // the two objects never share an array that could be edited in place
            Write(entity, property, slots[column], value, ref failures);
        }
        if (members is not null)
        {
            try
            {
                EntityInfo.SetMembers(entity, members);
            }
#pragma warning disable CA1031 // the merge cannot stop half way: the failure is reported behind it
            catch (Exception failure)
#pragma warning restore CA1031
            {
                (failures ??= []).Add(failure);
                entity.SpoBeginLoading();
                EntityInfo.SetMembers(entity, members);
                entity.SpoAbortLoading();
                foreach (var (slot, _) in memberSlots!) // Safe: a member was collected with each value.
                    entity.SpoNoteWrite(slot);
            }
            foreach (var (slot, old) in memberSlots!) // Safe: as above.
                entity.SpoMarkWritten(slot, old);
        }

        if (held.PendingRestore && !record.PendingRestore)
        {
            if (record.PendingDelete)
                target.Note(SpoObjectsChangeKind.Undeleted, entity);
            (record.PendingDelete, record.Purge, record.PendingRestore) = (false, false, true);
            target.AddCandidate(record);
            target.QueueMergeNote(thrown => target.JoinCollections(record, thrown));
        }
    }

    // The child changed the column and set it back, and the parent holds that value. False whenever one of the two values is not at
    // hand, and for a protected column, which the merge writes as before.
    private static bool IsSetBack(NestedTracked held, Tracked record, int column)
    {
        var (info, source, entity) = (held.Info, held.Entity, record.Entity);
        var slot = info.Slots(source)[column];
        if (info.IsProtectedColumn(column) || source.SpoIsOriginalUnknown(slot) || source.SpoIsNotGranted(slot, original: true)
            || source.SpoIsNotGranted(slot) || source.SpoIsDelayedUnloaded(slot) || entity.SpoIsNotGranted(slot) || entity.SpoIsDelayedUnloaded(slot))
            return false;
        var current = StoredValue(info, source, column);
        return info.SameValue(column, current, info.OriginalValue(source, column)) && info.SameValue(column, StoredValue(info, entity, column), current);
    }

    // What the parent's reference takes: its instance of the target when it holds one, else the key.
    private object? ReferenceValue(Type targetType, object? key) =>
        key is not null && model.FindEntity(targetType) is { } target && map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var known)
        && !known.Forgotten && targetType.IsInstanceOfType(known.Entity)
            ? known.Entity
            : key;

    private static void Write(SPOLiteObject entity, PropertyMetadata property, int slot, object? value, ref List<Exception>? failures)
    {
        // Card P1.F5e.5: a delayed slot the parent never read has no old value to take, and reading it here would load it: the setter alone writes it.
        var unread = slot >= 0 && entity.SpoIsDelayedUnloaded(slot);
        var old = unread ? null : property.GetValue!(entity); // Safe: a stored property has a getter and a setter.
        try
        {
            property.SetValue!(entity, value);
        }
#pragma warning disable CA1031 // the merge cannot stop half way: the failure is reported behind it
        catch (Exception failure)
#pragma warning restore CA1031
        {
            (failures ??= []).Add(failure);
            // A changing hook that threw stored nothing (D-119): the value goes in past the setter's notifications.
            entity.SpoBeginLoading();
            property.SetValue!(entity, value);
            entity.SpoAbortLoading();
            entity.SpoNoteWrite(slot);
        }
        // A value the parent held already is written all the same, as the child's own change bit says (D-106).
        if (!unread)
            entity.SpoMarkWritten(slot, old);
    }

    // An object the child removed from a loaded collection of its owner (an aggregated item that is removed is deleted) leaves the parent's loaded
    // collection of that owner too. One the child only deleted stays in both until the root commit, as a delete in one ObjectSpace leaves it.
    private void DropRemovedFromCollections(NestedTracked held, Tracked record)
    {
        foreach (var reference in held.Info.Metadata.Associations)
        {
            if (reference.Kind != AssociationKind.Reference || reference.GetValue(held.Entity) is not SPOLiteObject owner
                || owner.SpoFindCollectionCore(reference.AssociationName) is not { IsLoaded: true } mine || mine is not IEnumerable items)
                continue;
            var contained = false;
            foreach (var item in items)
                contained |= ReferenceEquals(item, held.Entity);
            if (!contained && parent!.ReferenceTarget(record, reference, resolve: false) is { } above)
            {
                var name = reference.AssociationName;
                parent!.QueueMergeNote(thrown => Tell(above.SpoFindCollectionCore(name), record.Entity, joined: false, thrown));
            }
        }
    }

    // onlyByHook: the parent's object had no change of its own and the child's deleting hook set the merged ones, so the root asks no saving hook for them.
    private void DeleteInParent(NestedTracked held, Tracked record, bool onlyByHook)
    {
        var target = parent!;
        var purge = held.Purge;
        if (record.IsNew || !record.PendingDelete)
        {
            target.MarkDeleted(record); // a new object of the parent is untracked at once
            record.ChangedByDeletingOnly = onlyByHook && !record.Forgotten;
        }
        if (purge && !record.Forgotten)
        {
            (record.PendingDelete, record.Purge, record.PendingRestore) = (true, true, false);
            target.AddCandidate(record);
        }
    }
}
