using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>One navigation of an <c>Include</c> path with the navigations that follow it (<c>ThenInclude</c>); each node is one extra statement.</summary>
internal sealed class IncludeNode(AssociationMetadata association, EntityInfo owner, EntityInfo target)
{
    public AssociationMetadata Association { get; } = association;

    /// <summary>The entity that declares the navigation.</summary>
    public EntityInfo OwnerInfo { get; } = owner;

    /// <summary>The entity the navigation leads to.</summary>
    public EntityInfo TargetInfo { get; } = target;

    public List<IncludeNode> Children { get; } = [];
}
