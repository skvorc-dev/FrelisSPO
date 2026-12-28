using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>Thrown when the security setup of a model is not valid (D-89, D-149, card P1.F14.1).</summary>
/// <remarks>
/// Experimental (D-64). Thrown by <c>UseSecurity</c> while the model is being built, so a model that would be unsafe is never defined: it
/// fails closed. The message names the option, never a value.
/// </remarks>
public sealed class SpoSecurityException : Exception, Frelis.SPO.Core.Model.ISpoWireSecurityFailure
{
    /// <summary><c>ExternalIdentity()</c> together with an option that only built-in users have, such as <c>UserType&lt;T&gt;()</c>.</summary>
    public const string ExternalIdentityWithBuiltInOption = "SPO1291";

    /// <summary><c>UseSecurity</c> was called a second time on the same model builder.</summary>
    public const string AlreadyConfigured = "SPO1292";

    /// <summary>
    /// A company value is given without company mode: every company value is the empty key then. It is the code of the rejection a commit
    /// reports for a security row that carries a company value, and the code of the <see cref="SpoSecurityException"/> a company check
    /// throws when a nonempty company is passed to a model without company mode.
    /// </summary>
    public const string CompanyWithoutCompanyMode = "SPO1293";

    /// <summary><c>UserType&lt;T&gt;()</c> was called twice with different classes: a model has one user class.</summary>
    public const string UserTypeConflict = "SPO1294";

    /// <summary>An external identity or a context request is not valid: a blank or over-long user id, a blank role name, an empty key, a missing tenant in tenant mode, or companies without company mode (card P1.F14.2).</summary>
    public const string IdentityInvalid = "SPO1296";

    /// <summary>A company is not one the user may use, or is the empty key (card P1.F14.2).</summary>
    public const string CompanyNotAllowed = "SPO1297";

    /// <summary>A built-in user cannot be given a context: unknown, inactive, locked by an administrator or a stale security stamp. One code and message for every case (card P1.F14.2).</summary>
    public const string ContextRefused = "SPO1298";

    /// <summary>The security service is used wrongly: a definition without <c>UseSecurity</c>, a built-in model without an ObjectSpace factory, or the call of the other identity mode (card P1.F14.2).</summary>
    public const string ServiceMisuse = "SPO1299";

    /// <summary>A role defined in code is invalid or the roles contradict each other (card P1.F14.3, <c>UseSecurity</c>): thrown while the model is built.</summary>
    public const string RoleDefinitionInvalid = "SPO1303";

    /// <summary>Rejection code (a commit): a code-defined role, or the implied edge of one, was changed or deleted through data, or a data row claims to be code-defined (card P1.F14.3).</summary>
    public const string CodeRoleLocked = "SPO1301";

    /// <summary>Rejection code (a commit): an implied-role edge makes a role imply itself or closes a cycle (card P1.F14.3).</summary>
    public const string RoleCycle = "SPO1302";

    /// <summary>Rejection code (a commit): a settings or version row names a tenant other than the execution context's, or moves to another (card P1.F14.3).</summary>
    public const string TenantMismatch = "SPO1304";

    /// <summary>Rejection code (a commit): a user or role name is blank (card P1.F14.3).</summary>
    public const string NameBlank = "SPO1305";

    /// <summary>Rejection code (a commit): security data was changed without an administrative role or the operation <c>security.manage</c> (card P1.F14.4).</summary>
    public const string SecurityDataDenied = "SPO1306";

    /// <summary>Rejection code (a commit): an administrative role was assigned or implied (also through other roles), a role was made administrative or <c>security.manage</c> was granted, without an administrative role (card P1.F14.4).</summary>
    public const string AdministratorRequired = "SPO1307";

    /// <summary>Rejection code (a commit): the name of a named operation is outside the grammar (card P1.F14.4).</summary>
    public const string OperationNameInvalid = "SPO1308";

    /// <summary>Rejection code (a commit): the operations of an access rule or member grant are none or unknown (card P1.F14.4).</summary>
    public const string RuleOperationsInvalid = "SPO1309";

    /// <summary>Rejection code (a commit): a role name differs from another role of the tenant only by upper and lower case (card P1.F14.4).</summary>
    public const string RoleNameCaseConflict = "SPO1310";

    /// <summary>
    /// A rule's row criteria read a field through a reference (<c>Category.Region</c>): a rule may use only fields of its own class. Thrown for a
    /// rule defined in code at <see cref="SpoSecurity.Create"/> and when a stored rule of that kind would filter rows; saving such a rule is
    /// rejected with this code.
    /// </summary>
    public const string RuleReferencePath = "SPO1649";

    /// <summary>
    /// Rejection code (a commit): an access rule or member grant names a view in a way a view does not allow: anything but reading it, a member
    /// grant, a <c>[SpoViewUnrestricted]</c> view outside a role of the code, or an existing view without a rule of its own.
    /// </summary>
    public const string RuleViewNotAllowed = "SPO1650";

    /// <summary>Rejection code (a commit): the <c>User</c> of a saved <c>SpoUserRole</c> or <c>SpoUserCompany</c> row was changed after insert (card P1.F14.19).</summary>
    public const string AssignmentUserImmutable = "SPO1346";

    /// <summary>Rejection code (a commit): a tenant's <c>SpoSecurityVersion</c> counter was inserted below 1, decreased, or the row was deleted (card P1.F14.19).</summary>
    public const string SecurityVersionInvalid = "SPO1347";

    /// <summary>The model's password policy or Argon2id options cannot be used.</summary>
    public const string PasswordConfigurationInvalid = "SPO1348";

    /// <summary>A tenant's password policy is invalid or weaker than the model's policy.</summary>
    public const string PasswordPolicyBelowFloor = "SPO1349";

    /// <summary>A stored user credential is not valid for the model's configured password hashing.</summary>
    public const string PasswordHashInvalid = "SPO1358";

    internal static SpoSecurityException PasswordConfiguration() =>
        new(PasswordConfigurationInvalid, SecurityMessages.PasswordConfigurationInvalid);

    /// <summary>The user service needs a local, persistent root ObjectSpace of its security model.</summary>
    public const string UserServiceSpaceRequired = "SPO1371";

    /// <summary>The user must keep at least one primary sign-in factor.</summary>
    public const string PrimaryFactorRequired = "SPO1372";

    /// <summary>The external login is invalid or already belongs to another user.</summary>
    public const string ExternalLoginInvalid = "SPO1373";

    /// <summary>Password sign-in is unavailable for this user.</summary>
    public const string PasswordLoginUnavailable = "SPO1374";

    /// <summary>The password change was refused.</summary>
    public const string PasswordChangeRefused = "SPO1375";

    /// <summary>The password does not meet the tenant policy.</summary>
    public const string PasswordRequirementsNotMet = "SPO1376";

    /// <summary>Password processing is busy.</summary>
    public const string PasswordServiceBusy = "SPO1377";

    /// <summary>The tenant authenticator settings are invalid or weaker than the configured floor.</summary>
    public const string MfaConfigurationInvalid = "SPO1378";

    /// <summary>Built-in authenticators require a tenant key provider.</summary>
    public const string MfaKeysRequired = "SPO1379";

    internal static SpoSecurityException MfaConfiguration() => new(MfaConfigurationInvalid, SecurityMessages.MfaConfigurationInvalid);

    /// <summary>Passkeys require a relying party and valid HTTPS origins.</summary>
    public const string PasskeyConfigurationInvalid = "SPO1423";

    /// <summary>The source or the tenant has reached the limit of active discoverable passkey challenges.</summary>
    public const string PasskeyChallengesFull = "SPO1424";

    internal static SpoSecurityException PasskeyConfiguration() =>
        new(PasskeyConfigurationInvalid, SecurityMessages.PasskeyConfigurationInvalid);

    internal static SpoSecurityException PasskeyBusy() =>
        new(PasskeyChallengesFull, SecurityMessages.PasskeyChallengesFull);

    internal static SpoSecurityException MfaKeys() => new(MfaKeysRequired, SecurityMessages.MfaKeysRequired);

    internal static SpoSecurityException UserServiceSpace() => new(UserServiceSpaceRequired, SecurityMessages.UserServiceSpaceRequired);

    internal static SpoSecurityException ManagementDenied() => new(SecurityDataDenied, SecurityMessages.SecurityDataDenied);

    internal static SpoSecurityException NeedAdministrator() => new(AdministratorRequired, SecurityMessages.AdministratorRequired);

    internal static SpoSecurityException WrongCompanyMode() => new(CompanyWithoutCompanyMode, SecurityMessages.CompanyWithoutCompanyMode);

    internal static SpoSecurityException PolicyBelowFloor() => new(PasswordPolicyBelowFloor, SecurityMessages.PasswordPolicyBelowFloor);

    internal static SpoSecurityException LoginInvalid() => new(ExternalLoginInvalid, SecurityMessages.ExternalLoginInvalid);

    internal static SpoSecurityException PasswordModeDenied() => new(PasswordLoginUnavailable, SecurityMessages.PasswordLoginUnavailable);

    internal static SpoSecurityException ChangeRefused() => new(PasswordChangeRefused, SecurityMessages.PasswordChangeRefused);

    internal static SpoSecurityException PolicyDenied() => new(PasswordRequirementsNotMet, SecurityMessages.PasswordRequirementsNotMet);

    internal static SpoSecurityException PasswordBusy() => new(PasswordServiceBusy, SecurityMessages.PasswordServiceBusy);

    /// <summary>A local security context item has an invalid key or value (card P1.F26.46).</summary>
    public const string ContextItemInvalid = "SPO1394";

    /// <summary>Local security context items are past the count or byte limit (card P1.F26.46).</summary>
    public const string ContextItemLimit = "SPO1395";

    internal static SpoSecurityException InvalidContextItem() => new(ContextItemInvalid, SecurityMessages.ContextItemInvalid);

    internal static SpoSecurityException ContextItemsOverLimit() => new(ContextItemLimit, SecurityMessages.ContextItemLimit);

    private SpoSecurityException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>The stable error code.</summary>
    public string Code { get; }

    internal static SpoSecurityException ExternalWithBuiltIn(string option) =>
        new(ExternalIdentityWithBuiltInOption, SecurityMessages.ExternalIdentityWithBuiltInOption(option));

    internal static SpoSecurityException Twice() => new(AlreadyConfigured, SecurityMessages.AlreadyConfigured);

    internal static SpoSecurityException TwoUserTypes(string first, string second) => new(UserTypeConflict, SecurityMessages.UserTypeConflict(first, second));

    internal static SpoSecurityException InvalidIdentity(string member) => new(IdentityInvalid, SecurityMessages.IdentityInvalid(member));

    internal static SpoSecurityException CompanyDenied() => new(CompanyNotAllowed, SecurityMessages.CompanyNotAllowed);

    internal static SpoSecurityException ContextDenied() => new(ContextRefused, SecurityMessages.ContextRefused);

    internal static SpoSecurityException NoSecurity() => new(ServiceMisuse, SecurityMessages.NoSecurity);

    internal static SpoSecurityException FactoryRequired() => new(ServiceMisuse, SecurityMessages.FactoryRequired);

    internal static SpoSecurityException WrongMode(bool external) =>
        new(ServiceMisuse, external ? SecurityMessages.WrongModeExternal : SecurityMessages.WrongModeBuiltIn);

    internal static SpoSecurityException CodeRoleDenied() => new(CodeRoleLocked, SecurityMessages.CodeRoleLocked);

    internal static SpoSecurityException InvalidRoleDefinition(string detail) => new(RoleDefinitionInvalid, SecurityMessages.RoleDefinitionInvalid(detail));

    internal static SpoSecurityException RowsExcluded() => new(ServiceMisuse, SecurityMessages.RowsExcluded);

    internal static SpoSecurityException SeedNeedsFactory() => new(ServiceMisuse, SecurityMessages.SeedNeedsFactory);

    internal static SpoSecurityException RulePath(string role, string type, string path) =>
        new(RuleReferencePath, SecurityMessages.RuleCriteriaPath(role, type, path));

    internal static SpoSecurityException RulesNeedFactory() => new(ServiceMisuse, SecurityMessages.RulesNeedFactory);
}
