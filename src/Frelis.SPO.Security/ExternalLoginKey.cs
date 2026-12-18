using System.Security.Cryptography;
using System.Text;

namespace Frelis.SPO.Security;

internal static class ExternalLoginKey
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Hash the exact pair into a fixed-length key with identical comparison on each provider. SQL Server pads
    // strings for equality, even with its binary collation, so a unique index on the raw pair is insufficient.
    internal static bool TryCreate(string? provider, string? subjectId, out string key)
    {
        key = "";
        if (provider is null || provider.Length is < 1 or > 128 || subjectId is null || subjectId.Length is < 1 or > 256)
            return false;
        foreach (var character in provider)
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
                return false;
        foreach (var character in subjectId)
            if (char.IsControl(character))
                return false;

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(string.Concat(provider, ":", subjectId));
        }
        catch (EncoderFallbackException)
        {
            return false;
        }

        try
        {
            key = Convert.ToHexString(SHA256.HashData(bytes));
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
