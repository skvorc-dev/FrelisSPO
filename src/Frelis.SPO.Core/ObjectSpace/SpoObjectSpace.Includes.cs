using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Core.ObjectSpace;

// Include: every node of the path tree is one more keyed load (D-63, D-83); nothing is joined back to the parent.
internal sealed partial class SpoObjectSpace
{
    private async Task LoadIncludesAsync(bool async, IReadOnlyList<object> roots, IReadOnlyList<IncludeNode> nodes, bool includeDeleted, CancellationToken ct)
    {
        if (remote is not null)
            throw new InvalidOperationException("A remote ObjectSpace takes the rows of its includes from the answer.");
        foreach (var node in nodes)
            await LoadNodeAsync(async, node, roots, includeDeleted, ct);
    }

    private async Task LoadNodeAsync(bool async, IncludeNode node, IReadOnlyList<object> parents, bool includeDeleted, CancellationToken ct)
    {
        if (parents.Count == 0)
            return;
        var loaded = await LoadAssociationAsync(async, node.OwnerInfo, node.Association, node.TargetInfo, parents, includeDeleted, ct, cacheRender: true, auditRead: true);
        foreach (var child in node.Children)
            await LoadNodeAsync(async, child, loaded, includeDeleted, ct);
    }
}
