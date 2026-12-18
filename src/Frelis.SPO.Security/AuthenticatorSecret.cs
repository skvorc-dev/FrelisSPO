using System.Security.Cryptography;

namespace Frelis.SPO.Security;

internal static class AuthenticatorSecret
{
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int HeaderLength = NonceLength + TagLength;

    internal static byte[] Encrypt(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> key, Guid tenant, Guid user, Guid enrollment)
    {
        var encrypted = new byte[HeaderLength + secret.Length];
        var nonce = encrypted.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        Span<byte> associated = stackalloc byte[48];
        WriteScope(associated, tenant, user, enrollment);
        using var cipher = new AesGcm(key, TagLength);
        cipher.Encrypt(nonce, secret, encrypted.AsSpan(HeaderLength), encrypted.AsSpan(NonceLength, TagLength), associated);
        return encrypted;
    }

    internal static bool TryDecrypt(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> key, Guid tenant, Guid user, Guid enrollment, Span<byte> secret)
    {
        if (encrypted.Length != HeaderLength + Totp.SecretLength || secret.Length != Totp.SecretLength)
            return false;
        Span<byte> associated = stackalloc byte[48];
        WriteScope(associated, tenant, user, enrollment);
        using var cipher = new AesGcm(key, TagLength);
        try
        {
            cipher.Decrypt(encrypted[..NonceLength], encrypted[HeaderLength..], encrypted.Slice(NonceLength, TagLength), secret, associated);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(secret);
            return false;
        }
    }

    internal static string Base32(ReadOnlySpan<byte> secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        Span<char> output = stackalloc char[(secret.Length * 8 + 4) / 5];
        var accumulator = 0;
        var available = 0;
        var written = 0;
        foreach (var value in secret)
        {
            accumulator = (accumulator << 8) | value;
            available += 8;
            while (available >= 5)
            {
                available -= 5;
                output[written++] = alphabet[(accumulator >> available) & 31];
            }
        }
        if (available > 0)
            output[written] = alphabet[(accumulator << (5 - available)) & 31];
        var formatted = new string(output);
        output.Clear();
        return formatted;
    }

    private static void WriteScope(Span<byte> associated, Guid tenant, Guid user, Guid enrollment)
    {
        tenant.TryWriteBytes(associated);
        user.TryWriteBytes(associated[16..]);
        enrollment.TryWriteBytes(associated[32..]);
    }
}
