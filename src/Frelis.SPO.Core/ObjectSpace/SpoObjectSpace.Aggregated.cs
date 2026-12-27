using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

// Aggregated children (D-83, card P1.F5c.5): what [SpoAggregated] names belongs to its owner. A commit that deletes, purges or
// restores an owner does the same to the owned objects, recursively, and loads the ones it needs itself; removing an object from
// an aggregated collection deletes it.
internal sealed partial class SpoObjectSpace
{
    // What a commit does to an owner, and so to what it owns.
    private enum Cascade : byte
    {
        None,
        Delete, // the owner is soft-deleted: its live owned objects are deleted
        Remove, // the owner's row goes (a hard delete or a purge): every owned row goes, the soft-deleted ones too
        Restore, // the owner is restored: the owned objects deleted together with it are restored
    }

    // The owners whose cascade already ran in this unit of work, with what it ran for: a retried commit and the later passes of
    // one commit read nothing again. Dropped by a commit, Rollback and Refresh.
    // Beside the kind, the objects that cascade marked: a discarded owner takes those marks back (card P1.F5b.10).
    private Dictionary<Tracked, (Cascade Kind, List<Tracked> Marked)>? cascaded;

    // Set while a cascade reads: the rows of objects that are marked for delete are returned too, because a row that only gets a
    // soft delete still holds its owner's row.
    private bool cascadeRead;

    private static Cascade CascadeOf(Tracked tracked) =>
        tracked.Forgotten || tracked.IsNew || tracked.Excluded ? Cascade.None // an owner left out of this commit takes nothing along in it
        : tracked.PendingDelete ? (tracked.Info.HasSoftDelete && !tracked.Purge ? Cascade.Delete : Cascade.Remove)
        : tracked.PendingRestore ? Cascade.Restore
        : Cascade.None;

    private bool IsCascadeDue(Tracked tracked) =>
        tracked.Info.HasAggregated && CascadeOf(tracked) is var kind and not Cascade.None
        && !(cascaded is not null && cascaded.TryGetValue(tracked, out var done) && done.Kind == kind);

    /// <summary>
    /// Marks what the pending owners own (card P1.F5c.5): deleted with a deleted owner, purged or hard-deleted with an owner whose
    /// row goes, restored with a restored owner; then the same for what those objects own. Reads what is not in memory: one keyed
    /// query per aggregated association over all owners of a kind. These are loads FrankenSPO runs itself, so they also run in a
    /// model that loads explicitly only.
    /// </summary>
    private async ValueTask CascadeAsync(bool async, CancellationToken ct)
    {
        if (!model.HasAggregated)
            return;
        // Card P1.F5d.1b: first, so what a replaced file owns goes with it.
        await ReleaseFilesAsync(async, ct);
        List<Tracked>? owners = null;
        foreach (var tracked in PendingSnapshot())
            if (IsCascadeDue(tracked))
                (owners ??= []).Add(tracked);
        if (owners is null)
            return;
        var unmarked = WatchesHiddenReferences ? new List<Tracked>() : null;
        while (owners.Count > 0)
        {
            var marked = new List<(Tracked Owner, Tracked Owned)>();
            foreach (var sameKind in owners.GroupBy(o => (o.Info, Kind: CascadeOf(o))).ToList())
            {
                var list = sameKind.ToList();
                foreach (var association in sameKind.Key.Info.Metadata.Associations)
                    if (association.IsAggregated && model.FindEntity(association.TargetClrType) is { IsReadable: true } target) // an abstract root reads its rows as their classes (D-84)
                        await CascadeAsync(async, sameKind.Key.Info, association, KeyedLoad.RowType(target), sameKind.Key.Kind, list, marked, unmarked, ct);
                foreach (var owner in list)
                {
                    var own = (cascaded ??= []).TryGetValue(owner, out var earlier) ? earlier.Marked : [];
                    own.AddRange(marked.Where(m => ReferenceEquals(m.Owner, owner)).Select(static m => m.Owned));
                    cascaded[owner] = (sameKind.Key.Kind, own);
                }
            }
            // What was just marked owns objects too.
            owners = marked.Select(static m => m.Owned).Where(IsCascadeDue).ToList();
        }
        if (unmarked is { Count: > 0 })
        {
            List<(SPOLiteObject Entity, List<string> Names)>? restored = null;
            ResolveReferencesToUnmarked(unmarked, ref restored);
            RaisePropertiesChanged(restored);
        }
        RaiseStateChanges();
    }

    private async ValueTask CascadeAsync(
        bool async, EntityInfo info, AssociationMetadata association, EntityInfo target, Cascade kind, List<Tracked> owners, List<(Tracked Owner, Tracked Owned)> marked, List<Tracked>? unmarked, CancellationToken ct)
    {
        List<(Tracked Owner, Tracked Owned)> pairs;
        if (association.Kind == AssociationKind.Reference)
            pairs = await OwnedTargetsAsync(async, info, association, target, owners, ct);
        else if (association.ForeignKeyFieldNumbers.Count == 0)
            return; // a collection on both ends has no owned rows
        else if (kind == Cascade.Delete)
            pairs = await LiveChildrenAsync(async, info, association, target, owners, ct);
        else
            pairs = await ChildRowsAsync(async, association, target, owners, ct);

        // D-135: a restore across a legacy marker finds what was deleted with its owner by the marker the rows hold. A client of a middle
        // tier reads no marker: the server's own cascade restores what the owner owns.
        Dictionary<Tracked, int>? ownerMarkers = null, ownedMarkers = null;
        if (kind == Cascade.Restore && info.HasDeleteMarker && target.HasDeleteMarker && remote is null && pairs.Count > 0)
        {
            ownerMarkers = await StoredMarkersAsync(async, info, [.. pairs.Select(static p => p.Owner).Distinct()], ct);
            ownedMarkers = await StoredMarkersAsync(async, target, [.. pairs.Select(static p => p.Owned).Distinct().Where(static t => !t.IsNew)], ct);
        }
        foreach (var (owner, owned) in pairs)
        {
            if (owned.Forgotten)
                continue;
            var softDeleted = owned.Info.HasSoftDelete && owned.Entity.SpoHasSystemFields && owned.Entity.SystemIsDeleted;
            switch (kind)
            {
                case Cascade.Delete:
                    // An object that is deleted already keeps its own time: it was not deleted with this owner.
                    if (softDeleted || owned.PendingDelete)
                        continue;
                    // Card P1.F5d.1b: a file without soft delete stays, still owned and readable, so restoring the owner needs nothing.
                    if (!owned.Info.HasSoftDelete && owned.Entity is Frelis.SPO.Abstractions.Files.SpoFileBase)
                        continue;
                    MarkDeleted(owned);
                    break;
                case Cascade.Remove:
                    if (owned.PendingDelete && (owned.Purge || !owned.Info.HasSoftDelete))
                        continue;
                    MarkRemoved(owned);
                    break;
                default:
                    // The marker (D-83): deleted in the same commit as the owner, so with exactly the owner's time.
                    if (!softDeleted || owned.PendingRestore || !(info.HasDeleteMarker
                            ? ownerMarkers is not null && ownerMarkers.TryGetValue(owner, out var mine) && ownedMarkers!.TryGetValue(owned, out var theirs) && mine == theirs
                            : owner.Entity.SystemDeletedAt is { } ownerTime && owned.Entity.SystemDeletedAt is { } ownedTime && SameInstant(ownerTime, ownedTime)))
                        continue;
                    if (owned.PendingDelete)
                    {
                        Note(SpoObjectsChangeKind.Undeleted, owned.Entity);
                        unmarked?.Add(owned);
                    }
                    (owned.PendingDelete, owned.Purge, owned.PendingRestore) = (false, false, true);
                    AddCandidate(owned);
                    JoinCollections(owned);
                    break;
            }
            marked.Add((owner, owned));
        }
    }

    // The row goes for real: a purge for a class with soft delete, a delete for one without. A new object is untracked.
    private void MarkRemoved(Tracked tracked)
    {
        if (tracked.IsNew)
        {
            MarkDeleted(tracked);
            return;
        }
        tracked.PendingRestore = false;
        if (!tracked.PendingDelete)
            Note(SpoObjectsChangeKind.DeleteMarked, tracked.Entity);
        (tracked.PendingDelete, tracked.Purge) = (true, tracked.Info.HasSoftDelete);
        AddCandidate(tracked);
        Ungroup(tracked);
    }

    // The target of an aggregated reference: loaded where it is not, deleted targets and targets marked for delete included.
    private async Task<List<(Tracked, Tracked)>> OwnedTargetsAsync(
        bool async, EntityInfo info, AssociationMetadata association, EntityInfo target, List<Tracked> owners, CancellationToken ct)
    {
        var unloaded = owners.FindAll(o => !association.GetIsLoaded(o.Entity));
        if (unloaded.Count > 0)
        {
            cascadeRead = true;
            try
            {
                await LoadAssociationAsync(async, info, association, target, unloaded.ConvertAll(static o => (object)o.Entity), includeDeleted: true, ct);
            }
            finally
            {
                cascadeRead = false;
            }
        }
        var pairs = new List<(Tracked, Tracked)>(owners.Count);
        foreach (var owner in owners)
            if (association.GetValue(owner.Entity) is SPOLiteObject owned && TryTracked(owned, out var tracked))
                pairs.Add((owner, tracked));
        return pairs;
    }

    // The children a soft-deleted owner takes with it: what its collection shows. A collection that is not loaded is loaded, for
    // all such owners at once.
    private async Task<List<(Tracked, Tracked)>> LiveChildrenAsync(
        bool async, EntityInfo info, AssociationMetadata association, EntityInfo target, List<Tracked> owners, CancellationToken ct)
    {
        var unloaded = owners.FindAll(o => !association.GetIsLoaded(o.Entity));
        if (unloaded.Count > 0)
            await LoadAssociationAsync(async, info, association, target, unloaded.ConvertAll(static o => (object)o.Entity), includeDeleted: false, ct);
        var pairs = new List<(Tracked, Tracked)>();
        foreach (var owner in owners)
            if (association.GetValue(owner.Entity) is IEnumerable children)
                foreach (var child in children)
                    if (child is SPOLiteObject owned && TryTracked(owned, out var tracked))
                        pairs.Add((owner, tracked));
        return pairs;
    }

    // Every child row of the owners, the soft-deleted ones and the ones marked for delete too: what must go before an owner's row
    // can go, and where a restore looks for what was deleted with the owner. Nothing is put into the owners' collections. A child
    // belongs to the owner its reference names in memory, as in a collection load.
    private async Task<List<(Tracked, Tracked)>> ChildRowsAsync(
        bool async, AssociationMetadata association, EntityInfo target, List<Tracked> owners, CancellationToken ct)
    {
        var byKey = new Dictionary<object, Tracked>(owners.Count);
        foreach (var owner in owners)
            byKey[owner.Key.ValueAt(0)] = owner;
        var number = association.ForeignKeyFieldNumbers[0];
        var reference = target.Metadata.Properties.First(p => p.Number == number);
        var column = target.Table.Columns[target.FindColumn(reference.ClrName)].Name;
        List<object?> rows;
        cascadeRead = true;
        try
        {
            rows = await ReadByKeysAsync(async, target, column, [.. byKey.Keys], hideDeleted: false, ct, null, owners[0].Info, association);
        }
        finally
        {
            cascadeRead = false;
        }

        var pairs = new List<(Tracked, Tracked)>(rows.Count);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
            if (row is SPOLiteObject child && seen.Add(child))
                Pair(child);
        // The children the rows did not bring: created in memory, or moved to one of the owners and not yet saved.
        if (movedReferences is not null)
            foreach (var moved in movedReferences)
                if (seen.Add(moved))
                    Pair(moved);
        return pairs;

        void Pair(SPOLiteObject child)
        {
            // Safe: a reference property of a usable entity has its generated getter. A child of a class below the item class is a
            // child too (D-84); the class is checked before the getter casts.
            if (TryTracked(child, out var tracked) && tracked.Info.Identity == target.Identity && association.TargetClrType.IsInstanceOfType(child)
                && reference.GetValue!(child) is { } key && byKey.TryGetValue(key, out var owner))
                pairs.Add((owner, tracked));
        }
    }

    private bool TryTracked(SPOLiteObject entity, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Tracked? tracked)
    {
        tracked = null;
        return model.FindEntity(entity.GetType()) is { } info && TryRecord(info, entity, out tracked);
    }

    // A new owner that is deleted is untracked at once, and so is what it owns in memory: nothing is read for an object without a row.
    private void ForgetOwned(Tracked owner)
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
            if (owned is not IEnumerable all)
                continue;
            foreach (var item in all.Cast<SPOLiteObject>().ToList())
                if (TryTracked(item, out var tracked))
                    MarkDeleted(tracked);
        }
    }

    // Remove on an aggregated collection (D-83): the child has no life without its owner, so it is deleted like by Delete.
    bool ISpoObjectOwner.DeleteRemoved(SPOLiteObject owner, string propertyName, SPOLiteObject item)
    {
        if (model.FindEntity(owner.GetType()) is not { HasAggregated: true } info
            || info.Metadata.Associations.FirstOrDefault(a => a.Name == propertyName) is not { IsAggregated: true, ForeignKeyFieldNumbers.Count: > 0 }
            || !TryTracked(item, out var tracked))
            return false;
        var nested = Enter(CallKind.Change, "Delete");
        try
        {
            MarkDeleted(tracked);
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
        return true;
    }
}
