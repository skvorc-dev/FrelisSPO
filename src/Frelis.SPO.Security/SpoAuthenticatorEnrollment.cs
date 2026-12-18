namespace Frelis.SPO.Security;

/// <summary>Private data the user needs to add an authenticator. Experimental (D-64).</summary>
public sealed class SpoAuthenticatorEnrollment
{
    internal SpoAuthenticatorEnrollment(string secret, DateTime expiresUtc, SpoPendingHandle pending)
    {
        Secret = secret;
        ExpiresUtc = expiresUtc;
        Pending = pending;
    }

    /// <summary>The short-lived credential to confirm this enrollment. Keep it private.</summary>
    public SpoPendingHandle Pending { get; }

    /// <summary>The Base32 secret to enter into a SHA-1, six-digit, 30-second authenticator. Keep this value private.</summary>
    public string Secret { get; }

    /// <summary>When the enrollment expires if the first authenticator code has yet to be verified.</summary>
    public DateTime ExpiresUtc { get; }
}
