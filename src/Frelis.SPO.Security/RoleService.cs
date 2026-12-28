using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

internal sealed class RoleService(SecurityRealm realm, RuleModel model, IReadOnlyList<EntityMetadata> entities) : ISpoRoleService
{
    private readonly RuleChecker checker = new(model);

    // The synchronous path uses only synchronous reads and never awaits incomplete work.
    public IReadOnlyList<SpoRoleData> GetRoles(ISpoObjectSpace space) => ReadAsync(space, null, false, default).GetAwaiter().GetResult();
    public Task<IReadOnlyList<SpoRoleData>> GetRolesAsync(ISpoObjectSpace space, CancellationToken cancellationToken) => ReadAsync(space, null, true, cancellationToken);
    public SpoRoleData? GetRole(ISpoObjectSpace space, string name) => ReadOneAsync(space, name, false, default).GetAwaiter().GetResult();
    public Task<SpoRoleData?> GetRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken) => ReadOneAsync(space, name, true, cancellationToken);
    public Guid SaveRole(ISpoObjectSpace space, SpoRoleData role, bool removeProblems) => SaveAsync(space, role, removeProblems, false, default).GetAwaiter().GetResult();
    public Task<Guid> SaveRoleAsync(ISpoObjectSpace space, SpoRoleData role, bool removeProblems, CancellationToken cancellationToken) => SaveAsync(space, role, removeProblems, true, cancellationToken);
    public void DeleteRole(ISpoObjectSpace space, string name) => DeleteAsync(space, name, false, default).GetAwaiter().GetResult();
    public Task DeleteRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken) => DeleteAsync(space, name, true, cancellationToken);
    public IReadOnlyList<SpoProtectedFieldInfo> GetProtectedFields(ISpoObjectSpace space) => ReadProtectionsAsync(space, false, default).GetAwaiter().GetResult();
    public Task<IReadOnlyList<SpoProtectedFieldInfo>> GetProtectedFieldsAsync(ISpoObjectSpace space, CancellationToken cancellationToken) => ReadProtectionsAsync(space, true, cancellationToken);
    public void SetFieldProtected(ISpoObjectSpace space, EntityId entity, string field, bool isProtected) => ProtectAsync(space, entity, field, isProtected, false, default).GetAwaiter().GetResult();
    public Task SetFieldProtectedAsync(ISpoObjectSpace space, EntityId entity, string field, bool isProtected, CancellationToken cancellationToken) => ProtectAsync(space, entity, field, isProtected, true, cancellationToken);

    private ValueTask RequireAsync(ISpoObjectSpace space, bool async, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space is not SpoObjectSpace { IsRemote: false, IsNested: false, IsNonPersistent: false } local
            || !ReferenceEquals(local.Model.ContextAdmission, realm)
            || local.Model.TenantMode && local.Context.TenantId is null)
            throw SpoSecurityException.UserServiceSpace();
        return SecurityDataRules.RequireAsync(space, null, Guid.Empty, async, token);
    }

    private sealed record Rows(List<SpoAccessRule> Rules, List<SpoMemberGrant> Fields, List<SpoOperationGrant> Operations, List<SpoRoleImplies> Edges);

    private static async Task<Rows> ReadRowsAsync(ISpoObjectSpace space, Guid? role, bool async, CancellationToken token)
    {
        var rules = space.Query<SpoAccessRule>();
        var fields = space.Query<SpoMemberGrant>();
        var operations = space.Query<SpoOperationGrant>();
        var edges = space.Query<SpoRoleImplies>();
        if (role is { } id)
        {
            rules = rules.Where(r => r.RoleId == id);
            fields = fields.Where(r => r.RoleId == id);
            operations = operations.Where(r => r.RoleId == id);
            edges = edges.Where(r => r.RoleId == id);
        }
        return new(
            await CurrentAsync(space, rules, r => role is null || r.RoleId == role, async, token).ConfigureAwait(false),
            await CurrentAsync(space, fields, r => role is null || r.RoleId == role, async, token).ConfigureAwait(false),
            await CurrentAsync(space, operations, r => role is null || r.RoleId == role, async, token).ConfigureAwait(false),
            await CurrentAsync(space, edges, r => role is null || r.RoleId == role, async, token).ConfigureAwait(false));
    }

    private static async Task<List<T>> CurrentAsync<T>(ISpoObjectSpace space, IQueryable<T> query, Func<T, bool> matches, bool async, CancellationToken token)
        where T : SPOLiteObject
    {
        var stored = await RuleData.ListAsync(query, async, token).ConfigureAwait(false);
        return [.. stored.Concat(space.ModifiedObjects.OfType<T>().Where(space.IsNewObject)).Where(r => matches(r) && !space.IsObjectToDelete(r))];
    }

    private static Task<List<SpoRole>> RolesAsync(ISpoObjectSpace space, bool async, CancellationToken token) =>
        CurrentAsync(space, space.Query<SpoRole>(), static _ => true, async, token);

    private async Task<SpoRoleData?> ReadOneAsync(ISpoObjectSpace space, string name, bool async, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(name);
        return (await ReadAsync(space, name, async, token).ConfigureAwait(false)).SingleOrDefault();
    }

    private async Task<IReadOnlyList<SpoRoleData>> ReadAsync(ISpoObjectSpace space, string? name, bool async, CancellationToken token)
    {
        await RequireAsync(space, async, token).ConfigureAwait(false);
        using var elevated = PackageReads.Elevate(space);
        var roles = await RolesAsync(space, async, token).ConfigureAwait(false);
        var names = roles.ToDictionary(r => r.Id, r => r.Name);
        var selected = name is null ? roles : roles.Where(r => string.Equals(r.Name, name, StringComparison.Ordinal)).ToList();
        if (selected.Count == 0)
            return [];
        var rows = await ReadRowsAsync(space, name is null ? null : selected[0].Id, async, token).ConfigureAwait(false);
        var rules = rows.Rules.ToLookup(r => r.RoleId);
        var fields = rows.Fields.ToLookup(r => r.RoleId);
        var operations = rows.Operations.ToLookup(r => r.RoleId);
        var edges = rows.Edges.ToLookup(r => r.RoleId);
        var result = new List<SpoRoleData>(selected.Count);
        foreach (var role in selected.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var problems = new List<SpoRoleProblem>();
            var goodRules = new List<SpoRoleRule>();
            var goodFields = new List<SpoRoleField>();
            var goodOperations = new List<string>();
            foreach (var rule in rules[role.Id])
                if (Problem(rule, role.Name, out var criteria) is { } problem)
                    problems.Add(problem);
                else
                    goodRules.Add(new(new(rule.EntityId), (SpoOperations)rule.Operations, criteria));
            foreach (var field in fields[role.Id])
                if (Problem(field) is { } problem)
                    problems.Add(problem);
                else if (FieldName(field.EntityId, field.FieldNumber) is { } fieldName)
                    goodFields.Add(new(new(field.EntityId), fieldName, (SpoOperations)field.Operations));
            foreach (var operation in operations[role.Id])
                if (Problem(operation) is { } problem)
                    problems.Add(problem);
                else
                    goodOperations.Add(operation.Operation);
            result.Add(new SpoRoleData
            {
                Id = role.Id, Name = role.Name, Version = checked((int)role.Version),
                IsAdministrative = role.IsAdministrative, IsCodeDefined = role.IsCodeDefined,
                Rules = goodRules, Fields = goodFields, Operations = goodOperations, Problems = problems,
                Implies = edges[role.Id].Where(e => names.ContainsKey(e.ImpliedRoleId)).Select(e => names[e.ImpliedRoleId]).Order(StringComparer.Ordinal).ToArray(),
            });
        }
        return result.AsReadOnly();
    }

    private SpoRoleProblem? Problem(SpoAccessRule row, string name, out Frelis.SPO.Abstractions.Query.SpoFilter? criteria)
    {
        var problem = checker.Check(new AccessRuleRow(row.Id, row.RoleId, row.EntityId, row.Operations, row.Criteria), name, out criteria);
        if (problem is null && criteria is not null && model.ReferencePathIn(row.EntityId, criteria) is not null)
            problem = SpoRuleProblemKind.CriteriaReferencePath;
        return problem is { } kind ? new(kind, new EntityId(row.EntityId)) : null;
    }

    private SpoRoleProblem? Problem(SpoMemberGrant row) =>
        checker.Check(new MemberGrantRow(row.Id, row.RoleId, row.EntityId, row.FieldNumber, row.Operations)) is { } kind
            ? new(kind, new EntityId(row.EntityId), row.FieldNumber) : null;

    private static SpoRoleProblem? Problem(SpoOperationGrant row) =>
        RuleChecker.Check(new OperationGrantRow(row.Id, row.RoleId, row.Operation)) is { } kind ? new(kind, Operation: row.Operation) : null;

    private string? FieldName(Guid entity, int number)
    {
        foreach (var id in model.AncestorsOrSelf(entity))
            if (entities.FirstOrDefault(e => e.Id.Value == id)?.Properties.FirstOrDefault(p => p.Number == number) is { } property)
                return property.ClrName;
        return null;
    }

    private void CheckEntity(EntityId entity)
    {
        if (!model.Knows(entity.Value))
            throw SpoSecurityException.InvalidRoleDefinition(entity.Value.ToString("D"));
    }

    private int FieldNumber(EntityId entity, string name)
    {
        CheckEntity(entity);
        return model.FindField(entity.Value, name)?.Number ?? throw SpoSecurityException.InvalidRoleDefinition(name);
    }

    private async Task<Guid> SaveAsync(ISpoObjectSpace space, SpoRoleData data, bool removeProblems, bool async, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(data);
        await RequireAsync(space, async, token).ConfigureAwait(false);
        SpoRole? role;
        List<SpoRole> roles;
        Rows rows;
        using (PackageReads.Elevate(space))
        {
            roles = await RolesAsync(space, async, token).ConfigureAwait(false);
            role = data.Id is { } id ? roles.Find(r => r.Id == id) : null;
            if (data.Id is { } key)
            {
                var versions = await RuleData.ListAsync(space.Query<SpoRole>().Where(r => r.Id == key).Select(r => r.Version), async, token).ConfigureAwait(false);
                if (role is null || role.Version != data.Version || (!space.IsNewObject(role) && (versions.Count != 1 || versions[0] != data.Version)))
                    throw new SpoConcurrencyException(SpoRole.SpoMetadata.ClrName, SpoKeyValue.FromGuid(key), role);
            }
            if (data.IsCodeDefined || role is { IsCodeDefined: true })
                throw SpoSecurityException.CodeRoleDenied();
            rows = role is null ? new([], [], [], []) : await ReadRowsAsync(space, role.Id, async, token).ConfigureAwait(false);
        }

        var rules = data.Rules.Select(r =>
        {
            CheckEntity(r.Entity);
            return (r.Entity.Value, (int)r.Operations, r.Criteria?.ToJson());
        }).ToHashSet();
        var fields = new Dictionary<(Guid, int), int>();
        foreach (var field in data.Fields)
        {
            var key = (field.Entity.Value, FieldNumber(field.Entity, field.Field));
            fields[key] = fields.GetValueOrDefault(key) | (int)field.Operations;
        }
        var operations = data.Operations.ToHashSet(StringComparer.Ordinal);
        var implied = new HashSet<SpoRole>();
        var impliesSelf = false;
        foreach (var name in data.Implies)
            if (string.Equals(data.Name, name, StringComparison.Ordinal))
                impliesSelf = true; // Let the edge hook report the cycle.
            else
                implied.Add(roles.Find(r => string.Equals(r.Name, name, StringComparison.Ordinal))
                    ?? throw SpoSecurityException.InvalidRoleDefinition(nameof(data.Implies)));
        token.ThrowIfCancellationRequested();
        role ??= space.CreateObject<SpoRole>();
        var oldName = role.Name;
        role.Name = data.Name;
        role.IsAdministrative = data.IsAdministrative;
        if (impliesSelf)
            implied.Add(role);

        bool changed = false;
        foreach (var row in rows.Rules)
        {
            if (Problem(row, oldName, out var parsed) is not null)
            {
                if (!removeProblems)
                    continue;
            }
            else if (rules.Remove((row.EntityId, row.Operations, parsed?.ToJson())))
                continue;
            space.Delete(row);
            changed = true;
        }
        foreach (var (entity, access, criteria) in rules)
        {
            var row = space.CreateObject<SpoAccessRule>();
            row.Role = role;
            row.EntityId = entity;
            row.Operations = access;
            row.Criteria = criteria;
            changed = true;
        }
        foreach (var row in rows.Fields)
        {
            if (Problem(row) is not null)
            {
                if (!removeProblems)
                    continue;
            }
            else if (fields.Remove((row.EntityId, row.FieldNumber), out var access))
            {
                changed |= row.Operations != access;
                row.Operations = access;
                continue;
            }
            space.Delete(row);
            changed = true;
        }
        foreach (var ((entity, field), access) in fields)
        {
            var row = space.CreateObject<SpoMemberGrant>();
            row.Role = role;
            row.EntityId = entity;
            row.FieldNumber = field;
            row.Operations = access;
            changed = true;
        }
        foreach (var row in rows.Operations)
        {
            if (Problem(row) is not null ? !removeProblems : operations.Remove(row.Operation))
                continue;
            space.Delete(row);
            changed = true;
        }
        foreach (var operation in operations)
        {
            var row = space.CreateObject<SpoOperationGrant>();
            row.Role = role;
            row.Operation = operation;
            changed = true;
        }
        var remaining = implied.ToDictionary(r => r.Id);
        foreach (var edge in rows.Edges)
            if (!remaining.Remove(edge.ImpliedRoleId))
            {
                space.Delete(edge);
                changed = true;
            }
        foreach (var target in remaining.Values)
        {
            var edge = space.CreateObject<SpoRoleImplies>();
            edge.Role = role;
            edge.ImpliedRole = target;
            changed = true;
        }
        if (changed && !space.IsNewObject(role))
            role.CodeHash = SpoGuid.NewVersion7().ToString("N"); // Changes the role row and with it its version.
        return role.Id;
    }

    private async Task DeleteAsync(ISpoObjectSpace space, string name, bool async, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(name);
        await RequireAsync(space, async, token).ConfigureAwait(false);
        SpoRole? role;
        Rows rows;
        List<SpoUserRole> assignments;
        List<SpoRoleImplies> incoming;
        using (PackageReads.Elevate(space))
        {
            role = (await RolesAsync(space, async, token).ConfigureAwait(false)).Find(r => string.Equals(r.Name, name, StringComparison.Ordinal));
            if (role is null)
                return;
            var id = role.Id;
            rows = await ReadRowsAsync(space, id, async, token).ConfigureAwait(false);
            incoming = await CurrentAsync(space, space.Query<SpoRoleImplies>().Where(e => e.ImpliedRoleId == id && e.RoleId != id),
                e => e.ImpliedRoleId == id && e.RoleId != id, async, token).ConfigureAwait(false);
            assignments = realm.IsExternal ? [] : await CurrentAsync(space,
                space.Query<SpoUserRole>().Where(r => r.RoleId == id), r => r.RoleId == id, async, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        foreach (var row in rows.Rules.Cast<SPOLiteObject>().Concat(rows.Fields).Concat(rows.Operations).Concat(rows.Edges).Concat(incoming).Concat(assignments))
            space.Delete(row);
        space.Delete(role);
    }

    private async Task<IReadOnlyList<SpoProtectedFieldInfo>> ReadProtectionsAsync(ISpoObjectSpace space, bool async, CancellationToken token)
    {
        await RequireAsync(space, async, token).ConfigureAwait(false);
        using var elevated = PackageReads.Elevate(space);
        var rows = await CurrentAsync(space, space.Query<SpoProtectedField>(), static _ => true, async, token).ConfigureAwait(false);
        return Array.AsReadOnly(rows.Select(r => new SpoProtectedFieldInfo(new(r.EntityId), r.FieldNumber, FieldName(r.EntityId, r.FieldNumber))).ToArray());
    }

    private async Task ProtectAsync(ISpoObjectSpace space, EntityId entity, string name, bool protect, bool async, CancellationToken token)
    {
        await RequireAsync(space, async, token).ConfigureAwait(false);
        var number = FieldNumber(entity, name);
        var id = entity.Value;
        List<SpoProtectedField> rows;
        using (PackageReads.Elevate(space))
            rows = await CurrentAsync(space, space.Query<SpoProtectedField>().Where(r => r.EntityId == id && r.FieldNumber == number),
                r => r.EntityId == id && r.FieldNumber == number, async, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!protect)
            foreach (var row in rows)
                space.Delete(row);
        else if (rows.Count == 0)
        {
            var row = space.CreateObject<SpoProtectedField>();
            row.EntityId = id;
            row.FieldNumber = number;
        }
    }
}
