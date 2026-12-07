using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>The migration stream and the entity lists of the security package.</summary>
internal static class SecurityStreams
{
    /// <summary>The ID of the migration stream of the security tables (D-68); set once and never changed, it is stored in the migration history.</summary>
    internal const string Security = "spo.security";

    /// <summary>The rule tables that both modes have: roles, implied roles, rules, protected fields, member grants, operation grants, settings and version.</summary>
    internal static IEnumerable<EntityMetadata> RuleEntities() =>
    [
        SpoRole.SpoMetadata, SpoRoleImplies.SpoMetadata, SpoAccessRule.SpoMetadata, SpoProtectedField.SpoMetadata, SpoMemberGrant.SpoMetadata,
        SpoOperationGrant.SpoMetadata, SpoSecuritySettings.SpoMetadata, SpoSecurityVersion.SpoMetadata,
    ];

    /// <summary>The user tables of built-in mode before the sign-in cards: users, their companies and their role assignments.</summary>
    internal static IEnumerable<EntityMetadata> UserEntities() =>
        [SpoUser.SpoMetadata, SpoUserCompany.SpoMetadata, SpoUserRole.SpoMetadata];
}
