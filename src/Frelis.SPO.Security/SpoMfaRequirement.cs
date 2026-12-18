namespace Frelis.SPO.Security;

/// <summary>The minimum authenticator policy for built-in users. Experimental (D-64).</summary>
public enum SpoMfaRequirement
{
    /// <summary>Authenticator enrollment is disabled unless the tenant applies a stronger policy.</summary>
    Off,
    /// <summary>Users may enroll. An enrolled authenticator is required at sign-in.</summary>
    Optional,
    /// <summary>Users with an administrative role in any company must enroll.</summary>
    RequiredForAdmins,
    /// <summary>Every user must enroll.</summary>
    Required,
}
