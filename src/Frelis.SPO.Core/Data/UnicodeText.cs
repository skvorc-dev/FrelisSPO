using System.Text.Json;

namespace Frelis.SPO.Core.Data;

/// <summary>A surrogate without its pair has no UTF-8 form: a database or a wire would silently store another character in its place.</summary>
internal static class UnicodeText
{
    public static bool HasLoneSurrogate(string text)
    {
        // Almost no text holds a surrogate: the vectorized search ends the check there.
        var at = text.AsSpan().IndexOfAnyInRange('\ud800', '\udfff');
        if (at < 0)
            return false;
        for (; at < text.Length; at++)
        {
            if (char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
                at++;
            else if (char.IsSurrogate(text[at]))
                return true;
        }
        return false;
    }

    // One rule for every provider and every way in (SPO1317): no database and no wire is asked to carry a lone surrogate.
    public static void Refuse(object? value, string table, string column)
    {
        if (value is string text ? HasLoneSurrogate(text) : value is char one && char.IsSurrogate(one))
            throw SpoValueException.TextNotUnicode(table, column);
    }

    /// <summary>Whether a string of the JSON text cannot be read as Unicode: an escaped or an encoded surrogate without its pair.</summary>
    public static bool HasLoneSurrogateInJson(ReadOnlySpan<byte> json)
    {
        // Only a text that escapes a surrogate, or holds a byte that can begin an encoded one, is read token by token.
        if (!MayHoldSurrogate(json))
            return false;
        var reader = new Utf8JsonReader(json);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
                    _ = reader.GetString();
            }
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (JsonException)
        {
            return false; // the reader of the message answers for a text that is not JSON
        }
        return false;
    }

    private static bool MayHoldSurrogate(ReadOnlySpan<byte> json)
    {
        for (var rest = json; rest.IndexOf("\\u"u8) is var at and >= 0; rest = rest[(at + 2)..])
            if (at + 3 < rest.Length && (rest[at + 2] | 0x20) == 'd' && (rest[at + 3] is (byte)'8' or (byte)'9' || (rest[at + 3] | 0x20) is >= 'a' and <= 'f'))
                return true;
        for (var rest = json; rest.IndexOf((byte)0xED) is var at and >= 0; rest = rest[(at + 1)..])
            if (at + 1 < rest.Length && rest[at + 1] >= 0xA0)
                return true;
        return false;
    }
}
