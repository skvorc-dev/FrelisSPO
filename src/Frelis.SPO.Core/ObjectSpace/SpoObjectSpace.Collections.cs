using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.ObjectSpace;

// Keeping loaded collections right when the ObjectSpace itself changes what an object is (D-83, card P1.F5c.3b): an object that
// leaves the space or is deleted for good leaves the collections of the objects it refers to, a restored one joins them again, and
// a reloaded owner's collections are unloaded. A change of a reference by the application is handled by the reference setter itself.
internal sealed partial class SpoObjectSpace
{
    // What an accept does to loaded collections. A commit only queues it (card P1.COLLCHG): a CollectionChanged handler runs once every
    // object is accepted, so what it edits stays pending, and a throwing handler cannot leave the accept half done.
    private enum CollectionNote
    {
        Left,
        LinksLeft,
        Joined,
    }

    private void Queue(CollectionNote note, Tracked tracked) => (collectionNotes ??= []).Add((note, tracked));

    // Behind a commit that stands: the queued changes, in the order they were queued. A handler that throws joins the failures.
    private void RaiseCollectionNotes(ref List<Exception>? failures)
    {
        if (collectionNotes is not { } notes)
            return;
        collectionNotes = null;
        var thrown = new List<Exception>();
        var outer = BeginUserCode(UserCode.AfterCommit, "CollectionChanged");
        try
        {
            foreach (var (note, tracked) in notes)
                switch (note)
                {
                    case CollectionNote.Left:
                        LeaveCollections(tracked, thrown);
                        break;
                    case CollectionNote.LinksLeft:
                        LeaveLinkedCollections(tracked, thrown);
                        break;
                    default:
                        JoinCollections(tracked, thrown);
                        break;
                }
        }
        finally
        {
            EndUserCode(outer);
        }
        if (thrown.Count > 0)
            (failures ??= []).AddRange(thrown);
    }

    // One collection gains or loses one object. With a list, what a handler throws goes into it and the other collections are still done.
    private static void Tell(SpoCollection? collection, SPOLiteObject item, bool joined, List<Exception>? failures)
    {
        try
        {
            if (joined)
                collection?.SpoItemJoined(item);
            else
                collection?.SpoItemLeft(item);
        }
#pragma warning disable CA1031 // every collection is told; what the handlers threw is reported together behind the commit (D-124)
        catch (Exception ex) when (failures is not null)
#pragma warning restore CA1031
        {
            failures.Add(ex);
        }
    }

    /// <summary>The object no longer counts as a child: it leaves the loaded collection of every object it refers to (and is no longer pending for an unloaded one).</summary>
    private static void LeaveCollections(Tracked tracked, List<Exception>? failures = null)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
            if (associations[i].Kind == AssociationKind.Reference && associations[i].GetValue(tracked.Entity) is SPOLiteObject target)
                Tell(target.SpoFindCollectionCore(associations[i].AssociationName), tracked.Entity, joined: false, failures);
    }

    /// <summary>The object counts as a child again: it joins the loaded collection of every object it refers to, when that object is in memory.</summary>
    private void JoinCollections(Tracked tracked, List<Exception>? failures = null)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
        {
            if (associations[i].Kind != AssociationKind.Reference)
                continue;
            if (ReferenceTarget(tracked, associations[i], resolve: true) is { } target)
                Tell(target.SpoFindCollectionCore(associations[i].AssociationName), tracked.Entity, joined: true, failures);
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
