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
