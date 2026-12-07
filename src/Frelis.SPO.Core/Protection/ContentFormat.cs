using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// The fixed layout of encrypted file content (D-93, card P1.F16.2b), version 1: a header, then chunks.
/// </summary>
/// <remarks>
/// <para><b>Header</b> (61 bytes, plain): version (1) ‖ key id (16) ‖ salt (32) ‖ nonce prefix (8) ‖ chunk size (4, big-endian).</para>
/// <para><b>Chunk:</b> ciphertext (the chunk's plain length) ‖ tag (16). Every chunk but the last holds exactly the chunk size; the last holds 0 to
/// the chunk size, and holds 0 bytes only in an empty file, so one content has exactly one encoding.</para>
/// <para><b>Content key:</b> <c>HKDF-SHA256(person or privacy key, salt, info: "spo-content-v1" ‖ tenant ‖ company ‖ file id)</c>, 32 bytes.</para>
/// <para><b>Nonce</b> of a chunk: prefix (8) ‖ chunk index (4, big-endian). <b>Associated data</b> of a chunk: the whole header ‖ chunk index
/// (4, big-endian) ‖ last-chunk flag (1), so no header field can be changed, no chunk moved, dropped or repeated, and the last one cannot be
/// cut off. The layout is written down in <c>docs/architecture/audit-and-personal-data.md</c>.</para>
/// </remarks>
internal static class ContentFormat
{
    public const byte Version = 1;

    public const int KeyIdLength = 16;
    public const int SaltLength = 32;
    public const int NoncePrefixLength = 8;
    public const int TagLength = 16;
    public const int NonceLength = 12;

    private const int KeyIdOffset = 1;
    private const int SaltOffset = KeyIdOffset + KeyIdLength;
    private const int PrefixOffset = SaltOffset + SaltLength;
    private const int ChunkSizeOffset = PrefixOffset + NoncePrefixLength;

    /// <summary>The bytes in front of the first chunk.</summary>
    public const int HeaderLength = ChunkSizeOffset + sizeof(uint);

    /// <summary>The associated data of a chunk: the header, the chunk index and the last-chunk flag.</summary>
    public const int AssociatedDataLength = HeaderLength + sizeof(uint) + 1;

    /// <summary>The chunk size of a file, aligned with the PostgreSQL content rows.</summary>
    public const int DefaultChunkSize = 1024 * 1024;

    /// <summary>The smallest chunk size a header may name.</summary>
    public const int MinimumChunkSize = 1024;

    /// <summary>The largest chunk size a writer may choose; a reader accepts up to its own limit, so a forged header cannot force a large buffer.</summary>
    public const int MaximumChunkSize = 16 * 1024 * 1024;

    private static readonly byte[] KeyInfoLabel = Encoding.ASCII.GetBytes("spo-content-v1");

    public static void WriteHeader(Span<byte> header, Guid keyId, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> noncePrefix, int chunkSize)
    {
        header[0] = Version;
        // Safe: the destination has exactly the 16 bytes a Guid needs.
        keyId.TryWriteBytes(header.Slice(KeyIdOffset, KeyIdLength), bigEndian: true, out _);
        salt.CopyTo(header.Slice(SaltOffset, SaltLength));
        noncePrefix.CopyTo(header.Slice(PrefixOffset, NoncePrefixLength));
        BinaryPrimitives.WriteUInt32BigEndian(header[ChunkSizeOffset..], (uint)chunkSize);
    }

    /// <summary>Reads and checks a header; false when the version is unknown, the key id is not the expected one or the chunk size is out of range.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> header, Guid expectedKeyId, int maximumChunkSize, out int chunkSize)
    {
        chunkSize = 0;
        if (header.Length != HeaderLength || header[0] != Version)
            return false;
        if (new Guid(header.Slice(KeyIdOffset, KeyIdLength), bigEndian: true) != expectedKeyId)
            return false;
        var size = BinaryPrimitives.ReadUInt32BigEndian(header[ChunkSizeOffset..]);
        if (size < MinimumChunkSize || size > (uint)maximumChunkSize)
            return false;
        chunkSize = (int)size;
        return true;
    }

    /// <summary>The key id a header names, without any other check; false when the bytes are too few or of an unknown version (card P1.F5d.11).</summary>
    /// <remarks>Only to find the key: <see cref="TryReadHeader"/> checks the header again against that key, and every chunk's tag covers the whole header.</remarks>
    public static bool TryReadKeyId(ReadOnlySpan<byte> header, out Guid keyId)
    {
        keyId = Guid.Empty;
        if (header.Length < HeaderLength || header[0] != Version)
            return false;
        keyId = new Guid(header.Slice(KeyIdOffset, KeyIdLength), bigEndian: true);
        return true;
    }

    /// <summary>
    /// The number of stored bytes of <paramref name="plainLength"/> plain bytes written with <paramref name="chunkSize"/> (card P1.F5d.11): the header,
    /// the plain bytes and one tag per chunk, at least one chunk. One content has exactly one encoding, so this is exact.
    /// </summary>
    public static long StoredLength(long plainLength, int chunkSize = DefaultChunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(plainLength);
        var chunks = plainLength == 0 ? 1 : (plainLength + chunkSize - 1) / chunkSize;
        return HeaderLength + plainLength + chunks * TagLength;
    }

    public static ReadOnlySpan<byte> Salt(ReadOnlySpan<byte> header) => header.Slice(SaltOffset, SaltLength);

    public static ReadOnlySpan<byte> NoncePrefix(ReadOnlySpan<byte> header) => header.Slice(PrefixOffset, NoncePrefixLength);

    /// <summary>The key of one file.</summary>
    public static void DeriveContentKey(ReadOnlySpan<byte> key, ReadOnlySpan<byte> salt, Guid tenantId, Guid companyId, Guid fileId, Span<byte> contentKey)
    {
        Span<byte> info = stackalloc byte[KeyInfoLabel.Length + 3 * 16];
        KeyInfoLabel.CopyTo(info);
        var rest = info[KeyInfoLabel.Length..];
        foreach (var id in (ReadOnlySpan<Guid>)[tenantId, companyId, fileId])
        {
            // Safe: the buffer was sized for the three ids.
            id.TryWriteBytes(rest, bigEndian: true, out _);
            rest = rest[16..];
        }
        HKDF.DeriveKey(HashAlgorithmName.SHA256, key, contentKey, salt, info);
    }

    public static void Nonce(ReadOnlySpan<byte> header, uint index, Span<byte> nonce)
    {
        NoncePrefix(header).CopyTo(nonce);
        BinaryPrimitives.WriteUInt32BigEndian(nonce[NoncePrefixLength..], index);
    }

    public static void AssociatedData(ReadOnlySpan<byte> header, uint index, bool last, Span<byte> data)
    {
        header.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data[HeaderLength..], index);
        data[HeaderLength + sizeof(uint)] = last ? (byte)1 : (byte)0;
    }
}
