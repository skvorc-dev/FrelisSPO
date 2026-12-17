using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>Thrown when the security setup of a model is not valid (D-89, D-149, card P1.F14.1).</summary>
/// <remarks>
/// Experimental (D-64). Thrown by <c>UseSecurity</c> while the model is being built, so a model that would be unsafe is never defined: it
/// fails closed. The message names the option, never a value.
/// </remarks>
public sealed class SpoSecurityException : Exception
{
    /// <summary><c>ExternalIdentity()</c> together with an option that only built-in users have, such as <c>UserType&lt;T&gt;()</c>.</summary>
    public const string ExternalIdentityWithBuiltInOption = "SPO1291";

    /// <summary><c>UseSecurity</c> was called a second time on the same model builder.</summary>
    public const string AlreadyConfigured = "SPO1292";

    /// <summary>
    /// A row of the security tables carries a company value without company mode: every company value is the empty key then. The code of
    /// the rejection that the commit reports; it is no exception of this type.
    /// </summary>
    public const string CompanyWithoutCompanyMode = "SPO1293";

    /// <summary><c>UserType&lt;T&gt;()</c> was called twice with different classes: a model has one user class.</summary>
    public const string UserTypeConflict = "SPO1294";

    /// <summary>An external identity or a context request is not valid: a blank or over-long user id, a blank role name, an empty key, a missing tenant in tenant mode, or companies without company mode (card P1.F14.2).</summary>
    public const string IdentityInvalid = "SPO1296";

    /// <summary>A company is not one the user may use, or is the empty key (card P1.F14.2).</summary>
    public const string CompanyNotAllowed = "SPO1297";

    /// <summary>A built-in user cannot be given a context: unknown, inactive or a stale security stamp. One code and one message for all three (card P1.F14.2).</summary>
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

    internal static SpoSecurityException InvalidRoleDefinition(string detail) => new(RoleDefinitionInvalid, SecurityMessages.RoleDefinitionInvalid(detail));

    internal static SpoSecurityException SeedNeedsFactory() => new(ServiceMisuse, SecurityMessages.SeedNeedsFactory);

    internal static SpoSecurityException RulesNeedFactory() => new(ServiceMisuse, SecurityMessages.RulesNeedFactory);
}
