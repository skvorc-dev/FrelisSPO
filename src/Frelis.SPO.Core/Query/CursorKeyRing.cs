using System.Security.Cryptography;
using System.Text;

namespace Frelis.SPO.Core.Query;

/// <summary>The signing keys of <c>ToPageAfter</c> cursors (card P1.F18.4): the first key signs, every key verifies, so keys can be rotated.</summary>
/// <remarks>
/// <para>
/// Each key yields three values by HMAC with a fixed label, so one secret never serves two purposes: the 8-byte key id, the signing key of the
/// token and the key of the query fingerprint. Key bytes are copied and never appear in a message, a trace or <see cref="ToString"/>.
/// </para>
/// <para>Without configured keys a ring holds one random 32-byte key made once per process: cursors then work within the process only.</para>
/// </remarks>
internal sealed class CursorKeyRing : IEquatable<CursorKeyRing>
{
    internal const int MinKeyBytes = 32;
    internal const int MaxKeyBytes = 1024;
    internal const int MaxKeys = 8;
    internal const int KeyIdBytes = 8;
    internal const int MacBytes = 32;

    private static readonly Lazy<CursorKeyRing> ProcessRing = new(() => new CursorKeyRing([RandomNumberGenerator.GetBytes(32)]));

    // A key no cursor was signed with: an unknown key id still costs one MAC, so the answer does not tell a known id from an unknown one.
    private static readonly byte[] DummyKey = RandomNumberGenerator.GetBytes(32);

    private readonly Derived[] keys;
    private long macComputations;

    /// <summary>A ring of <paramref name="secrets"/> in order; the caller has checked their number and sizes.</summary>
    internal CursorKeyRing(IEnumerable<byte[]> secrets)
    {
        keys = [.. secrets.Select(static secret => new Derived(secret))];
    }

    /// <summary>The ring of a model without configured keys: one random key for the whole process.</summary>
    internal static CursorKeyRing Process => ProcessRing.Value;

    /// <summary>
    /// Checks and copies the keys of <c>UseCursorKeys</c>: one to <see cref="MaxKeys"/> keys of <see cref="MinKeyBytes"/> to
    /// <see cref="MaxKeyBytes"/> bytes, no two the same. Returns null for a set that breaks a rule, so the caller reports it without the keys.
    /// </summary>
    internal static CursorKeyRing? TryCreate(IEnumerable<ReadOnlyMemory<byte>> secrets)
    {
        var copies = new List<byte[]>();
        foreach (var secret in secrets)
        {
            if (copies.Count == MaxKeys || secret.Length < MinKeyBytes || secret.Length > MaxKeyBytes)
                return null;
            copies.Add(secret.ToArray());
        }
        if (copies.Count == 0)
            return null;
        var ring = new CursorKeyRing(copies);
        return ring.keys.Select(static k => Convert.ToHexString(k.Id)).Distinct(StringComparer.Ordinal).Count() == ring.keys.Length ? ring : null;
    }

    /// <summary>How many MACs this ring has computed; a test seam that proves a refusal came before the signature.</summary>
    internal long MacComputations => Interlocked.Read(ref macComputations);

    /// <summary>The key id of the signing key.</summary>
    internal ReadOnlySpan<byte> SigningId => keys[0].Id;

    /// <summary>Signs <paramref name="data"/> with the first key.</summary>
    internal byte[] Sign(ReadOnlySpan<byte> data) => Mac(keys[0].Mac, data);

    /// <summary>The fingerprint key of the first key.</summary>
    internal byte[] SigningFingerprintKey => keys[0].Fingerprint;

    /// <summary>Whether <paramref name="mac"/> is the signature of <paramref name="data"/> by the key with id <paramref name="id"/>; false for an unknown id, after the same work.</summary>
    internal bool TryVerify(ReadOnlySpan<byte> id, ReadOnlySpan<byte> data, ReadOnlySpan<byte> mac, out byte[]? fingerprintKey, out bool known)
    {
        fingerprintKey = null;
        var found = Find(id);
        known = found is not null;
        if (found is null)
        {
            // The same work as for a known key, then the answer: Expired.
            _ = FixedTimeEquals(Mac(DummyKey, data), mac);
            return false;
        }
        fingerprintKey = found.Fingerprint;
        return FixedTimeEquals(Mac(found.Mac, data), mac);
    }

    /// <summary>The fingerprint of <paramref name="canonical"/> under the fingerprint key of <paramref name="fingerprintKey"/>: 16 bytes.</summary>
    internal static byte[] Fingerprint(byte[] fingerprintKey, ReadOnlySpan<byte> canonical) => HMACSHA256.HashData(fingerprintKey, canonical)[..16];

    internal static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) => CryptographicOperations.FixedTimeEquals(left, right);

    private Derived? Find(ReadOnlySpan<byte> id)
    {
        Derived? match = null;
        foreach (var key in keys)
            if (id.SequenceEqual(key.Id)) // a key id is public (it is in the cursor): no secret depends on this comparison
                match = key;
        return match;
    }

    private byte[] Mac(byte[] key, ReadOnlySpan<byte> data)
    {
        Interlocked.Increment(ref macComputations);
        return HMACSHA256.HashData(key, data);
    }

    public bool Equals(CursorKeyRing? other) =>
        other is not null && (ReferenceEquals(this, other) || (keys.Length == other.keys.Length && keys.Zip(other.keys).All(static p => p.First.Id.AsSpan().SequenceEqual(p.Second.Id))));

    public override bool Equals(object? obj) => Equals(obj as CursorKeyRing);

    public override int GetHashCode() => keys.Length == 0 ? 0 : BitConverter.ToInt32(keys[0].Id, 0);

    // Never the keys, ids or sizes.
    public override string ToString() => nameof(CursorKeyRing);

    private sealed class Derived
    {
        private static readonly byte[] IdLabel = Encoding.ASCII.GetBytes("Frelis.SPO.Cursor.KeyId.v1");
        private static readonly byte[] MacLabel = Encoding.ASCII.GetBytes("Frelis.SPO.Cursor.Mac.v1");
        private static readonly byte[] FingerprintLabel = Encoding.ASCII.GetBytes("Frelis.SPO.Cursor.Fingerprint.v1");

        public Derived(byte[] secret)
        {
            Id = SHA256.HashData([.. IdLabel, .. secret])[..KeyIdBytes];
            Mac = HMACSHA256.HashData(secret, MacLabel);
            Fingerprint = HMACSHA256.HashData(secret, FingerprintLabel);
        }

        public byte[] Id { get; }

        public byte[] Mac { get; }

        public byte[] Fingerprint { get; }
    }
}
