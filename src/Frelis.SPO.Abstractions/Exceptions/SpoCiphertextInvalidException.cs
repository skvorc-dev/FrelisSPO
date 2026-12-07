using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when the stored bytes of a protected value cannot be decrypted (D-93, SPO1316): they are damaged, were changed, belong
/// to another row, field, company or tenant, were written under another key, or have a form this version does not know.
/// </summary>
/// <remarks>
/// The reasons are not told apart. The message names the entity class and the property, never a value, a key or a byte, and there
/// is no inner exception. Raised when a protected value is read (card P1.F16.4). Experimental (D-64).
/// </remarks>
public sealed class SpoCiphertextInvalidException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1316";

    internal SpoCiphertextInvalidException(string entity, string property)
        : base(AbstractionsMessages.CiphertextInvalid(entity, property))
    {
        Entity = entity;
        Property = property;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The CLR name of the entity class.</summary>
    public string Entity { get; }

    /// <summary>The name of the property whose value cannot be decrypted.</summary>
    public string Property { get; }
}
