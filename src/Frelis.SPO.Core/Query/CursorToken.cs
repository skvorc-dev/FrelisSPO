using System.Buffers.Binary;
using System.Buffers.Text;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The token of a <c>ToPageAfter</c> cursor (card P1.F18.4): signed, not encrypted. The values of the last row's keys can be read from it,
/// so it must never hold a secret; that is documented where a cursor is offered.
/// </summary>
/// <remarks>
/// <para>
/// Layout, version 1 (one byte of version, so a later version can add encryption): <c>[0]</c> version 1, <c>[1..9)</c> key id,
/// <c>[9..25)</c> query fingerprint, <c>[25]</c> number of keys, then one value per key in <see cref="CursorValueCodec"/> form, then the
/// 32-byte HMAC-SHA256 of everything before it. Text: base64url without padding, at most <see cref="MaxChars"/> characters.
/// </para>
/// <para>
/// Reading checks in this order, and each refusal comes before the work behind it: length (nothing decoded, nothing hashed); strict text;
/// version; size; key id (unknown: one MAC for the same time, then Expired); signature in fixed time, before any byte of the payload is
/// read; the query fingerprint (NotThisQuery); the payload. Every refusal but the first three is a typed exception without the token in it.
/// </para>
/// <para>
/// Version 2, for cursors a server hands to clients: the same, with the issue time as 8 bytes big-endian Unix seconds (UTC) after the
/// fingerprint, so <c>[33]</c> is the number of keys. The time is under the MAC; it is checked after the fingerprint and before the
/// payload: more than <see cref="MaxFutureSkewSeconds"/> seconds ahead of the reader's clock is Invalid, older than the lifetime is
/// Expired. Each version is read only by its own overload, so a local cursor never passes for a server one or the other way round.
/// </para>
/// </remarks>
internal static class CursorToken
{
    internal const int MaxChars = 1024;
    internal const byte Version = 1;
    internal const byte TimedVersion = 2;

    /// <summary>How far ahead of the reader's clock a version-2 issue time may be, for clock skew between servers.</summary>
    internal const long MaxFutureSkewSeconds = 60;

    private const int FingerprintOffset = 1 + CursorKeyRing.KeyIdBytes;
    private const int FingerprintBytes = 16;
    private const int TimeOffset = FingerprintOffset + FingerprintBytes;
    private const int HeaderBytes = 1 + CursorKeyRing.KeyIdBytes + FingerprintBytes + 1;
    private const int MinBytes = HeaderBytes + 1 + CursorKeyRing.MacBytes - 1; // 58: a header, at least one tag byte, and the MAC
    private const int MinChars = 78; // base64url of 58 bytes
    private const int TimedHeaderBytes = HeaderBytes + 8;
    private const int TimedMinBytes = TimedHeaderBytes + 1 + CursorKeyRing.MacBytes - 1; // 66, as above with the issue time
    private const int TimedMinChars = 88; // base64url of 66 bytes

    /// <summary>The token for the row whose key values are <paramref name="values"/>, or null when it is longer than <see cref="MaxChars"/> or a value cannot be written.</summary>
    internal static string? Create(CursorKeyRing ring, byte[] canonical, IReadOnlyList<object?> values) => Create(ring, canonical, values, Version, null);

    /// <summary>
    /// The version-2 token for the row whose key values are <paramref name="values"/>, issued at <paramref name="issuedAt"/> (whole seconds, UTC),
    /// or null when it is longer than <see cref="MaxChars"/> or a value cannot be written.
    /// </summary>
    internal static string? Create(CursorKeyRing ring, byte[] canonical, IReadOnlyList<object?> values, DateTimeOffset issuedAt) =>
        Create(ring, canonical, values, TimedVersion, issuedAt.ToUnixTimeSeconds());

    private static string? Create(CursorKeyRing ring, byte[] canonical, IReadOnlyList<object?> values, byte version, long? issuedAt)
    {
        var writer = new ByteWriter();
        writer.Byte(version);
        writer.Raw(ring.SigningId);
        writer.Raw(CursorKeyRing.Fingerprint(ring.SigningFingerprintKey, canonical));
        if (issuedAt is { } seconds)
            writer.Int64(seconds);
        writer.Byte((byte)values.Count);
        foreach (var value in values)
            if (!CursorValueCodec.TryWrite(writer, value, strict: true))
                return null;
        // The text length is known before the signature is computed: a token over the cap is not signed.
        if (Base64Url.GetEncodedLength(writer.Length + CursorKeyRing.MacBytes) > MaxChars)
            return null;
        writer.Raw(ring.Sign(writer.Span));
        return Base64Url.EncodeToString(writer.Span);
    }

    /// <summary>Checks a version-1 cursor against the ring and the query, and returns the key values of the row it was issued for.</summary>
    /// <exception cref="SpoCursorException">Invalid, Expired or NotThisQuery.</exception>
    internal static IReadOnlyList<object?> Read(CursorKeyRing ring, string cursor, byte[] canonical, IReadOnlyList<KeysetKey> keys) =>
        ReadPayload(Open(ring, cursor, canonical, Version, MinChars, MinBytes), HeaderBytes, keys);

    /// <summary>Checks a version-2 cursor against the ring, the query and the clock, and returns the key values of the row it was issued for.</summary>
    /// <param name="ring">The keys that may have signed the cursor.</param>
    /// <param name="cursor">The cursor text from the client.</param>
    /// <param name="canonical">The canonical bytes of the query.</param>
    /// <param name="keys">The keyset keys of the query.</param>
    /// <param name="now">The reader's clock.</param>
    /// <param name="lifetime">How long after its issue time a cursor is accepted, in whole seconds; a cursor exactly this old is still valid.</param>
    /// <exception cref="SpoCursorException">Invalid, Expired or NotThisQuery.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lifetime"/> is not positive.</exception>
    internal static IReadOnlyList<object?> Read(CursorKeyRing ring, string cursor, byte[] canonical, IReadOnlyList<KeysetKey> keys, DateTimeOffset now, TimeSpan lifetime)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);
        var body = Open(ring, cursor, canonical, TimedVersion, TimedMinChars, TimedMinBytes);
        // 8: the issue time, which the verified signature covers.
        var issued = BinaryPrimitives.ReadInt64BigEndian(body.AsSpan(TimeOffset, 8));
        var current = now.ToUnixTimeSeconds();
        if (issued > current + MaxFutureSkewSeconds)
            throw SpoCursorException.Invalid();
        // A subtraction from the clock, not from the issue time, so no issued value can overflow it.
        if (issued < current - (lifetime.Ticks / TimeSpan.TicksPerSecond))
            throw SpoCursorException.Expired();
        // 9: the payload.
        return ReadPayload(body, TimedHeaderBytes, keys);
    }

    // Steps 1 to 7, common to both versions: the signed body (without the MAC) of a cursor that is ours and for this query.
    private static byte[] Open(CursorKeyRing ring, string cursor, byte[] canonical, byte version, int minChars, int minBytes)
    {
        // 1 and 2: nothing is decoded or hashed before the length and the characters are right.
        if (cursor.Length > MaxChars || cursor.Length < minChars || !TryDecode(cursor, out var bytes))
            throw SpoCursorException.Invalid();
        // 3 and 4.
        if (bytes[0] != version || bytes.Length < minBytes)
            throw SpoCursorException.Invalid();
        var bodyLength = bytes.Length - CursorKeyRing.MacBytes;
        var body = bytes.AsSpan(0, bodyLength);
        var mac = bytes.AsSpan(bodyLength);
        // 5 and 6: the signature, before any byte of the payload is interpreted.
        if (!ring.TryVerify(body.Slice(1, CursorKeyRing.KeyIdBytes), body, mac, out var fingerprintKey, out var known))
            throw known ? SpoCursorException.Invalid() : SpoCursorException.Expired();
        // 7: the cursor is ours; it must be for this query.
        var expected = CursorKeyRing.Fingerprint(fingerprintKey!, canonical); // Safe: set when the key is known, which a verified signature needs.
        if (!CursorKeyRing.FixedTimeEquals(expected, body.Slice(FingerprintOffset, FingerprintBytes)))
            throw SpoCursorException.NotThisQuery();
        return bytes[..bodyLength];
    }

    // The payload, strictly: the key count ends the header, then exactly one value per key and nothing after.
    private static object?[] ReadPayload(byte[] body, int headerBytes, IReadOnlyList<KeysetKey> keys)
    {
        if (body[headerBytes - 1] != keys.Count)
            throw SpoCursorException.Invalid();
        ReadOnlySpan<byte> payload = body.AsSpan(headerBytes);
        var values = new object?[keys.Count];
        for (var i = 0; i < values.Length; i++)
        {
            if (!CursorValueCodec.TryRead(ref payload, CursorValueCodec.TagOf(keys[i].Schema.StorageType), keys[i].Nullable, out values[i]))
                throw SpoCursorException.Invalid();
        }
        return payload.IsEmpty ? values : throw SpoCursorException.Invalid();
    }

    // Only the URL-safe alphabet, no padding, no white space; the text must be what the bytes encode to, so no spare bit is a free change.
    private static bool TryDecode(string text, out byte[] bytes)
    {
        bytes = [];
        foreach (var c in text)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
                return false;
        if (text.Length % 4 == 1)
            return false;
        var buffer = new byte[Base64Url.GetMaxDecodedLength(text.Length)];
        try
        {
            if (!Base64Url.TryDecodeFromChars(text, buffer, out var written))
                return false;
            bytes = buffer[..written];
        }
        catch (FormatException)
        {
            // The decoder throws, though named Try, for a text it cannot read; that is a refusal like any other.
            return false;
        }
        return string.Equals(Base64Url.EncodeToString(bytes), text, StringComparison.Ordinal);
    }
}
