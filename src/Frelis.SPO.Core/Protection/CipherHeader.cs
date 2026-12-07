namespace Frelis.SPO.Core.Protection;

/// <summary>The fixed layout of an encrypted value (D-93, card P1.F16.2a), version 1.</summary>
/// <remarks>
/// The layout is written down in one place: <c>docs/architecture/audit-and-personal-data.md</c>, "Stored formats". The version byte
/// names the whole format: this header, the bound data (<see cref="BoundData"/>) and the plain forms (<see cref="PlainForm"/>); a
/// change to any of them is a new version.
/// </remarks>
internal static class CipherHeader
{
    public const byte Version = 1;

    public const int KeyIdLength = 16;
    public const int SaltLength = 32;
    public const int NonceLength = 12;
    public const int TagLength = 16;

    private const int KeyIdOffset = 1;
    private const int SaltOffset = KeyIdOffset + KeyIdLength;
    private const int NonceOffset = SaltOffset + SaltLength;

    /// <summary>The bytes in front of the ciphertext.</summary>
    public const int Length = NonceOffset + NonceLength;

    /// <summary>The shortest value there can be: a header, one byte of ciphertext (a <c>bool</c>) and the tag.</summary>
    public const int MinimumValueLength = Length + 1 + TagLength;

    /// <summary>Writes the version and the key id and returns where the salt and the nonce go.</summary>
    public static void Write(Span<byte> value, Guid keyId, out Span<byte> salt, out Span<byte> nonce)
    {
        value[0] = Version;
        // Safe: the destination has exactly the 16 bytes a Guid needs.
        keyId.TryWriteBytes(value.Slice(KeyIdOffset, KeyIdLength), bigEndian: true, out _);
        salt = value.Slice(SaltOffset, SaltLength);
        nonce = value.Slice(NonceOffset, NonceLength);
    }

    /// <summary>The key id of a value; false when the bytes are too short or of an unknown version.</summary>
    public static bool TryReadKeyId(ReadOnlySpan<byte> value, out Guid keyId)
    {
        if (value.Length < MinimumValueLength || value[0] != Version)
        {
            keyId = Guid.Empty;
            return false;
        }
        keyId = new Guid(value.Slice(KeyIdOffset, KeyIdLength), bigEndian: true);
        return true;
    }

    public static ReadOnlySpan<byte> Salt(ReadOnlySpan<byte> value) => value.Slice(SaltOffset, SaltLength);

    public static ReadOnlySpan<byte> Nonce(ReadOnlySpan<byte> value) => value.Slice(NonceOffset, NonceLength);
}
