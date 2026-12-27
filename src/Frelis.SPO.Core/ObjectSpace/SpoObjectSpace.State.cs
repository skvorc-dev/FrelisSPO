using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Rollback, ModifiedObjects, IsModified and the state readers (P1.F5.4, D-80, D-106, D-30): all in memory, none touches the database.
internal sealed partial class SpoObjectSpace
{
    public IReadOnlyList<SPOLiteObject> ModifiedObjects
    {
        get
        {
            var nested = EnterMemoryRead("ModifiedObjects");
            try
            {
                // A new array per call: the caller may delete, create or change objects while it walks the list.
                // New objects in the order they were created, then the stored ones that are changed or marked for delete.
                var modified = new List<SPOLiteObject>(added.Count);
                for (var i = 0; i < added.Count; i++)
                    modified.Add(added[i].Entity);
                foreach (var tracked in PendingSnapshot())
                    if (!tracked.IsNew && (IsPending(tracked) || IsWrittenInBlock(tracked.Entity)))
                        modified.Add(tracked.Entity);
                return modified.ToArray();
            }
            finally
            {
                Leave(nested);
            }
        }
    }

    public bool IsModified
    {
        get
        {
            var nested = Enter(CallKind.Read, "IsModified");
            try
            {
                return IsModifiedCore();
            }
            finally
            {
                Leave(nested);
            }
        }
    }

    private bool IsModifiedCore()
    {
        // What a running block has written is not committed, so it still counts as modified (D-86).
        if (added.Count > 0 || linkChanges is { Count: > 0 } || block is { HasWritten: true })
            return true;
        foreach (var tracked in PendingSnapshot())
            if (IsPending(tracked))
                return true;
        return false;
    }

    // D-96, card P1.F6.A13: the objects a commit may have to write, so it does not walk the identity map. An object joins on its first change
    // bit (ISpoObjectOwner.OnFirstChange), on add, and when it is marked for delete, purge or restore; it leaves when the next snapshot finds
    // nothing pending on it (after a commit, a rollback or a forget). A phase still tests the same conditions it tested on the map, so a
    // stale entry costs one test and never changes a result. The list is not a set of what changed: it holds a superset.
    private List<Tracked>? candidateList;
    private Tracked[]? candidateSnapshot; // the list as an array in map order; dropped when the list changes, so the phases of one commit share it
    // An object changed that the map could not find by its key (its Id was set past the setter): the next key rules walk the whole map, and
    // until they pass the objects with something pending are registered from it.
    private bool candidatesIncomplete;

    private void AddCandidate(Tracked tracked)
    {
        if (tracked.Candidate)
            return;
        tracked.Candidate = true;
        (candidateList ??= []).Add(tracked);
        candidateSnapshot = null;
    }

    void ISpoObjectOwner.OnFirstChange(SPOLiteObject entity)
    {
        // A new object joined when it was added, and a key that is not in the map yet (an Id that is being set) belongs to one.
        var info = InfoFor(entity.GetType());
        if (TryRecord(info, entity, out var tracked))
            AddCandidate(tracked);
        else
            candidatesIncomplete = true; // the Id was set past the setter (SystemSetId): the commit-time key rules must still see the object
    }

    // What the commit phases walk: the tracked objects with something pending, in the order the identity map lists them. A copy, since
    // a hook may change another object and so grow the list while a phase walks it.
    private Tracked[] PendingSnapshot()
    {
        if (candidatesIncomplete)
            foreach (var tracked in map.Values)
                if (tracked.IsNew || IsPending(tracked))
                    AddCandidate(tracked);
        PruneCandidates();
        if (candidateList is not { Count: > 0 } list)
            return [];
        if (candidateSnapshot is null)
        {
            var snapshot = list.ToArray();
            if (snapshot.Length > 1)
                Array.Sort(snapshot, static (a, b) => a.Order.CompareTo(b.Order));
            candidateSnapshot = snapshot;
        }
        return candidateSnapshot;
    }

    // Drops what has nothing pending any more, so a long-lived ObjectSpace does not keep the objects it once changed or deleted.
    private void PruneCandidates()
    {
        if (candidateList is not { Count: > 0 } list)
        {
            ForgetHiddenByMark();
            return;
        }
        var kept = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var tracked = list[i];
            if (!tracked.Forgotten && ReferenceEquals(tracked.Entity.SpoOwner, this) && (tracked.IsNew || IsPending(tracked) || IsWrittenInBlock(tracked.Entity)))
                list[kept++] = tracked;
            else
                tracked.Candidate = false;
        }
        if (kept < list.Count)
        {
            list.RemoveRange(kept, list.Count - kept);
            candidateSnapshot = null;
        }
        if (kept == 0)
            ForgetHiddenByMark();
    }

    // What the next commit would write for a stored object: a change bit (also for a value set back to its original, D-106) or a delete mark.
    // A child's choice of the company of an unsaved object is a change of the copy as well.
    private static bool IsPending(Tracked tracked) =>
        tracked.PendingDelete || tracked.PendingRestore || tracked.Entity.SpoHasChanges || tracked is NestedTracked { PendingCompany: not null };

    public bool IsModifiedObject(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Read, "IsModifiedObject");
        try
        {
            var tracked = TrackedOf(obj);
            return tracked.IsNew || IsPending(tracked) || IsWrittenInBlock(tracked.Entity);
        }
        finally
        {
            Leave(nested);
        }
    }

    public bool IsNewObject(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Read, "IsNewObject");
        try
        {
            // An object a running block inserted is new until the block commits (D-86).
            var tracked = TrackedOf(obj);
            return tracked.IsNew || IsInsertedInBlock(tracked.Entity);
        }
        finally
        {
            Leave(nested);
        }
    }

    public bool IsObjectToDelete(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Read, "IsObjectToDelete");
        try
        {
            return TrackedOf(obj).PendingDelete;
        }
        finally
        {
            Leave(nested);
        }
    }

    public SpoPendingIntent GetPendingIntent(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Read, "GetPendingIntent");
        try
        {
            return IntentOf(TrackedOf(obj));
        }
        finally
        {
            Leave(nested);
        }
    }

    // The same marks, in the same precedence, as the write phases of a commit read them. A settled object is a delete the running
    // transaction block has written: no later commit of the block writes it again (D-86).
    private static SpoPendingIntent IntentOf(Tracked tracked) =>
        tracked.Settled ? SpoPendingIntent.None
        : tracked.IsNew ? SpoPendingIntent.Insert
        : tracked.PendingDelete ? (tracked.Purge && tracked.Info.HasSoftDelete ? SpoPendingIntent.Purge : SpoPendingIntent.Delete)
        : tracked.PendingRestore ? SpoPendingIntent.Restore
        : tracked.Entity.SpoHasChanges || tracked is NestedTracked { PendingCompany: not null } ? SpoPendingIntent.Update
        : SpoPendingIntent.None;

    public bool IsGranted(SPOLiteObject obj, string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        var nested = Enter(CallKind.Read, "IsGranted");
        try
        {
            var tracked = TrackedOf(obj);
            var (info, entity) = (tracked.Info, tracked.Entity);
            var column = info.FindColumn(propertyName);
            if (column < 0)
                throw new ArgumentException(CoreMessages.ObjectSpaceNotAPersistentProperty(info.Metadata.ClrName, propertyName), nameof(propertyName));
            var slot = info.Slots(entity)[column];
            return slot < 0 || !entity.SpoIsNotGranted(slot);
        }
        finally
        {
            Leave(nested);
        }
    }

    public object? GetOriginalValue(SPOLiteObject obj, string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        var nested = EnterMemoryRead("GetOriginalValue");
        try
        {
            var tracked = TrackedOf(obj);
            var (info, entity) = (tracked.Info, tracked.Entity);
            // Card P1.F2b.12: a complex value type property answers with its whole original value, built from its member columns.
            if (info.ValueTypeColumns(propertyName) is { } valueColumns)
                return info.OriginalValueOf(entity, propertyName, valueColumns);
            var column = info.FindColumn(propertyName);
            if (column < 0)
                throw new ArgumentException(CoreMessages.ObjectSpaceNotAPersistentProperty(info.Metadata.ClrName, propertyName), nameof(propertyName));
            // The value at load or at the last commit: the kept old value of a changed slot. An unchanged property, and every property
            // of a new object, has no older value than the current one.
            var slot = info.Slots(entity)[column];
            // A value of load that was never read (field access, card P1.F10.9) is unknown: never a default that looks like data.
            if (slot >= 0 && entity.SpoIsNotGranted(slot, original: true))
                throw new SpoFieldNotGrantedException(info.Metadata.ClrName, propertyName);
            // The same for a delayed value that was not read (card P1.F5e.1), written since or not: its value of load was never loaded (SPO1450).
            // A question about the state runs no statement, so it does not load it either.
            if (slot >= 0 && entity.SpoIsDelayedUnloaded(slot, original: true))
                throw SpoObjectStateException.ForOriginalNotLoaded(info.Metadata.ClrName, propertyName);
            // Safe: a column of a usable entity has a property with a getter.
            var property = info.PropertyAt(column);
            // Inside a transaction block that wrote the object, the value from before the block is the original one (D-86).
            var before = slot >= 0 && !IsInsertedInBlock(entity) && ChangedBeforeBlock(entity) is { } earlier && earlier.IsChanged(slot) ? earlier : null;
            var changed = before is not null || (!tracked.IsNew && !IsInsertedInBlock(entity) && slot >= 0 && entity.SpoIsChanged(slot));
            var oldValue = before is not null ? before.OldValue(slot) : changed ? entity.SpoOldValue(slot) : null;
            // Safe: a column of a usable entity has a property with a getter.
            if (property.ReferencedType is null)
                return changed ? oldValue : property.GetValue!(entity);
            // A reference keeps its old target object when that was known, else the old key (D-83).
            var old = oldValue;
            // Asked by the name of its key property ([SpoKeyOf]): the key.
            if (propertyName != property.ClrName)
                return changed ? EntityInfo.StoredOld(old) : property.GetValue!(entity);
            // Asked by its own name: the target object, as the property answers. A target that is not in memory is not loaded here.
            if (!changed)
            {
                var association = info.Metadata.Associations.First(a => a.Kind == AssociationKind.Reference && a.Name == property.ClrName);
                return association.GetIsLoaded(entity)
                    ? association.GetValue(entity)
                    : throw new SpoNavigationNotLoadedException(info.Metadata.ClrName, property.ClrName);
            }
            if (old is null or SPOLiteObject)
                return old;
            return model.FindEntity(property.ReferencedType) is { } target && map.TryGetValue((target.Identity, new SpoKeyValue(old)), out var known)
                ? known.Entity
                : throw new SpoNavigationNotLoadedException(info.Metadata.ClrName, property.ClrName);
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <inheritdoc />
    public Guid GetTenantOf(SPOLiteObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        // A system ObjectSpace has no tenant (reading across tenants is card P1.F10.10).
        if (!model.TenantMode || rowScope.Tenant is not { } tenant)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NoTenant, CoreMessages.NoTenant());
        _ = TrackedOf(obj);
        return tenant;
    }

    /// <summary>The tracking entry of an object this ObjectSpace tracks; SPO1012 for any other object.</summary>
    private Tracked TrackedOf(SPOLiteObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var info = InfoFor(obj.GetType());
        // A null Id is the Id of no tracked object: the same "not tracked" error as for any other unknown instance.
        if (!TryRecord(info, obj, out var tracked))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotTracked, CoreMessages.ObjectSpaceNotTracked(info.Metadata.ClrName));
        return tracked;
    }

    /// <summary>
    /// Discards the pending change of one object in memory (D-183 (1), card P1.F5b.10): a changed object gets the values of load or of the
    /// last commit back, a delete, restore or purge mark is cleared, a new object leaves the ObjectSpace, and its pending many-to-many
    /// links are undone. Other objects are left as they are. No database call.
    /// </summary>
    public void Discard(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Commit, "Discard");
        try
        {
            var tracked = TrackedOf(obj);
            // A delete the running transaction block has written is the block's, as for Rollback (D-86).
            if (tracked.Settled)
                return;
            List<(SPOLiteObject Entity, List<string> Names)>? restored = null;
            // A mark can go from the object itself and, after a commit that did not finish, from what it owns.
            var marked = WatchesHiddenReferences && (tracked.PendingDelete || cascaded is not null) ? MarkedForDelete() : null;
            DiscardOne(tracked, ref restored);
            if (marked is not null)
                ResolveReferencesToUnmarked(marked, ref restored);
            PruneMovedReferences();
            PruneCandidates();
            RaisePropertiesChanged(restored);
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    private void DiscardOne(Tracked tracked, ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        // While the object is still tracked, so the loaded collections of both ends are found.
        UndoLinks(change => ReferenceEquals(change.First, tracked.Entity) || ReferenceEquals(change.Second, tracked.Entity));
        // What marked it on behalf of an owner runs again at the next commit: an owned object has no life of its own.
        ForgetCascadeOver(tracked);
        if (tracked.IsNew)
        {
            DiscardNewOwned(tracked, ref restored); // while its collections still know what it owns
            Forget(tracked);
            Note(SpoObjectsChangeKind.Removed, tracked.Entity);
            return;
        }
        UndoCascadeOf(tracked);
        Revert(tracked, ref restored);
    }

    // A stored object goes back to what it was loaded or last committed as: its marks are cleared, then its old values come back.
    private void Revert(Tracked tracked, ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        if (tracked is NestedTracked copy)
            copy.PendingCompany = null;
        var undeleted = ClearMarks(tracked);
        if (RestoreOldValues(tracked) is { } names)
            (restored ??= []).Add((tracked.Entity, names));
        if (undeleted)
            RejoinUndeleted(tracked);
    }

    // Drops the delete, purge and restore marks; true when the object was marked for delete or purge.
    private bool ClearMarks(Tracked tracked)
    {
        var undeleted = tracked.PendingDelete;
        if (undeleted)
            Note(SpoObjectsChangeKind.Undeleted, tracked.Entity);
        // A restore that is taken back leaves the object soft-deleted: it is hidden from its owner's collection again (D-83).
        if (tracked.PendingRestore)
            LeaveCollections(tracked);
        (tracked.PendingDelete, tracked.Purge, tracked.PendingRestore) = (false, false, false);
        return undeleted;
    }

    // A child that Remove took out of an aggregated collection is back in it (D-83); one that never left is not added twice.
    private void RejoinUndeleted(Tracked tracked)
    {
        if (!(tracked.Entity.SpoHasSystemFields && tracked.Entity.SystemIsDeleted))
        {
            JoinCollections(tracked);
            RejoinLinkedCollections(tracked);
        }
    }

    // The new objects a discarded new owner holds in its loaded aggregated associations have no life without it (D-83). A stored object
    // there keeps its own pending change.
    private void DiscardNewOwned(Tracked owner, ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        if (!owner.Info.HasAggregated)
            return;
        foreach (var association in owner.Info.Metadata.Associations)
        {
            if (!association.IsAggregated || !association.GetIsLoaded(owner.Entity))
                continue;
            var owned = association.GetValue(owner.Entity);
            if (owned is SPOLiteObject one)
                owned = new[] { one };
            if (owned is not System.Collections.IEnumerable all)
                continue;
            foreach (var item in all.Cast<SPOLiteObject>().ToList())
                if (TryTracked(item, out var tracked) && tracked.IsNew)
                    DiscardOne(tracked, ref restored);
        }
    }

    // Both directions, for an object that drops its own mark or leaves: what it marked, and that it was marked itself.
    private void ForgetCascadesOf(Tracked tracked)
    {
        if (cascaded is null)
            return;
        ForgetCascadeOver(tracked);
        UndoCascadeOf(tracked);
    }

    // The marks a commit that did not finish had put on what the object owns are taken back with the object's own mark; value changes stay.
    private void UndoCascadeOf(Tracked owner)
    {
        if (cascaded is null || !cascaded.Remove(owner, out var done))
            return;
        foreach (var owned in done.Marked)
        {
            if (owned.Forgotten || owned.Settled || !(owned.PendingDelete || owned.PendingRestore))
                continue;
            UndoCascadeOf(owned);
            if (ClearMarks(owned))
                RejoinUndeleted(owned);
        }
    }

    // An object that a cascade marked is discarded by itself: the owner's cascade is due again, so the next commit marks it again. What
    // else it marked is still known, for a later discard or reload of the owner.
    private void ForgetCascadeOver(Tracked owned)
    {
        if (cascaded is null)
            return;
        foreach (var (owner, done) in cascaded.Where(c => c.Value.Marked.Contains(owned)).ToList())
        {
            done.Marked.RemoveAll(marked => ReferenceEquals(marked, owned));
            cascaded[owner] = (Cascade.None, done.Marked);
        }
    }

    /// <summary>
    /// Discards every pending change in memory: changed objects get the values of load or of the last commit back, new objects leave
    /// the ObjectSpace, delete marks are cleared. No database call (D-80).
    /// </summary>
    /// <remarks>
    /// The old values go back through the system path (D-106): no <c>OnChanging</c>, no <c>OnChanged</c>, no change bit; only
    /// <c>PropertyChanged</c> is raised, once per restored property and after the whole object has its old values, so a bound view
    /// updates. A handler that throws passes its exception to the caller; everything before it is already rolled back. Refused from
    /// a commit, a hook or a handler (SPO1085): it is a "commit" kind of call for the rules of D-123.
    /// </remarks>
    public void Rollback()
    {
        var nested = Enter(CallKind.Commit, "Rollback");
        try
        {
            // The order of the notifications (D-79): RollingBack, PropertyChanged per restored property, ObjectsChanged,
            // ModifiedChanged, RolledBack. Everything is rolled back before the first PropertyChanged.
            Notify(RollingBack, "RollingBack");
            Core.Audit.AuditCustomEntries.Clear(this);
            ReleaseAllStaged(); // the new files go with the rollback (card P1.F5d.3)
            DropLoadGroups(); // what was loaded together before the rollback batches nothing any more (D-83)
            UndoLinks(); // while the new objects are still tracked: the pending links leave the loaded collections
            List<(SPOLiteObject Entity, List<string> Names)>? restored = null;
            List<Tracked>? marked = null;
            var watchesHiddenReferences = WatchesHiddenReferences;
            // Forget changes the map, so the entries are walked from a copy.
            foreach (var tracked in map.Values.ToArray())
            {
                if (tracked.IsNew)
                {
                    Forget(tracked);
                    Note(SpoObjectsChangeKind.Removed, tracked.Entity);
                    continue;
                }
                // Inside a transaction block (D-86) only what the block has not written is rolled back here: a delete it has
                // written stays marked, and an object it wrote goes back to the values it was written with. The block's own end
                // decides about the rest.
                if (!tracked.Settled)
                {
                    if (tracked.PendingDelete && watchesHiddenReferences)
                        (marked ??= []).Add(tracked);
                    Revert(tracked, ref restored);
                    Core.Audit.AuditReconstructor.ClearPendingRevert(tracked.Entity);
                }
            }
            if (marked is not null)
                ResolveReferencesToUnmarked(marked, ref restored);
            retiredKeys.Clear();
            PruneMovedReferences();
            cascaded = null;
            ReleasedFiles = null;
            PruneCandidates();

            RaisePropertiesChanged(restored);
            RaiseStateChanges();
            Notify(RolledBack, "RolledBack");
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    private static void RaisePropertiesChanged(List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        if (restored is not null)
            foreach (var (entity, names) in restored)
                foreach (var name in names)
                    entity.SpoRaisePropertyChanged(name);
    }

    private List<Tracked> MarkedForDelete() => [.. map.Values.Where(static t => t.PendingDelete)];

    private bool WatchesHiddenReferences => hiddenByMark is { Count: > 0 } || OpenChildren > 0;

    // A reference read for the first time while its target was marked for delete is loaded as nothing although its key stayed.
    // With the mark gone it gives the target again. Only those: a filter or a rule that hides a target still hides it.
    private void ResolveReferencesToUnmarked(List<Tracked> marked, ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        if (!WatchesHiddenReferences)
            return;
        var unmarked = new Dictionary<(string Entity, SpoKeyValue Key), Tracked>(marked.Count);
        foreach (var tracked in marked)
            if (!tracked.PendingDelete)
                unmarked[(tracked.Info.Identity, tracked.Key)] = tracked;
        ResolveReferencesToUnmarked(unmarked, ref restored);
    }

    private void ResolveReferencesToUnmarked(Dictionary<(string Entity, SpoKeyValue Key), Tracked> unmarked,
        ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        if (hiddenByMark is { Count: > 0 } hidden)
            ResolveLocalReferencesToUnmarked(unmarked, hidden, ref restored);
        foreach (var child in ChildrenNow())
            child.ResolveReferencesToUnmarked(unmarked, ref restored);
    }

    private void ResolveLocalReferencesToUnmarked(Dictionary<(string Entity, SpoKeyValue Key), Tracked> unmarked,
        HashSet<(SPOLiteObject Referrer, AssociationMetadata Association)> hidden, ref List<(SPOLiteObject Entity, List<string> Names)>? restored)
    {
        foreach (var reference in hidden.ToArray())
        {
            var (referrer, association) = reference;
            // A referrer that left, or a reference that was loaded or set again since, is no longer of interest.
            if (!TryTracked(referrer, out var tracked) || !association.GetIsLoaded(referrer) || association.GetValue(referrer) is not null)
            {
                hidden.Remove(reference);
                continue;
            }
            var column = tracked.Info.FindColumnByNumber(association.ForeignKeyFieldNumbers[0]);
            if (column < 0 || tracked.Info.PropertyAt(column).GetValue!(referrer) is not { } key
                || model.FindEntity(association.TargetClrType) is not { } target
                || !unmarked.TryGetValue((target.Identity, new SpoKeyValue(key)), out var owner)
                || !association.TargetClrType.IsInstanceOfType(owner.Entity))
                continue;
            if (ChainHides(owner.Info.Identity, owner.Key))
                continue;
            var resolved = parent is null ? owner.Entity : CopyOfAbove(owner.Info, owner.Key);
            if (resolved is null || !association.TargetClrType.IsInstanceOfType(resolved))
                continue;
            association.SetValue(referrer, resolved);
            (restored ??= []).Add((referrer, [association.Name]));
            hidden.Remove(reference);
        }
    }

    /// <summary>Puts the kept old value back into every changed property of a stored object; returns the restored property names, or null when none changed.</summary>
    private static List<string>? RestoreOldValues(Tracked tracked)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        if (!entity.SpoHasChanges)
            return null;
        var slots = info.Slots(entity);
        // Read first: ending the restore clears the old-value store.
        var old = new List<(int Column, object? Value, bool Unknown)>();
        for (var column = 0; column < slots.Length; column++)
            // A delayed value written without being read has no old value to put back (card P1.F5e.1): the slot goes back to not loaded.
            if (slots[column] >= 0 && entity.SpoIsChanged(slots[column]))
                old.Add((column, entity.SpoOldValue(slots[column]), entity.SpoIsDelayedUnloaded(slots[column], original: true)));

        var names = new List<string>(old.Count);
        entity.SpoBeginRestore();
        try
        {
            foreach (var (column, value, unknown) in old)
            {
                var property = info.PropertyAt(column);
                // Safe: a column of a usable entity has a property with a setter; in restore mode the setter only stores.
                if (!unknown)
                    property.SetValue!(entity, value);
                entity.SpoNoteWrite(slots[column]);
                names.Add(property.ClrName);
            }
        }
        finally
        {
            entity.SpoEndRestore();
        }
        return names;
    }
}
