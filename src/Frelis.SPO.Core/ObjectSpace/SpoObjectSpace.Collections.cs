using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.ObjectSpace;

// Keeping loaded collections right when the ObjectSpace itself changes what an object is (D-83, card P1.F5c.3b): an object that
// leaves the space or is deleted for good leaves the collections of the objects it refers to, a restored one joins them again, and
// a reloaded owner's collections are unloaded. A change of a reference by the application is handled by the reference setter itself.
internal sealed partial class SpoObjectSpace
{
    /// <summary>The object no longer counts as a child: it leaves the loaded collection of every object it refers to (and is no longer pending for an unloaded one).</summary>
    private static void LeaveCollections(Tracked tracked)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
            if (associations[i].Kind == AssociationKind.Reference && associations[i].GetValue(tracked.Entity) is SPOLiteObject target)
                target.SpoFindCollectionCore(associations[i].AssociationName)?.SpoItemLeft(tracked.Entity);
    }

    /// <summary>The object counts as a child again: it joins the loaded collection of every object it refers to, when that object is in memory.</summary>
    private void JoinCollections(Tracked tracked)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
        {
            if (associations[i].Kind != AssociationKind.Reference)
                continue;
            if (ReferenceTarget(tracked, associations[i], resolve: true) is { } target)
                target.SpoFindCollectionCore(associations[i].AssociationName)?.SpoItemJoined(tracked.Entity);
        }
    }

    /// <summary>The collections of the object are what the database says again: the ones that exist are unloaded, and the next load fills them.</summary>
    private static void UnloadCollections(Tracked tracked)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
            if (associations[i].Kind == AssociationKind.Collection)
                tracked.Entity.SpoFindCollectionCore(associations[i].AssociationName)?.SpoMarkLoaded(false);
    }

    /// <summary>The targets the object's references know, by association: taken before a row is applied, compared afterwards.</summary>
    private static SPOLiteObject?[]? ReferenceTargets(Tracked tracked)
    {
        var associations = tracked.Info.Metadata.Associations;
        SPOLiteObject?[]? targets = null;
        for (var i = 0; i < associations.Count; i++)
            if (associations[i].Kind == AssociationKind.Reference && associations[i].GetValue(tracked.Entity) is SPOLiteObject target)
                (targets ??= new SPOLiteObject?[associations.Count])[i] = target;
        return targets;
    }

    /// <summary>
    /// After a row was applied to the object: a reference whose key changed takes the object out of the collection of the target it
    /// knew, and into the collection of the tracked object with the new key.
    /// </summary>
    private void FollowReloadedReferences(Tracked tracked, SPOLiteObject?[]? before)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
        {
            if (associations[i].Kind != AssociationKind.Reference)
                continue;
            var old = before?[i];
            var now = associations[i].GetValue(tracked.Entity) as SPOLiteObject;
            if (ReferenceEquals(old, now) && old is not null)
                continue; // the same row as before
            old?.SpoFindCollectionCore(associations[i].AssociationName)?.SpoItemLeft(tracked.Entity);
            if (ReferenceTarget(tracked, associations[i], resolve: true) is { } target && !ReferenceEquals(target, old))
                target.SpoFindCollectionCore(associations[i].AssociationName)?.SpoItemJoined(tracked.Entity);
        }
    }

    // The object a reference points to when it is in memory: the target the reference knows, else the tracked object with the stored
    // key, which the reference then learns (a system write: the key does not change).
    private SPOLiteObject? ReferenceTarget(Tracked tracked, AssociationMetadata reference, bool resolve)
    {
        if (reference.GetValue(tracked.Entity) is SPOLiteObject known)
            return known;
        var number = reference.ForeignKeyFieldNumbers[0];
        var column = tracked.Info.FindColumnByNumber(number);
        if (column < 0 || tracked.Info.PropertyAt(column).GetValue!(tracked.Entity) is not { } key || model.FindEntity(reference.TargetClrType) is not { } target
            || !map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var owner))
            return null;
        if (resolve)
            reference.SetValue(tracked.Entity, owner.Entity);
        return owner.Entity;
    }
}
