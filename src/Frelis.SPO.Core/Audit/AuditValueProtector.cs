using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Encrypts protected and masked audit values (AES-256-GCM with HKDF-SHA256 per-value key derivation)
/// and computes keyed HMAC-SHA256 digests for large binary fields (D-92, D-93, card P1.F15.4).
/// </summary>
internal static class AuditValueProtector
{
    // Fixed input of the key derivation, never stored: with other text every existing seal and protected audit value would fail its check.
    private static readonly byte[] AuditKeyInfo = "frankenspo:audit:key:v1"u8.ToArray();
    private static readonly byte[] AuditSealKeyInfo = "frankenspo:audit:seal:v1"u8.ToArray();
    private static readonly byte[] AuditValueInfoPrefix = "frankenspo:audit:val:v1:"u8.ToArray();

    /// <summary>
    /// Derives a 32-byte audit purpose key from a base key (e.g. tenant privacy key) using HKDF-SHA256.
    /// The caller must zero the returned buffer after use.
    /// </summary>
    internal static byte[] DeriveAuditKey(ReadOnlySpan<byte> baseKey)
    {
        var derived = new byte[ValueCodec.KeyLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, baseKey, derived, ReadOnlySpan<byte>.Empty, AuditKeyInfo);
        return derived;
    }

    /// <summary>
    /// Derives a 32-byte sealing HMAC key from a base key (tenant privacy key) using HKDF-SHA256 (D-92, card P1.F15.13).
    /// The caller must zero the returned buffer after use.
    /// </summary>
    internal static byte[] DeriveSealingKey(ReadOnlySpan<byte> baseKey)
    {
        var derived = new byte[ValueCodec.KeyLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, baseKey, derived, ReadOnlySpan<byte>.Empty, AuditSealKeyInfo);
        return derived;
    }

    /// <summary>
    /// Encrypts <paramref name="plainText"/> with AES-256-GCM under a per-value key derived from <paramref name="key"/>
    /// and bound to <paramref name="boundData"/>, returning Base64 ciphertext with <see cref="CipherHeader"/>.
    /// </summary>
    internal static string? EncryptText(string? plainText, Guid keyId, ReadOnlySpan<byte> key, ReadOnlySpan<byte> boundData)
    {
        if (plainText is null)
            return null;
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        Span<byte> valueKey = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            var aad = BuildAad(boundData);
            var stored = new byte[CipherHeader.Length + plainBytes.Length + CipherHeader.TagLength];
            CipherHeader.Write(stored, keyId, out var salt, out var nonce);
            RandomNumberGenerator.Fill(salt);
            RandomNumberGenerator.Fill(nonce);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key, valueKey, salt, aad);
            using var cipher = new AesGcm(valueKey, CipherHeader.TagLength);
            cipher.Encrypt(nonce, plainBytes, stored.AsSpan(CipherHeader.Length, plainBytes.Length),
                stored.AsSpan(CipherHeader.Length + plainBytes.Length), aad);
            return Convert.ToBase64String(stored);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(valueKey);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>The key a ciphertext of <see cref="EncryptText"/> was written with.</summary>
    internal static Guid KeyIdOf(string ciphertextBase64) =>
        CipherHeader.TryReadKeyId(Convert.FromBase64String(ciphertextBase64), out var keyId)
            ? keyId
            : throw new CryptographicException("Audit value ciphertext has no key id.");

    /// <summary>
    /// Decrypts a Base64 ciphertext produced by <see cref="EncryptText"/> using <paramref name="key"/> and <paramref name="boundData"/>.
    /// </summary>
    internal static string DecryptText(string ciphertextBase64, Guid keyId, ReadOnlySpan<byte> key, ReadOnlySpan<byte> boundData)
    {
        var stored = Convert.FromBase64String(ciphertextBase64);
        if (!CipherHeader.TryReadKeyId(stored, out var storedKeyId) || storedKeyId != keyId)
            throw new CryptographicException("Audit value ciphertext key id does not match.");
        var plainLength = stored.Length - CipherHeader.Length - CipherHeader.TagLength;
        if (plainLength < 0)
            throw new CryptographicException("Audit value ciphertext is truncated.");
        var plainBytes = new byte[plainLength];
        Span<byte> valueKey = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            var aad = BuildAad(boundData);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key, valueKey, CipherHeader.Salt(stored), aad);
            using var cipher = new AesGcm(valueKey, CipherHeader.TagLength);
            cipher.Decrypt(CipherHeader.Nonce(stored), stored.AsSpan(CipherHeader.Length, plainLength),
                stored.AsSpan(CipherHeader.Length + plainLength), plainBytes, aad);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(valueKey);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Computes lowercase hex HMAC-SHA256 of <paramref name="bytes"/> under <paramref name="auditKey"/>.</summary>
    internal static string? ComputeHmacHex(byte[]? bytes, ReadOnlySpan<byte> auditKey)
    {
        if (bytes is null)
            return null;
        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(auditKey, bytes, mac);
        return Convert.ToHexStringLower(mac);
    }

    /// <summary>Builds bound data for an audit value row (same domain fields as <see cref="BoundData"/>).</summary>
    internal static byte[] BuildBoundData(Guid tenantId, Guid companyId, EntityId entityId, int fieldNumber, object rowKey) =>
        BoundData.Create(tenantId, companyId, entityId, fieldNumber, rowKey);

    private static byte[] BuildAad(ReadOnlySpan<byte> boundData)
    {
        var aad = new byte[AuditValueInfoPrefix.Length + boundData.Length];
        AuditValueInfoPrefix.CopyTo(aad, 0);
        boundData.CopyTo(aad.AsSpan(AuditValueInfoPrefix.Length));
        return aad;
    }
}
