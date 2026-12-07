using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when the content of a protected file is opened after the key it was encrypted under was destroyed (D-93, SPO1422): the content is
/// erased and cannot be read again.
/// </summary>
/// <remarks>
/// A stream cannot be "empty with a flag", so opening is the error state (card P1.F16.2b). It is not <see cref="SpoCiphertextInvalidException"/>:
/// nothing is damaged, the key was destroyed on purpose. The message names the file id, which is not secret, and no key bytes. Experimental (D-64).
/// </remarks>
public sealed class SpoContentErasedException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1422";

    internal SpoContentErasedException(Guid fileId)
        : base(AbstractionsMessages.ContentErased(fileId)) => FileId = fileId;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The id of the file whose content is erased.</summary>
    public Guid FileId { get; }
}
