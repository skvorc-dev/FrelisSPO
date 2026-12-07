using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Frelis.SPO.Core.Protection;

/// <summary>Wraps a key under its parent with AES-256-GCM (D-93, card P1.F16.3a).</summary>
/// <remarks>
/// The layout of a wrapped key and its associated data, version 1, are written down in one place:
/// <c>docs/architecture/audit-and-personal-data.md</c>, "Stored formats". A wrap is bound to the tenant, the key id, the parent
/// id, the kind and the owner, so a row that was copied to another tenant, re-parented or given another kind or owner does not
/// unwrap. A parent wraps many keys with random 12-byte nonces, far below the number where two would be likely to meet.
/// </remarks>
internal static class KeyWrap
{
    public const byte Version = 1;

    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int NonceOffset = 1;
    private const int KeyOffset = NonceOffset + NonceLength;
    private const int TagOffset = KeyOffset + ValueCodec.KeyLength;

    /// <summary>The length of a wrapped key.</summary>
    public const int WrappedLength = TagOffset + TagLength;

    private const int IdLength = 16;

    /// <summary>The associated data of one key's wrap.</summary>
    /// <exception cref="ArgumentException">The owner is not valid Unicode. The message does not hold it.</exception>
    public static byte[] BoundData(Guid tenantId, Guid keyId, Guid parentId, KeyKind kind, string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        const int fixedLength = 1 + 3 * IdLength + 1;
        byte[] data;
        try
        {
            data = new byte[fixedLength + PlainForm.Utf8.GetByteCount(owner)];
            PlainForm.Utf8.GetBytes(owner, data.AsSpan(fixedLength));
        }
        catch (System.Text.EncoderFallbackException)
        {
            throw new ArgumentException("The owner of a key is not valid Unicode text.", nameof(owner));
        }
        data[0] = Version;
        var rest = data.AsSpan(1);
        foreach (var id in (ReadOnlySpan<Guid>)[tenantId, keyId, parentId])
        {
            // Safe: the buffer was sized for the three ids.
            id.TryWriteBytes(rest, bigEndian: true, out _);
            rest = rest[IdLength..];
        }
        rest[0] = checked((byte)kind);
        return data;
    }

    /// <summary>
    /// The associated data of a tenant's root key wrapped under the server key of the database option (card P1.F16.3c): the tenant, empty
    /// key and parent ids, kind 0 (which no stored key has) and the owner <c>root</c>.
    /// </summary>
    public static byte[] RootBoundData(Guid tenantId) => BoundData(tenantId, Guid.Empty, Guid.Empty, 0, "root");

    /// <summary>The key wrapped under <paramref name="parentKey"/>.</summary>
    /// <param name="parentKey">The parent key, 32 bytes.</param>
    /// <param name="key">The key to wrap, 32 bytes.</param>
    /// <param name="boundData">The associated data of the key (<see cref="BoundData"/>).</param>
    /// <param name="random">Fills the nonce.</param>
    public static byte[] Wrap(ReadOnlySpan<byte> parentKey, ReadOnlySpan<byte> key, ReadOnlySpan<byte> boundData, ValueCodec.RandomFill random)
    {
        RequireKey(parentKey, nameof(parentKey));
        RequireKey(key, nameof(key));
        var wrapped = new byte[WrappedLength];
        wrapped[0] = Version;
        var nonce = wrapped.AsSpan(NonceOffset, NonceLength);
        random(nonce);
        using var cipher = new AesGcm(parentKey, TagLength);
        cipher.Encrypt(nonce, key, wrapped.AsSpan(KeyOffset, ValueCodec.KeyLength), wrapped.AsSpan(TagOffset), boundData);
        return wrapped;
    }

    /// <summary>
    /// Unwraps a key into <paramref name="key"/>; false when the bytes are of another length or version, or do not authenticate under
    /// <paramref name="parentKey"/> and <paramref name="boundData"/>. <paramref name="key"/> then holds zeros.
    /// </summary>
    public static bool TryUnwrap(ReadOnlySpan<byte> parentKey, ReadOnlySpan<byte> wrapped, ReadOnlySpan<byte> boundData, Span<byte> key)
    {
        RequireKey(parentKey, nameof(parentKey));
        RequireKey(key, nameof(key));
        key.Clear();
        if (wrapped.Length != WrappedLength || wrapped[0] != Version)
            return false;
        using var cipher = new AesGcm(parentKey, TagLength);
        try
        {
            cipher.Decrypt(wrapped.Slice(NonceOffset, NonceLength), wrapped.Slice(KeyOffset, ValueCodec.KeyLength), wrapped[TagOffset..], key, boundData);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            key.Clear();
            return false;
        }
    }

    private static void RequireKey(ReadOnlySpan<byte> key, string name)
    {
        if (key.Length != ValueCodec.KeyLength)
            throw new ArgumentException("A key is 32 bytes.", name);
    }
}
