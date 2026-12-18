namespace Frelis.SPO.Security;

/// <summary>Controls whether tenant settings can trust a host-verified external login as the second factor. Experimental (D-64).</summary>
public enum SpoExternalLoginMfa
{
    /// <summary>A tenant can enable this trust explicitly. It is disabled in unset tenant settings.</summary>
    TenantChooses,
    /// <summary>Built-in sign-in always requires its own second factor when the policy calls for one.</summary>
    Never,
}
