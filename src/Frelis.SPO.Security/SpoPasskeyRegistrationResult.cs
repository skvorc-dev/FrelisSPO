namespace Frelis.SPO.Security;

/// <summary>The outcome of completing a passkey registration: whether the credential was stored, and separately what became of the session. Experimental (D-64).</summary>
/// <remarks>
/// Storing the credential and admitting the user are two steps. <see cref="Registered"/> is true only after the credential, its security stamp
/// rotation, any password removal and the consumed handles were committed together, and a later refusal never turns it back to false.
/// A caller must not ask the user to register again when <see cref="Registered"/> is true, because the consumed handles cannot be replayed.
/// It does not identify the stored credential, and a refused <see cref="SignIn"/> does not undo the registration.
/// </remarks>
public sealed class SpoPasskeyRegistrationResult
{
    internal SpoPasskeyRegistrationResult(bool registered, SpoSignInResult signIn)
    {
        Registered = registered;
        SignIn = signIn;
    }

    /// <summary>True when the credential was committed.</summary>
    public bool Registered { get; }

    /// <summary>The session outcome. Succeeded carries the context with the new security stamp; otherwise the status and <see cref="SpoSignInResult.FailureReason"/> say why no session was granted.</summary>
    public SpoSignInResult SignIn { get; }
}
