using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>What the rows of the rule tables that belong to a role have in common (card P1.F14.4): the rows of a role defined in code belong to the code.</summary>
internal static class RuleRows
{
    // The seeder is the only writer of what a code-defined role grants (D-89: code wins). The role the stored row belongs to counts as well:
    // a row may not be moved from a code-defined role to another one.
    internal static void CheckOwner(SpoSavingContext save, SPOLiteObject row, SpoRole? role, string roleKeyName)
    {
        if (OfCodeRoleAsync(save.Space, row, role, roleKeyName, async: false, save.CancellationToken).GetAwaiter().GetResult()) // Safe: completes synchronously with async: false
            save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }

    internal static async ValueTask CheckOwnerAsync(SpoSavingContext save, SPOLiteObject row, SpoRole? role, string roleKeyName)
    {
        if (await OfCodeRoleAsync(save.Space, row, role, roleKeyName, async: true, save.CancellationToken).ConfigureAwait(false))
            save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }

    internal static async ValueTask<bool> OfCodeRoleAsync(ISpoObjectSpace space, SPOLiteObject row, SpoRole? role, string roleKeyName, bool async,
        CancellationToken cancellationToken)
    {
        if (SeedMarker.IsSeeding(space))
            return false;
        if (role is { IsCodeDefined: true })
            return true;
        if (space.IsNewObject(row) || space.GetOriginalValue(row, roleKeyName) is not Guid stored || stored == Guid.Empty)
            return false;
        // Asked even when the row was not moved: the flag of the role in memory can be changed.
        using var elevated = PackageReads.Elevate(space);
        var codeDefined = space.Query<SpoRole>().Where(r => r.Id == stored && r.IsCodeDefined);
        return async ? await codeDefined.AnyAsync(cancellationToken).ConfigureAwait(false) : codeDefined.Any();
    }

    // A view can be granted for reading only, and a stored rule may not name one that only the code may grant (SPO1650). The seeder writes what
    // the code grants, which SpoSecurity.Create has checked. A remote client's model has no views: its server runs the hook again.
    internal static void CheckView(SpoSavingContext save, Guid entityId, int? operations)
    {
        if (SeedMarker.IsSeeding(save.Space) || save.Space is not SpoObjectSpace space || space.Model.FindEntity(entityId) is not { IsView: true } view)
            return;
        var declared = view.ViewUnrestrictedReason is not null || view.Metadata.GlobalFilters.Count > 0;
        if (operations != (int)SpoOperations.Read || view.ViewUnrestrictedReason is not null || (view.ViewSourceEntities is not { Count: > 0 } && !declared))
            save.Reject(SpoSecurityException.RuleViewNotAllowed, SecurityMessages.RuleViewRejected, nameof(SpoAccessRule.EntityId));
    }

    // A rule that reads through a reference would make its class unreadable for the role's users, so it is not stored (SPO1649).
    internal static void CheckCriteria(SpoSavingContext save, Guid entityId, string? criteria)
    {
        if (criteria is null || save.Space is not SpoObjectSpace space)
            return;
        var model = new RuleModel(space.Model.Entities);
        if (model.ReferencePathIn(entityId, criteria) is { } path)
            save.Reject(SpoSecurityException.RuleReferencePath, SecurityMessages.RuleCriteriaPathRejected(model.ClrTypeOf(entityId)!.Name, path), nameof(SpoAccessRule.Criteria));
    }

    internal static void CheckOwnerDelete(SpoDeletingContext delete, SPOLiteObject row, SpoRole? role, string roleKeyName)
    {
        if (OfCodeRoleAsync(delete.Space, row, role, roleKeyName, async: false, delete.CancellationToken).GetAwaiter().GetResult()) // Safe: completes synchronously with async: false
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }

    internal static async ValueTask CheckOwnerDeleteAsync(SpoDeletingContext delete, SPOLiteObject row, SpoRole? role, string roleKeyName)
    {
        if (await OfCodeRoleAsync(delete.Space, row, role, roleKeyName, async: true, delete.CancellationToken).ConfigureAwait(false))
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }
}
