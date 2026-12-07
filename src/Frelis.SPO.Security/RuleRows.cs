using Frelis.SPO.Abstractions.Entities;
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

    internal static void CheckOwnerDelete(SpoDeletingContext delete, SpoRole? role)
    {
        if (role is { IsCodeDefined: true } && !SeedMarker.IsSeeding(delete.Space))
            delete.Reject(SpoSecurityException.CodeRoleLocked, SecurityMessages.CodeRoleLocked);
    }
}
