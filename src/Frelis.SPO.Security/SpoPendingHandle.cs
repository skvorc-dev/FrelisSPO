namespace Frelis.SPO.Security;

/// <summary>A short-lived credential for continuing sign-in. Experimental (D-64).</summary>
public sealed class SpoPendingHandle
{
    /// <summary>Reassembles a handle received over a trusted transport. The server validates it when used.</summary>
    /// <param name="token">The case-sensitive token returned by the sign-in operation.</param>
    public SpoPendingHandle(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        Token = token;
    }

    /// <summary>The opaque continuation token. Transfer only to the client or service handling the next step.</summary>
    public string Token { get; }
}
