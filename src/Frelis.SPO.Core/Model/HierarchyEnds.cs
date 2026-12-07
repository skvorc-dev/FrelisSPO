using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Model;

/// <summary>
/// The association ends of a hierarchy (D-84, card P1.F2b.8): a derived class's metadata lists its parent's ends first, the same objects,
/// so an object of the derived class loads and assigns them like its own. A walk over the whole model counts an end once, at the class
/// that declares it.
/// </summary>
internal static class HierarchyEnds
{
    /// <summary>Whether <paramref name="entity"/> has <paramref name="end"/> from its parent rather than declaring it.</summary>
    public static bool IsInherited(EntityMetadata entity, AssociationMetadata end, IReadOnlyDictionary<EntityId, EntityMetadata> byId) =>
        entity.Hierarchy is { } hierarchy && byId.TryGetValue(hierarchy.ParentId, out var parent) && Lists(parent, end);

    /// <summary>Whether <paramref name="ancestor"/> is <paramref name="entity"/> or one of its persistent parents.</summary>
    public static bool IsSameOrAncestor(EntityId ancestor, EntityMetadata entity, IReadOnlyDictionary<EntityId, EntityMetadata> byId)
    {
        for (EntityMetadata? at = entity; at is not null; at = at.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId) : null)
            if (at.Id == ancestor)
                return true;
        return false;
    }

    private static bool Lists(EntityMetadata entity, AssociationMetadata end)
    {
        foreach (var candidate in entity.Associations)
            if (ReferenceEquals(candidate, end))
                return true;
        return false;
    }
}
