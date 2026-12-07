using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>Thrown when a middle-tier message or value does not have the form the protocol defines (SPO1200, D-164).</summary>
/// <remarks>
/// Internal for now: the server maps it to the error envelope (card P1.F26.7) and the client package decides its public form (card P1.F26.10).
/// The message names a type, a field number or a limit, never a value.
/// </remarks>
internal sealed class SpoWireException : Exception
{
    /// <summary>A malformed message, value or header on the middle-tier wire.</summary>
    public const string ErrorCode = "SPO1200";

    public SpoWireException(string message)
        : base(message)
    {
    }

    public SpoWireException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    internal static SpoWireException MessageInvalid(Exception? inner = null) =>
        inner is null ? new(WireMessages.WireMessageInvalid) : new(WireMessages.WireMessageInvalid, inner);
}
