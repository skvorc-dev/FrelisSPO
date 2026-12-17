namespace Frelis.SPO.Security;

/// <summary>The result of a built-in sign-in attempt. Experimental (D-64).</summary>
public enum SpoSignInStatus
{
    /// <summary>The first factor failed or the request could not be completed.</summary>
    Failed,
    /// <summary>The correct first factor was supplied while access was locked.</summary>
    LockedOut,
    /// <summary>Continue with a second factor.</summary>
    SecondFactorRequired,
    /// <summary>The first factor was accepted and the password must be replaced.</summary>
    PasswordChangeRequired,
    /// <summary>The user needs to enroll a factor required by policy.</summary>
    EnrollmentRequired,
    /// <summary>The factors and policy checks succeeded and a sealed context is available.</summary>
    Succeeded,
}
