namespace Frelis.SPO.Security;

/// <summary>Controls password use for built-in users. Experimental (D-64).</summary>
public enum SpoPasswordLogin
{
    /// <summary>Passwords can be used alongside external logins.</summary>
    Enabled,
    /// <summary>Passwords cannot be set or used.</summary>
    Disabled,
    /// <summary>Linking an external login removes the password. A new password requires removing all external logins.</summary>
    DisabledWhenExternalLinked,
}
