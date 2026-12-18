using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Frelis.SPO.Security;

// RFC 4226 dynamic truncation and the RFC 6238 time counter. Only the six-digit SHA-1 profile is accepted.
internal static class Totp
{
    internal const int SecretLength = 20;
    private const int StepSeconds = 30;
    private const int Digits = 6;
    private const int Modulus = 1_000_000;

    internal static long StepAt(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    internal static int CodeAt(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[sizeof(long)];
        Span<byte> digest = stackalloc byte[SecretLength];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        try
        {
#pragma warning disable CA5350 // The interoperable RFC 6238 authenticator profile uses HMAC-SHA-1.
            HMACSHA1.HashData(secret, counter, digest);
#pragma warning restore CA5350
            var offset = digest[^1] & 15;
            var truncated = BinaryPrimitives.ReadInt32BigEndian(digest.Slice(offset, sizeof(int))) & int.MaxValue;
            return truncated % Modulus;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    internal static bool TryAccept(ReadOnlySpan<byte> secret, string? code, DateTimeOffset now, long? previouslyAccepted, out long accepted)
    {
        accepted = -1;
        if (secret.Length != SecretLength || code is null || code.Length != Digits || now.ToUnixTimeSeconds() < 0)
            return false;
        var numeric = 0;
        foreach (var character in code)
        {
            if (!char.IsAsciiDigit(character))
                return false;
            numeric = numeric * 10 + character - '0';
        }

        Span<byte> supplied = stackalloc byte[sizeof(int)];
        Span<byte> expected = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(supplied, numeric);
        try
        {
            var step = StepAt(now);
            for (var candidate = Math.Max(0, step - 1); candidate <= step + 1; candidate++)
            {
                BinaryPrimitives.WriteInt32BigEndian(expected, CodeAt(secret, candidate));
                if (CryptographicOperations.FixedTimeEquals(expected, supplied) && candidate > (previouslyAccepted ?? -1))
                    accepted = candidate;
            }
            return accepted >= 0;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(supplied);
            CryptographicOperations.ZeroMemory(expected);
        }
    }
}
