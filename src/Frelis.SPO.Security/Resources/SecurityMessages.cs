using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Security.Resources;

/// <summary>Reads the security package's user-visible messages from the embedded <c>SecurityMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages name an option or a class, never a value. An unsupported culture falls back to English.</remarks>
internal static class SecurityMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Security.Resources.SecurityMessages", typeof(SecurityMessages).Assembly);

    internal static string ExternalIdentityWithBuiltInOption(string option) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ExternalIdentityWithBuiltInOption)), option);

    internal static string ContextItemInvalid => Get(nameof(ContextItemInvalid));

    internal static string ContextItemLimit => Get(nameof(ContextItemLimit));

    internal static string AlreadyConfigured => Get(nameof(AlreadyConfigured));

    internal static string UserTypeConflict(string first, string second) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UserTypeConflict)), first, second);

    internal static string CompanyWithoutCompanyMode => Get(nameof(CompanyWithoutCompanyMode));

    internal static string IdentityInvalid(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(IdentityInvalid)), member);

    internal static string CompanyNotAllowed => Get(nameof(CompanyNotAllowed));

    internal static string ContextRefused => Get(nameof(ContextRefused));

    internal static string NoSecurity => Get(nameof(NoSecurity));

    internal static string FactoryRequired => Get(nameof(FactoryRequired));

    internal static string WrongModeExternal => Get(nameof(WrongModeExternal));

    internal static string WrongModeBuiltIn => Get(nameof(WrongModeBuiltIn));

    internal static string PasswordConfigurationInvalid => Get(nameof(PasswordConfigurationInvalid));

    internal static string PasswordPolicyBelowFloor => Get(nameof(PasswordPolicyBelowFloor));

    internal static string PasswordHashInvalid => Get(nameof(PasswordHashInvalid));

    internal static string NameBlank => Get(nameof(NameBlank));

    internal static string ContextExpired => Get(nameof(ContextExpired));

    internal static string CodeRoleLocked => Get(nameof(CodeRoleLocked));

    internal static string RoleCycle => Get(nameof(RoleCycle));

    internal static string TenantMismatch => Get(nameof(TenantMismatch));

    internal static string RoleDefinitionInvalid(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RoleDefinitionInvalid)), detail);

    internal static string RoleNameInvalid => Get(nameof(RoleNameInvalid));

    internal static string RoleNameRepeated(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RoleNameRepeated)), name);

    internal static string RoleImpliesUnknown(string role, string other) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RoleImpliesUnknown)), role, other);

    internal static string RoleImpliesCycle(string role) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RoleImpliesCycle)), role);

    internal static string SeedNeedsFactory => Get(nameof(SeedNeedsFactory));

    internal static string RowsExcluded => Get(nameof(RowsExcluded));

    internal static string TraceRoleUnknown(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceRoleUnknown)), name);

    internal static string SecurityDataDenied => Get(nameof(SecurityDataDenied));

    internal static string AdministratorRequired => Get(nameof(AdministratorRequired));

    internal static string OperationGrantNameInvalid => Get(nameof(OperationGrantNameInvalid));

    internal static string RuleOperationsRejected => Get(nameof(RuleOperationsRejected));

    internal static string RoleNameCaseConflict => Get(nameof(RoleNameCaseConflict));

    internal static string FieldSelectorInvalid => Get(nameof(FieldSelectorInvalid));

    internal static string RuleOperationsInvalid(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleOperationsInvalid)), role, type);

    internal static string FieldAccessInvalid(string role, string type, string field) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FieldAccessInvalid)), role, type, field);

    internal static string OperationNameInvalid(string role) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(OperationNameInvalid)), role);

    internal static string RuleCriteriaNotStorable(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleCriteriaNotStorable)), role, type);

    internal static string RuleCriteriaPath(string role, string type, string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleCriteriaPath)), role, type, path);

    internal static string RuleCriteriaPathRejected(string type, string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleCriteriaPathRejected)), type, path);

    internal static string RuleViewRejected => Get(nameof(RuleViewRejected));

    internal static string RuleViewUnknown(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleViewUnknown)), role, type);

    internal static string RuleViewUndeclared(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleViewUndeclared)), role, type);

    internal static string RuleViewCriteriaUnused(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleViewCriteriaUnused)), role, type);

    internal static string RuleClassUnknown(string role, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleClassUnknown)), role, type);

    internal static string RuleFieldUnknown(string type, string field) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RuleFieldUnknown)), type, field);

    internal static string TraceRuleBroken(string kind, string table, string role) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceRuleBroken)), kind, table, role);

    internal static string TraceChangeSinkFailed(int count, string types) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceChangeSinkFailed)), count, types);

    internal static string RulesNeedFactory => Get(nameof(RulesNeedFactory));

    internal static string RoleEdgeImmutable => Get(nameof(RoleEdgeImmutable));

    internal static string AssignmentUserImmutable => Get(nameof(AssignmentUserImmutable));

    internal static string SecurityVersionInvalid => Get(nameof(SecurityVersionInvalid));

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(SecurityMessages), name)
        ?? throw new InvalidOperationException($"Missing Security resource '{name}'.");

    internal static string UserServiceSpaceRequired => Get(nameof(UserServiceSpaceRequired));

    internal static string PrimaryFactorRequired => Get(nameof(PrimaryFactorRequired));

    internal static string ExternalLoginInvalid => Get(nameof(ExternalLoginInvalid));

    internal static string PasswordLoginUnavailable => Get(nameof(PasswordLoginUnavailable));

    internal static string PasswordChangeRefused => Get(nameof(PasswordChangeRefused));

    internal static string PasswordRequirementsNotMet => Get(nameof(PasswordRequirementsNotMet));

    internal static string PasswordServiceBusy => Get(nameof(PasswordServiceBusy));

    internal static string MfaConfigurationInvalid => Get(nameof(MfaConfigurationInvalid));

    internal static string PasskeyConfigurationInvalid => Get(nameof(PasskeyConfigurationInvalid));

    internal static string PasskeySourceKeyTooLong => Get(nameof(PasskeySourceKeyTooLong));

    internal static string PasskeyChallengesFull => Get(nameof(PasskeyChallengesFull));

    internal static string MfaKeysRequired => Get(nameof(MfaKeysRequired));
}
