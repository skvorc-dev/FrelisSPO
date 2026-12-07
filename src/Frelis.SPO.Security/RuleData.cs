using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

internal sealed record AccessRuleRow(Guid Id, Guid RoleId, Guid EntityId, int Operations, string? Criteria);

internal sealed record MemberGrantRow(Guid Id, Guid RoleId, Guid EntityId, int FieldNumber, int Operations);

internal sealed record ProtectedFieldRow(Guid Id, Guid EntityId, int FieldNumber);

internal sealed record OperationGrantRow(Guid Id, Guid RoleId, string Operation);

/// <summary>
/// The rows of the rule tables of one tenant, as stored (card P1.F14.4): roles and their graph, access rules, member grants, protected fields and named
/// operations. Read as they are; whether a rule is usable is decided by <see cref="RuleSet"/> and <see cref="RuleChecker"/>.
/// </summary>
internal sealed record RuleData(IReadOnlyList<RoleRow> Roles, IReadOnlyList<RoleEdge> Edges, IReadOnlyList<AccessRuleRow> AccessRules,
    IReadOnlyList<MemberGrantRow> MemberGrants, IReadOnlyList<ProtectedFieldRow> ProtectedFields, IReadOnlyList<OperationGrantRow> Operations)
{
    internal static Task<RuleData> LoadAsync(ISpoObjectSpace space, CancellationToken cancellationToken) => LoadAsync(space, true, cancellationToken).AsTask();

    /// <summary>Reads the rule tables; with <paramref name="async"/> false nothing is awaited that is not complete, so a synchronous call can run it.</summary>
    internal static async ValueTask<RuleData> LoadAsync(ISpoObjectSpace space, bool async, CancellationToken cancellationToken)
    {
        var roles = await ListAsync(space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)), async, cancellationToken).ConfigureAwait(false);
        var edges = async ? await RoleGraph.LoadAsync(space, cancellationToken).ConfigureAwait(false) : RoleGraph.Load(space);
        var rules = await ListAsync(space.Query<SpoAccessRule>().Select(r => new AccessRuleRow(r.Id, r.Role.Id, r.EntityId, r.Operations, r.Criteria)), async, cancellationToken)
            .ConfigureAwait(false);
        var grants = await ListAsync(space.Query<SpoMemberGrant>().Select(g => new MemberGrantRow(g.Id, g.Role.Id, g.EntityId, g.FieldNumber, g.Operations)), async, cancellationToken)
            .ConfigureAwait(false);
        var fields = await ListAsync(space.Query<SpoProtectedField>().Select(f => new ProtectedFieldRow(f.Id, f.EntityId, f.FieldNumber)), async, cancellationToken)
            .ConfigureAwait(false);
        var operations = await ListAsync(space.Query<SpoOperationGrant>().Select(o => new OperationGrantRow(o.Id, o.Role.Id, o.Operation)), async, cancellationToken)
            .ConfigureAwait(false);
        return new RuleData(roles, edges, rules, grants, fields, operations);
    }

    /// <summary>One list read that is asynchronous or synchronous, so every reader of the security tables has one code path (the pattern of the ObjectSpace itself).</summary>
    internal static async ValueTask<List<T>> ListAsync<T>(IQueryable<T> query, bool async, CancellationToken cancellationToken) =>
        async ? await query.ToListAsync(cancellationToken).ConfigureAwait(false) : query.ToList();
}
