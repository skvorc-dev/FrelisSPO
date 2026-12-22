using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.ObjectSpace;

// Lazy loading (D-83, cards P1.F5c.4a and P1.F5c.4b): reading an unloaded reference or collection loads it through the keyed-load
// path. The read is a call of this ObjectSpace like any other: it takes the busy guard, runs on the commit's transaction when one is
// open, and follows the rules for calls from hooks. The first read of a property loads it for its owner; the read of the same
// property of a second object of the same load group loads it for every object of the group that still lacks it.
internal sealed partial class SpoObjectSpace
{
    // Whether any tracked object may be in a load group; while false, nothing below looks anything up.
    private bool grouped;

    // The list of one load, for a class that has something to load lazily; read-only rows load nothing lazily and get none.
    private LoadGroup? GroupFor(EntityInfo info, int capacity)
    {
        if (readOnlyRows is not null || info.Metadata.Associations.Count == 0)
            return null;
        grouped = true;
        return new LoadGroup(capacity);
    }

    // The object belongs to the list of the most recent load that returned it, and to no older one.
    private static void Regroup(Tracked tracked, LoadGroup group)
    {
        tracked.Group?.Remove(tracked.GroupPlace);
        tracked.GroupPlace = group.Add(tracked.Entity);
        tracked.Group = group;
    }

    // The object is on its own: it left the ObjectSpace, is marked for delete, or was loaded or returned alone.
    private static void Ungroup(Tracked tracked)
    {
        if (tracked.Group is not { } group)
            return;
        group.Remove(tracked.GroupPlace);
        tracked.Group = null;
    }

    // Rollback, Refresh and Dispose: what was loaded together before batches nothing afterwards, and no list keeps an object alive.
    private void DropLoadGroups()
    {
        if (!grouped)
            return;
        foreach (var tracked in map.Values)
            tracked.Group = null;
        grouped = false;
    }

    // The owners one lazy read loads for: the object alone on the first read of the property in its group (and always for an object
    // that is in no group), every object of the group that still lacks the property from the read of a second object on.
    private IReadOnlyList<object> LazyOwners(EntityInfo info, SPOLiteObject entity, AssociationMetadata association, int position)
    {
        if (!grouped || !TryRecord(info, entity, out var tracked) || tracked.Group is not { } group)
            return [entity];
        var members = group.Touch(position, info.Metadata.Associations.Count);
        if (members.IsEmpty)
            return [entity];
        var owners = new List<object>(members.Length) { entity };
        var type = entity.GetType();
        foreach (var member in members)
            if (member is not null && !ReferenceEquals(member, entity) && member.GetType() == type && !association.GetIsLoaded(member))
                owners.Add(member);
        return owners;
    }

    // The read of a property: a sync database call, and refused where the model loads explicitly only.
    void ISpoObjectOwner.LoadNavigation(SPOLiteObject entity, string propertyName)
    {
        // Strict mode (UseExplicitLoading): nothing runs that the code did not ask for by name.
        if (ExplicitLoading)
            throw new SpoNavigationNotLoadedException(entity.SpoEntityName, propertyName);
        LazyLoadAsync(false, entity, propertyName, default).GetAwaiter().GetResult();
    }

    // Asked for by name (SpoCollection<T>.LoadAsync), so it also runs in strict mode.
    Task ISpoObjectOwner.LoadNavigationAsync(SPOLiteObject entity, string propertyName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LazyLoadAsync(true, entity, propertyName, cancellationToken);
    }

    private async Task LazyLoadAsync(bool async, SPOLiteObject entity, string propertyName, CancellationToken ct)
    {
        // An object outlives its ObjectSpace; what it did not load while the ObjectSpace was open, nothing can load any more.
        if (disposed || discarded)
            throw new SpoNavigationNotLoadedException(entity.SpoEntityName, propertyName, objectSpaceGone: true);
        // The busy guard, as for any call (D-123): free, or from a hook that may read. A read from OnLoading, or from another thread
        // while a call runs, is refused there (SPO1085, SPO1010).
        var nested = Enter(CallKind.Read, "Load");
        try
        {
            // In a browser host a sync database call would block the only thread: the typed error names the async way (P1.F5.3).
            ct = await BeginReadCallAsync(nested, ct, async, "LoadAsync").ConfigureAwait(false);
            await LoadNavigationInCallAsync(async, entity, propertyName, ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task LoadNavigationInCallAsync(bool async, SPOLiteObject entity, string propertyName, CancellationToken ct)
    {
        await EnsureOpenAsync(async, ct);
        var info = InfoFor(entity.GetType());
        var associations = info.Metadata.Associations;
        var position = 0;
        while (position < associations.Count && associations[position].Name != propertyName)
            position++;
        if (position == associations.Count)
            throw new SpoNavigationNotLoadedException(entity.SpoEntityName, propertyName);
        var association = associations[position];
        if (association.GetIsLoaded(entity))
            return; // loaded meanwhile, for example by a hook of this very call
        // The same path as Include and Load, so the identity map and the soft-delete rule are the same: a soft-deleted reference
        // target loads, soft-deleted children stay hidden.
        var target = InfoFor(association.TargetClrType);
        // Card P1.F5b.4: objects of a non-persistent class are only the ones in this ObjectSpace, which join their owners' collections
        // as they are created; nothing is read.
        if (target.IsNonPersistent)
        {
            if (association.Kind == AssociationKind.Collection)
                entity.SpoFindCollectionCore(association.AssociationName)?.SpoMarkLoaded(true);
            else if (TryTracked(entity, out var owner))
                _ = ReferenceTarget(owner, association, resolve: true);
            return;
        }
        var owners = LazyOwners(info, entity, association, position);
        var loaded = await LoadAssociationAsync(async, info, association, target, owners, includeDeleted: false, ct, auditRead: true);
        // D-180: the loaded objects are owners too (a collection's items, a generated reference's target).
        if (loaded.Count > 0 && Fills(target))
            await FillAtLoadAsync(async, loaded, ct);
    }
}
