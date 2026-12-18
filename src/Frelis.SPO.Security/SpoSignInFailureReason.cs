namespace Frelis.SPO.Security;

/// <summary>A safe diagnostic reason carried by a sign-in result. Experimental (D-64).</summary>
public enum SpoSignInFailureReason
{
    /// <summary>The result has no additional diagnostic reason.</summary>
    None,
    /// <summary>The tenant's authenticator or recovery key could not be opened.</summary>
    KeyUnavailable,
}
