using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

/// <summary>
/// Seeds the roles the application defined in code into one tenant (card P1.F14.3, D-89): code wins. A role that is missing is made, one whose
/// hash differs is replaced, a role of the tenant's data that carries the name of a code role becomes that code role, and a code-defined role that
/// the code no longer defines turns into an ordinary data role (nothing the tenant assigned is lost).
/// </summary>
/// <remarks>
/// <para>The work runs in a system ObjectSpace with the reason "security seed", in one transaction, behind an exclusive lock of the tenant's
/// security version row: two instances that seed together take turns, and the second finds the first one's work when it reads again after the lock
/// (insert-or-ignore, then re-read). The same row lock serializes the edits of the role graph (<see cref="SpoRoleImplies"/>), so one lock helper serves
/// every provider: the row lock of the data layer, which PostgreSQL and SQL Server take as a row lock and SQLite as its database write lock.</para>
/// <para>An up-to-date tenant costs two reads and no lock.</para>
/// </remarks>
internal sealed class RoleSeeder(SecurityRealm realm, ISpoObjectSpaceFactory factory, RuleModel model)
{
    private const string Reason = "security seed";

    internal async Task SeedAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        var scope = tenantId is { } tenant ? SpoTenantScope.ForTenant(tenant) : default;
        var key = tenantId ?? Guid.Empty;
        if (await IsCurrentAsync(scope, key, cancellationToken).ConfigureAwait(false))
            return;
        await EnsureVersionRowAsync(scope, key, cancellationToken).ConfigureAwait(false);
        await using var space = Open(scope);
        await space.ExecuteInTransactionAsync(async _ =>
        {
            var version = await space.Query<SpoSecurityVersion>().FirstAsync(v => v.Tenant == key, cancellationToken).ConfigureAwait(false);
            // The lock first, the read second: what the other instance wrote is visible from here on.
            await space.GetForUpdateAsync<SpoSecurityVersion>(version.Id, SpoLockMode.Exclusive, null, cancellationToken).ConfigureAwait(false);
            await ApplyAsync(space, cancellationToken).ConfigureAwait(false);
            var modified = space.IsModified;
            await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
            // A host Committing handler may have kept rows back: seeding half the roles must not stand.
            if (modified)
                await RequireRolesAsync(space, cancellationToken).ConfigureAwait(false);
            // In the seed's own transaction: a failed event write undoes the roles, so a later seed finds them missing and writes both again.
            if (modified)
                await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SecuritySeed, cancellationToken: cancellationToken).ConfigureAwait(false);
            return modified;
        }, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task RequireRolesAsync(ISpoObjectSpace space, CancellationToken cancellationToken)
    {
        var stored = await space.Query<SpoRole>().Where(role => role.IsCodeDefined).Select(role => new StoredRoleHash(role.Name, role.CodeHash)).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var code in realm.CodeRoles)
            if (!stored.Any(role => string.Equals(role.Name, code.Name, StringComparison.Ordinal) && string.Equals(role.CodeHash, code.Hash, StringComparison.Ordinal)))
                throw SpoSecurityException.RowsExcluded();
    }

    private ISpoObjectSpace Open(SpoTenantScope scope)
    {
        var space = factory.CreateSystemObjectSpace(Reason, scope);
        SeedMarker.Mark(space);
        return space;
    }

    // Everything is in step when the version row exists, every stored code-defined role matches its hash, its implied edges match the code, and every code protection is present.
    private async Task<bool> IsCurrentAsync(SpoTenantScope scope, Guid key, CancellationToken cancellationToken)
    {
        await using var space = Open(scope);
        if (await space.Query<SpoSecurityVersion>().FirstOrDefaultAsync(v => v.Tenant == key, cancellationToken).ConfigureAwait(false) is null)
            return false;
        var stored = await space.Query<SpoRole>().Where(r => r.IsCodeDefined).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (stored.Count != realm.CodeRoles.Count)
            return false;
        var byName = stored.ToDictionary(r => r.Name, StringComparer.Ordinal);
        if (!realm.CodeRoles.All(c => byName.TryGetValue(c.Name, out var role) && role.IsAdministrative == c.IsAdministrative
            && string.Equals(role.CodeHash, c.Hash, StringComparison.Ordinal)))
            return false;
        // Card P1.F14.18: compare the stored implied-role edges of code roles against the code's Implies so tampered or missing edges are repaired.
        var wantedEdges = new HashSet<(Guid Role, Guid Implied)>();
        foreach (var role in realm.CodeRoles)
            foreach (var implied in role.Implied)
                wantedEdges.Add((byName[role.Name].Id, byName[implied].Id));
        var codeIds = byName.Values.Select(r => r.Id).ToHashSet();
        var storedEdges = (await RoleGraph.LoadAsync(space, cancellationToken).ConfigureAwait(false))
            .Where(e => codeIds.Contains(e.Role))
            .Select(e => (e.Role, e.Implied))
            .ToHashSet();
        if (!storedEdges.SetEquals(wantedEdges))
            return false;
        // The rules of a role are in its hash; the protections the code adds belong to no role, so they are looked for as rows.
        var present = (await space.Query<SpoProtectedField>().Select(f => new ProtectedFieldRow(f.Id, f.EntityId, f.FieldNumber)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(f => (f.EntityId, f.FieldNumber)).ToHashSet();
        return WantedProtections().All(present.Contains);
    }

    private IEnumerable<(Guid EntityId, int FieldNumber)> WantedProtections() =>
        realm.CodeProtectedFields.Select(f => CodeRules.FieldOf(model, f.EntityType, f.FieldName, null)).Select(f => (f.EntityId, f.Number));

    // Insert, and ignore losing the race for the one row per tenant: whoever lost reads the winner's row afterwards.
    private async Task EnsureVersionRowAsync(SpoTenantScope scope, Guid key, CancellationToken cancellationToken)
    {
        await using var space = Open(scope);
        if (await space.Query<SpoSecurityVersion>().FirstOrDefaultAsync(v => v.Tenant == key, cancellationToken).ConfigureAwait(false) is not null)
            return;
        var created = space.CreateObject<SpoSecurityVersion>();
        created.Tenant = key;
        created.Counter = 1;
        try
        {
            await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SpoUniqueViolationException)
        {
            // Another instance made the row first.
        }
    }

    private async Task ApplyAsync(ISpoObjectSpace space, CancellationToken cancellationToken)
    {
        var code = realm.CodeRoles;
        var allStored = await space.Query<SpoRole>().ToListAsync(cancellationToken).ConfigureAwait(false);
        var stored = allStored.ToDictionary(r => r.Name, StringComparer.Ordinal);
        // Card P1.F14.18: take over a data role whose name differs only by case instead of colliding with CheckNameCase (SPO1310).
        var byCase = new Dictionary<string, SpoRole>(StringComparer.Ordinal);
        foreach (var existing in allStored)
            byCase.TryAdd(RoleRules.CaseForm(existing.Name), existing);
        var roles = new Dictionary<string, SpoRole>(StringComparer.Ordinal);
        var takenIds = new HashSet<Guid>();
        foreach (var role in code)
        {
            if (!stored.TryGetValue(role.Name, out var row) && !byCase.TryGetValue(RoleRules.CaseForm(role.Name), out row))
                row = space.CreateObject<SpoRole>();
            row.Name = role.Name;
            row.IsAdministrative = role.IsAdministrative;
            row.IsCodeDefined = true;
            row.CodeHash = role.Hash;
            roles[role.Name] = row;
            takenIds.Add(row.Id);
        }
        // A role the code no longer defines stays, as data: assignments to it keep working and an administrator may delete it.
        foreach (var row in allStored)
            if (row.IsCodeDefined && !takenIds.Contains(row.Id))
            {
                row.IsCodeDefined = false;
                row.CodeHash = null;
            }
        await SeedEdgesAsync(space, code, roles, cancellationToken).ConfigureAwait(false);
        foreach (var role in code)
            await SeedGrantsAsync(space, role, roles[role.Name], cancellationToken).ConfigureAwait(false);
        await SeedProtectionsAsync(space, cancellationToken).ConfigureAwait(false);
    }

    // What a code role grants belongs to the code (card P1.F14.4): the rows are made, changed or removed until they are those of the definition.
    private async Task SeedGrantsAsync(ISpoObjectSpace space, CodeRole code, SpoRole role, CancellationToken cancellationToken)
    {
        var roleId = role.Id;
        var wantedRules = code.Rules.Select(r => (EntityId: model.IdOf(r.EntityType)!.Value, Operations: (int)r.Operations, r.Criteria)).Distinct().ToList();
        var rules = await space.Query<SpoAccessRule>().Where(r => r.Role.Id == roleId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rules)
            if (!wantedRules.Remove((row.EntityId, row.Operations, row.Criteria)))
                space.Delete(row);
        foreach (var (entityId, operations, criteria) in wantedRules)
        {
            var row = space.CreateObject<SpoAccessRule>();
            row.Role = role;
            row.EntityId = entityId;
            row.Operations = operations;
            row.Criteria = criteria;
        }

        var wantedFields = new Dictionary<(Guid EntityId, int Number), int>();
        foreach (var field in code.Fields)
        {
            var key = CodeRules.FieldOf(model, field.EntityType, field.FieldName, code.Name);
            wantedFields[key] = wantedFields.GetValueOrDefault(key) | (int)field.Access;
        }
        var fields = await space.Query<SpoMemberGrant>().Where(g => g.Role.Id == roleId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in fields)
            if (wantedFields.Remove((row.EntityId, row.FieldNumber), out var access))
                row.Operations = access;
            else
                space.Delete(row);
        foreach (var ((entityId, number), access) in wantedFields)
        {
            var row = space.CreateObject<SpoMemberGrant>();
            row.Role = role;
            row.EntityId = entityId;
            row.FieldNumber = number;
            row.Operations = access;
        }

        var wantedOperations = code.Operations.ToHashSet(StringComparer.Ordinal);
        var operations2 = await space.Query<SpoOperationGrant>().Where(o => o.Role.Id == roleId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in operations2)
            if (!wantedOperations.Remove(row.Operation))
                space.Delete(row);
        foreach (var name in wantedOperations)
        {
            var row = space.CreateObject<SpoOperationGrant>();
            row.Role = role;
            row.Operation = name;
        }
    }

    // The code only adds protections: a field is never unprotected by a missing line of code (fail closed); an administrator deletes the row.
    private async Task SeedProtectionsAsync(ISpoObjectSpace space, CancellationToken cancellationToken)
    {
        var present = (await space.Query<SpoProtectedField>().ToListAsync(cancellationToken).ConfigureAwait(false)).Select(f => (f.EntityId, f.FieldNumber)).ToHashSet();
        foreach (var (entityId, number) in WantedProtections())
            if (present.Add((entityId, number)))
            {
                var row = space.CreateObject<SpoProtectedField>();
                row.EntityId = entityId;
                row.FieldNumber = number;
            }
    }

    // The edges that start at a code role belong to the code: missing ones are made, others removed.
    private static async Task SeedEdgesAsync(ISpoObjectSpace space, IReadOnlyList<CodeRole> code, Dictionary<string, SpoRole> roles,
        CancellationToken cancellationToken)
    {
        var wanted = new HashSet<(Guid Role, Guid Implied)>();
        foreach (var role in code)
            foreach (var implied in role.Implied)
                wanted.Add((roles[role.Name].Id, roles[implied].Id));
        var codeIds = roles.Values.Select(r => r.Id).ToHashSet();
        var rows = await RoleGraph.LoadAsync(space, cancellationToken).ConfigureAwait(false);
        var edges = (await space.Query<SpoRoleImplies>().ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);
        foreach (var row in rows.Where(r => codeIds.Contains(r.Role)))
            if (!wanted.Remove((row.Role, row.Implied)))
                space.Delete(edges[row.Id]);
        foreach (var (from, to) in wanted)
        {
            var edge = space.CreateObject<SpoRoleImplies>();
            edge.Role = roles.Values.First(r => r.Id == from);
            edge.ImpliedRole = roles.Values.First(r => r.Id == to);
        }
    }
}
