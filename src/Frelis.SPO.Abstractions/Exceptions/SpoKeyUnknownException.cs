using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a protected value names a key id that the tenant's key table does not hold at all (D-93, SPO1332).
/// </summary>
/// <remarks>
/// An unknown key is never read as an erased value: a destroyed key keeps a tombstone, so a missing row means the value or the key
/// table is damaged, or the value belongs to another tenant or database. The message names the key id, which is not secret, and
/// no key bytes. Experimental (D-64).
/// </remarks>
public sealed class SpoKeyUnknownException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1332";

    internal SpoKeyUnknownException(Guid keyId)
        : base(AbstractionsMessages.KeyUnknown(keyId)) => KeyId = keyId;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The key id the value names.</summary>
    public Guid KeyId { get; }
}
