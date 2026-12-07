using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>A key cannot be parsed from or represented as invariant key text.</summary>
public sealed class SpoKeyTextException : FormatException
{
    /// <summary>The invariant error code for an invalid or unsupported key text conversion.</summary>
    public const string ErrorCode = "SPO1505";

    /// <summary>Creates a key text error without including the key or its input text.</summary>
    public SpoKeyTextException() : base(AbstractionsMessages.KeyTextInvalid) { }

    internal SpoKeyTextException(string message) : base(message) { }

    /// <summary>The invariant error code.</summary>
    public string Code => ErrorCode;
}
