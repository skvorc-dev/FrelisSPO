namespace Frelis.SPO.Security;

/// <summary>A safe diagnostic reason carried by a sign-in result. Experimental (D-64).</summary>
public enum SpoSignInFailureReason
{
    /// <summary>The result has no additional diagnostic reason.</summary>
    None,
    /// <summary>The tenant's authenticator or recovery key could not be opened.</summary>
    KeyUnavailable,
    /// <summary>A passkey was registered, but the account can no longer be given a session (for example it was locked or changed meanwhile).</summary>
    SessionRefused,
}
