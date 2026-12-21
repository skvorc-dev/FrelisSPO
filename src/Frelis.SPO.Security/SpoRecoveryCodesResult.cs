namespace Frelis.SPO.Security;

/// <summary>The outcome of replacing a user's recovery codes: the new codes, and separately a context that is valid after the security stamp changed. Experimental (D-64).</summary>
/// <remarks>
/// Replacing the codes rotates the user's security stamp, so the context that asked for them is refused afterwards. <see cref="Codes"/> are committed before
/// <see cref="Context"/> is made, and a refusal of the new context never takes the codes back: when <see cref="Context"/> is null the codes are still the user's
/// only valid ones and the caller must show them, then sign the user in again. The codes and the stamp are never traced or logged; keep the codes private.
/// </remarks>
public sealed class SpoRecoveryCodesResult
{
    internal SpoRecoveryCodesResult(IReadOnlyList<string> codes, SpoSecurityContext? context)
    {
        Codes = codes;
        Context = context;
    }

    /// <summary>The new recovery codes, shown once; the previous codes no longer work.</summary>
    public IReadOnlyList<string> Codes { get; }

    /// <summary>A fresh admitted context for the same user, tenant and company selection, carrying the new security stamp; null when the account or its companies no longer admit one.</summary>
    /// <remarks>It carries none of the application items of the old context.</remarks>
    public SpoSecurityContext? Context { get; }
}
