namespace Frelis.SPO.Security;

/// <summary>A WebAuthn ceremony's browser options and its short-lived continuation.</summary>
public sealed class SpoPasskeyRequest
{
    internal SpoPasskeyRequest(SpoPendingHandle pending, string optionsJson) =>
        (Pending, OptionsJson) = (pending, optionsJson);

    /// <summary>The continuation used to complete this ceremony in the same tenant.</summary>
    public SpoPendingHandle Pending { get; }

    /// <summary>The WebAuthn public-key options to give the browser.</summary>
    public string OptionsJson { get; }
}
