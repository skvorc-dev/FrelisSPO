using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Where a derived persistent class sits in its hierarchy (D-84, card P1.F2b.1); null on <see cref="EntityMetadata.Hierarchy"/> for a root.</summary>
/// <remarks>Set by the generator. Experimental (D-64).</remarks>
public sealed class HierarchyMetadata
{
    /// <summary>Creates the description.</summary>
    /// <param name="rootId">The entity ID of the root: the first <c>[SpoEntity]</c> class above this one, whose base is a framework class.</param>
    /// <param name="parentId">The entity ID of the direct parent.</param>
    /// <param name="mode">How this class is stored.</param>
    /// <param name="tableId">The entity ID of the class whose table holds this class's fields: this class for <see cref="SpoInheritance.OwnTable"/>, otherwise the nearest ancestor that has a table.</param>
    /// <param name="parentSlotEnd">The first slot after the parent's fields: where this class's slots start.</param>
    /// <param name="parentFieldNumbers">The field numbers of the parent's chain (the framework base, the parents and the base classes), as the generator saw them.</param>
    /// <param name="typeName">The readable name from <see cref="SpoTypeNameAttribute"/>, or null for the class name.</param>
    public HierarchyMetadata(EntityId rootId, EntityId parentId, SpoInheritance mode, EntityId tableId, int parentSlotEnd, IEnumerable<int> parentFieldNumbers, string? typeName = null)
    {
        ArgumentNullException.ThrowIfNull(parentFieldNumbers);
        RootId = rootId;
        ParentId = parentId;
        Mode = mode;
        TableId = tableId;
        ParentSlotEnd = parentSlotEnd;
        ParentFieldNumbers = new ReadOnlyCollection<int>(parentFieldNumbers.ToArray());
        TypeName = typeName;
    }

    /// <summary>The entity ID of the root of the hierarchy.</summary>
    public EntityId RootId { get; }

    /// <summary>The entity ID of the direct parent.</summary>
    public EntityId ParentId { get; }

    /// <summary>How this class is stored.</summary>
    public SpoInheritance Mode { get; }

    /// <summary>The entity ID of the class whose table holds this class's fields.</summary>
    public EntityId TableId { get; }

    /// <summary>The first slot after the parent's fields.</summary>
    public int ParentSlotEnd { get; }

    /// <summary>The field numbers of the parent's chain at generation time; the activation check of card P1.F2b.2 compares them with the parent's own.</summary>
    public IReadOnlyList<int> ParentFieldNumbers { get; }

    /// <summary>The readable name for the <c>spo_types</c> table, or null for the class name.</summary>
    public string? TypeName { get; }
}
