using System.Globalization;

namespace Frelis.SPO.Security.Passwords;

internal static class PhcString
{
    internal const int SaltLength = 16;
    internal const int TagLength = 32;
    private const int SaltTextLength = 22;
    private const int TagTextLength = 43;
    private const string Prefix = "$argon2id$v=19$m=";
    private const string TagSeparator = ",p=1$";

    internal static string Write(int memoryKiB, int passes, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> tag) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}{memoryKiB},t={passes}{TagSeparator}{Convert.ToBase64String(salt).TrimEnd('=')}${Convert.ToBase64String(tag).TrimEnd('=')}");

    internal static bool TryRead(ReadOnlySpan<char> text, PasswordHashSettings settings, Span<byte> salt, Span<byte> tag,
        out int memoryKiB, out int passes)
    {
        memoryKiB = 0;
        passes = 0;
        if (text.Length > 120 || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var parameters = text[Prefix.Length..];
        var passSeparator = parameters.IndexOf(",t=", StringComparison.Ordinal);
        if (passSeparator < 1 || !ReadPositive(parameters[..passSeparator], PasswordHashSettings.MinimumAcceptedMemoryKiB, settings.MaximumMemoryKiB, out memoryKiB))
            return false;

        parameters = parameters[(passSeparator + 3)..];
        var hashSeparator = parameters.IndexOf(TagSeparator, StringComparison.Ordinal);
        if (hashSeparator < 1 || !ReadPositive(parameters[..hashSeparator], PasswordHashSettings.MinimumAcceptedPasses, settings.MaximumPasses, out passes))
            return false;

        var payload = parameters[(hashSeparator + TagSeparator.Length)..];
        if (payload.Length != SaltTextLength + 1 + TagTextLength || payload[SaltTextLength] != '$')
            return false;

        return Decode(payload[..SaltTextLength], salt) && Decode(payload[(SaltTextLength + 1)..], tag);
    }

    private static bool ReadPositive(ReadOnlySpan<char> text, int min, int max, out int value)
    {
        value = 0;
        return text.Length > 0 && text[0] != '0' && text.IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max;
    }

    private static bool Decode(ReadOnlySpan<char> text, Span<byte> bytes)
    {
        Span<char> padded = stackalloc char[44];
        var encodedLength = ((text.Length + 3) / 4) * 4;
        text.CopyTo(padded);
        padded[text.Length..encodedLength].Fill('=');
        Span<char> canonical = stackalloc char[44];
        try
        {
            // Round-tripping rejects padding in the stored text, whitespace and alternate encodings of the final byte.
            return Convert.TryFromBase64Chars(padded[..encodedLength], bytes, out var written)
                && written == bytes.Length
                && Convert.TryToBase64Chars(bytes, canonical, out var length)
                && length == encodedLength
                && canonical[..text.Length].SequenceEqual(text);
        }
        finally
        {
            padded.Clear();
            canonical.Clear();
        }
    }
}
