namespace Frelis.SPO.Security;

/// <summary>
/// Well-known named operations of Frelis SPO's security, audit and privacy subsystems (D-89, D-92, D-94, card P1.F14.13).
/// </summary>
/// <remarks>
/// Applications grant these to roles via <see cref="SpoRoleDefinition.AllowOperation"/> or <see cref="SpoOperationGrant"/> and check
/// them via <see cref="ISpoSecurity.HasPermissionAsync"/> (or <see cref="SpoSecurity.CreateAuditAccess"/> for the audit permissions).
/// Experimental (D-64).
/// </remarks>
public static class SpoSecurityOperations
{
    /// <summary>Managing security data (roles, rules, assignments) within a permitted company (<c>security.manage</c>).</summary>
    public const string SecurityManage = "security.manage";

    /// <summary>Reading audit entries (<c>spo.audit.read</c>).</summary>
    public const string AuditRead = "spo.audit.read";

    /// <summary>Decrypting protected values inside audit entries (<c>spo.audit.decrypt</c>).</summary>
    public const string AuditDecrypt = "spo.audit.decrypt";

    /// <summary>Acting on behalf of another actor (<c>spo.impersonate</c>).</summary>
    public const string Impersonate = "spo.impersonate";

    /// <summary>Exporting a data subject's personal data (<c>privacy.export</c>).</summary>
    public const string PrivacyExport = "privacy.export";

    /// <summary>Erasing a data subject's personal data (<c>privacy.erase</c>).</summary>
    public const string PrivacyErase = "privacy.erase";

    /// <summary>Restricting processing of a data subject's personal data (<c>privacy.restrict</c>).</summary>
    public const string PrivacyRestrict = "privacy.restrict";

    /// <summary>Managing privacy policies and retention rules (<c>privacy.policy</c>).</summary>
    public const string PrivacyPolicy = "privacy.policy";
}
