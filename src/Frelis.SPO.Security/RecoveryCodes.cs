using System.Security.Cryptography;

namespace Frelis.SPO.Security;

internal static class RecoveryCodes
{
    internal const int Count = 10;
    private const int Length = 10;
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    internal static string Generate() => string.Create(Length, 0, static (buffer, _) =>
    {
        for (var index = 0; index < buffer.Length; index++)
            buffer[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
    });

    internal static byte[]? Digest(string? input, ReadOnlySpan<byte> tenantPurposeKey, Guid userId)
    {
        if (input is null || input.Length is < Length or > 64)
            return null;

        Span<byte> normalized = stackalloc byte[Length];
        Span<byte> derived = stackalloc byte[32];
        Span<byte> salt = stackalloc byte[16];
        try
        {
            var count = 0;
            foreach (var character in input)
            {
                if (character == '-')
                    continue;
                var symbol = char.ToUpperInvariant(character);
                if (!char.IsAscii(character) || count == Length || !Alphabet.Contains(symbol, StringComparison.Ordinal))
                    return null;
                normalized[count++] = (byte)symbol;
            }
            if (count != Length)
                return null;

            userId.TryWriteBytes(salt);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, tenantPurposeKey, derived, salt, "Frelis SPO recovery codes v1"u8);
            return HMACSHA256.HashData(derived, normalized);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(normalized);
            CryptographicOperations.ZeroMemory(derived);
        }
    }
}
