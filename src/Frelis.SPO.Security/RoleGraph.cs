using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

/// <summary>One edge of the implied-role graph as read from the table: the edge's own key, the role that implies and the role it implies.</summary>
internal sealed record RoleEdge(Guid Id, Guid Role, Guid Implied);

/// <summary>One role of a tenant as read from the table.</summary>
internal sealed record RoleRow(Guid Id, string Name, bool IsAdministrative);

/// <summary>
/// The implied-role graph of one tenant (card P1.F14.3, D-89): holding a role also holds every role it implies, and so on. The closure keeps a visited
/// set, so a graph that holds a cycle (which the write rule keeps out, but data written around it could still hold) ends and gives the same answer.
/// </summary>
internal sealed class RoleGraph
{
    private readonly Dictionary<Guid, List<Guid>> implied = [];

    internal RoleGraph(IEnumerable<RoleEdge> edges)
    {
        foreach (var edge in edges)
        {
            if (!implied.TryGetValue(edge.Role, out var list))
                implied[edge.Role] = list = [];
            list.Add(edge.Implied);
        }
    }

    /// <summary>The roles themselves and every role they imply, directly or not.</summary>
    internal HashSet<Guid> Closure(IEnumerable<Guid> roles)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>(roles);
        while (pending.Count > 0)
        {
            var role = pending.Pop();
            if (!visited.Add(role) || !implied.TryGetValue(role, out var next))
                continue;
            foreach (var step in next)
                pending.Push(step);
        }
        return visited;
    }

    /// <summary>Whether an edge from <paramref name="role"/> to <paramref name="impliedRole"/> closes a cycle: the implied role already reaches the role.</summary>
    internal bool ClosesCycle(Guid role, Guid impliedRole) => Closure([impliedRole]).Contains(role);

    /// <summary>The edges of the table, then the changes this commit holds on top: a new or moved edge replaces what the table says, a deleted one is gone.</summary>
    internal static RoleGraph Overlay(IEnumerable<RoleEdge> stored, ISpoObjectSpace space)
    {
        var edges = stored.ToDictionary(e => e.Id);
        foreach (var tracked in space.ModifiedObjects.OfType<SpoRoleImplies>())
        {
            if (space.IsObjectToDelete(tracked))
                edges.Remove(tracked.Id);
            else if (tracked.Role is { } from && tracked.ImpliedRole is { } to)
                edges[tracked.Id] = new RoleEdge(tracked.Id, from.Id, to.Id);
        }
        return new RoleGraph(edges.Values);
    }

    /// <summary>The edges of the table together with every edge this commit adds, changes or deletes: what could be reached before or after the commit.</summary>
    internal static RoleGraph Union(IEnumerable<RoleEdge> stored, ISpoObjectSpace space)
    {
        var edges = stored.ToList();
        foreach (var tracked in space.ModifiedObjects.OfType<SpoRoleImplies>())
            if (tracked.Role is { } from && tracked.ImpliedRole is { } to)
                edges.Add(new RoleEdge(tracked.Id, from.Id, to.Id));
        return new RoleGraph(edges);
    }

    internal static List<RoleEdge> Load(ISpoObjectSpace space) =>
        [.. space.Query<SpoRoleImplies>().Select(e => new RoleEdge(e.Id, e.Role.Id, e.ImpliedRole.Id))];

    internal static async Task<List<RoleEdge>> LoadAsync(ISpoObjectSpace space, CancellationToken cancellationToken) =>
        await space.Query<SpoRoleImplies>().Select(e => new RoleEdge(e.Id, e.Role.Id, e.ImpliedRole.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
}
