using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The rules of the role tables that do not depend on what a role grants (card P1.F14.3): code wins over data, names are not blank, no cycles.</summary>
internal static class RoleRules
{
    internal static void CheckRole(SpoSavingContext save, SpoRole role)
    {
        if (string.IsNullOrWhiteSpace(role.Name))
            save.Reject(SpoSecurityException.NameBlank, SecurityMessages.NameBlank, nameof(SpoRole.Name));
        // The seeder is the only writer of a code-defined role (D-89: code wins).
        if (SeedMarker.IsSeeding(save.Space))
            return;
        if (save.IsNew)
        {
            if (role.IsCodeDefined || role.CodeHash is not null)
                save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked, nameof(SpoRole.IsCodeDefined));
        }
        else if ((role.IsCodeDefined || save.Original<bool>(nameof(SpoRole.IsCodeDefined))) && save.HasChanges)
            save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked, nameof(SpoRole.IsCodeDefined));
    }

    internal static void CheckRoleDelete(SpoDeletingContext delete, SpoRole role)
    {
        var stored = !delete.Space.IsNewObject(role) && delete.Space.GetOriginalValue(role, nameof(SpoRole.IsCodeDefined)) is true;
        if ((role.IsCodeDefined || stored) && !SeedMarker.IsSeeding(delete.Space))
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }

    // The edges of a code-defined role belong to the code as well.
    internal static void CheckEdge(SpoSavingContext save, SpoRoleImplies edge)
    {
        if (edge.Role is not { } from || edge.ImpliedRole is not { } to)
            return;
        if (ReferenceEquals(from, to))
            save.Reject(SpoSecurityException.RoleCycle, SecurityMessages.RoleCycle, nameof(SpoRoleImplies.ImpliedRole));
        if (!SeedMarker.IsSeeding(save.Space) && from.IsCodeDefined)
            save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked, nameof(SpoRoleImplies.Role));
    }

    // Card P1.F14.18: a saved implied-role edge cannot be repointed to another role or implied role (delete and add a new edge instead).
    internal static void CheckEdgeRepoint(SpoSavingContext save, SpoRoleImplies edge)
    {
        if (save.IsNew)
            return;
        var curRole = edge.Role?.Id ?? edge.RoleId;
        var origRole = save.Space.GetOriginalValue(edge, nameof(SpoRoleImplies.RoleId)) is Guid r ? r : Guid.Empty;
        if (origRole != Guid.Empty && origRole != curRole)
            save.Reject(SpoSecurityException.RoleDefinitionInvalid, SecurityMessages.RoleEdgeImmutable, nameof(SpoRoleImplies.Role));
        var curImplied = edge.ImpliedRole?.Id ?? edge.ImpliedRoleId;
        var origImplied = save.Space.GetOriginalValue(edge, nameof(SpoRoleImplies.ImpliedRoleId)) is Guid i ? i : Guid.Empty;
        if (origImplied != Guid.Empty && origImplied != curImplied)
            save.Reject(SpoSecurityException.RoleDefinitionInvalid, SecurityMessages.RoleEdgeImmutable, nameof(SpoRoleImplies.ImpliedRole));
    }

    internal static void CheckEdgeDelete(SpoDeletingContext delete, SpoRoleImplies edge)
    {
        if (SeedMarker.IsSeeding(delete.Space))
            return;
        if (edge.Role is { IsCodeDefined: true })
        {
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
            return;
        }
        if (delete.Space.GetOriginalValue(edge, nameof(SpoRoleImplies.RoleId)) is Guid origId && origId != Guid.Empty && origId != edge.Role?.Id)
        {
            using var elevated = PackageReads.Elevate(delete.Space);
            if (delete.Space.Query<SpoRole>().Any(r => r.Id == origId && r.IsCodeDefined))
                delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
        }
    }

    internal static async ValueTask CheckEdgeDeleteAsync(SpoDeletingContext delete, SpoRoleImplies edge)
    {
        if (SeedMarker.IsSeeding(delete.Space))
            return;
        if (edge.Role is { IsCodeDefined: true })
        {
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
            return;
        }
        if (delete.Space.GetOriginalValue(edge, nameof(SpoRoleImplies.RoleId)) is Guid origId && origId != Guid.Empty && origId != edge.Role?.Id)
        {
            using var elevated = PackageReads.Elevate(delete.Space);
            if (await delete.Space.Query<SpoRole>().AnyAsync(r => r.Id == origId && r.IsCodeDefined, delete.CancellationToken).ConfigureAwait(false))
                delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
        }
    }

    // The settings and version row of a tenant carry that tenant's key (empty without tenant mode) and keep it.
    internal static void CheckTenantRow(SpoSavingContext save, Guid tenant, string propertyName)
    {
        if (tenant != SecurityVersions.TenantKey(save.ExecutionContext) || (!save.IsNew && save.Original<Guid>(propertyName) != tenant))
            save.Reject(SpoSecurityException.TenantMismatch, SecurityMessages.TenantMismatch, propertyName);
    }

    // The comparison form of a role name for this rule only: Unicode form C, then upper case with the invariant rules (as for user names). Matching stays ordinal.
    internal static string CaseForm(string name) => name.Normalize(System.Text.NormalizationForm.FormC).ToUpperInvariant();

    // A role name that differs from another of the tenant only by case is refused on every provider (card P1.F14.4): the unique index follows the column's
    // collation, so SQL Server's default would collide where SQLite and PostgreSQL keep both. The check runs on the server, after the version row is locked.
    // Card P1.F14.6: every role of the tenant counts, whatever the committing context may read.
    internal static void CheckNameCase(SpoSavingContext save, SpoRole role)
    {
        List<RoleRow> stored;
        using (PackageReads.Elevate(save.Space))
            stored = save.Space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToList();
        RejectCaseConflict(save, role, stored);
    }

    internal static async ValueTask CheckNameCaseAsync(SpoSavingContext save, SpoRole role)
    {
        List<RoleRow> stored;
        using (PackageReads.Elevate(save.Space))
            stored = await save.Space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToListAsync(save.CancellationToken).ConfigureAwait(false);
        RejectCaseConflict(save, role, stored);
    }

    private static void RejectCaseConflict(SpoSavingContext save, SpoRole role, List<RoleRow> stored)
    {
        if (string.IsNullOrWhiteSpace(role.Name))
            return;
        // The names as the commit leaves them: stored rows, overridden by the roles this commit makes or changes, minus those it deletes.
        var names = stored.ToDictionary(r => r.Id, r => r.Name);
        foreach (var tracked in save.Space.ModifiedObjects.OfType<SpoRole>())
            if (save.Space.IsObjectToDelete(tracked))
                names.Remove(tracked.Id);
            else
                names[tracked.Id] = tracked.Name;
        var form = CaseForm(role.Name);
        foreach (var (id, name) in names)
            if (id != role.Id && !string.IsNullOrWhiteSpace(name) && !string.Equals(name, role.Name, StringComparison.Ordinal)
                && string.Equals(CaseForm(name), form, StringComparison.Ordinal))
            {
                save.Reject(SpoSecurityException.RoleNameCaseConflict, SecurityMessages.RoleNameCaseConflict, nameof(SpoRole.Name));
                return;
            }
    }
}
