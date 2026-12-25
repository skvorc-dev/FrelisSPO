using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>What the rows of the rule tables that belong to a role have in common (card P1.F14.4): the rows of a role defined in code belong to the code.</summary>
internal static class RuleRows
{
    internal static void CheckOwner(SpoSavingContext save, SpoRole? role)
    {
        // The seeder is the only writer of what a code-defined role grants (D-89: code wins).
        if (role is { IsCodeDefined: true } && !SeedMarker.IsSeeding(save.Space))
            save.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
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

    internal static void CheckOwnerDelete(SpoDeletingContext delete, SpoRole? role)
    {
        if (role is { IsCodeDefined: true } && !SeedMarker.IsSeeding(delete.Space))
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }
}
