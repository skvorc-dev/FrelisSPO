namespace Frelis.SPO.Security;

/// <summary>The result of a built-in sign-in attempt. Experimental (D-64).</summary>
public enum SpoSignInStatus
{
    /// <summary>The first factor failed or the request could not be completed.</summary>
    Failed,
    /// <summary>A factor that proves the user by itself (an external identity) was supplied while access was locked. A password sign-in of a
    /// locked account answers <see cref="Failed"/>.</summary>
    LockedOut,
    /// <summary>
    /// Continue with a second factor.
    /// </summary>
    /// <remarks>
    /// With passkeys enabled the only enrolled factor can be a passkey, so the TOTP and recovery-code completions cannot finish this
    /// continuation. A host must implement the passkey continuation (<c>BeginPasskeySecondFactorAsync</c> and <c>CompletePasskeySignInAsync</c>)
    /// before it enables passkeys; wrong-factor submissions spend continuation attempts and count toward account lockout.
    /// </remarks>
    SecondFactorRequired,
    /// <summary>The first factor was accepted and the password must be replaced.</summary>
    PasswordChangeRequired,
    /// <summary>The user needs to enroll a factor required by policy.</summary>
    EnrollmentRequired,
    /// <summary>The factors and policy checks succeeded and a sealed context is available.</summary>
    Succeeded,
}
