using System.Text;
using System.Text.Json;

namespace Frelis.SPO.Core.Sql;

/// <summary>A list of values of one column carried by one parameter that holds them as a JSON array (card P1.F5e.10b, D-191).</summary>
/// <param name="Json">The array, written by the serializer: every value is data in it.</param>
/// <param name="Predicate">Renders "the column equals one element of the array" from the quoted column and the parameter's marker.</param>
internal sealed record JsonKeyList(string Json, Func<string, string, string> Predicate)
{
    /// <summary>
    /// The values as one JSON array, or null when <paramref name="write"/> cannot carry one of them exactly; nothing is ever converted lossily.
    /// </summary>
    /// <param name="values">The stored values.</param>
    /// <param name="write">Writes one value, or returns false.</param>
    public static string? Write(IReadOnlyList<object> values, Func<Utf8JsonWriter, object, bool> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var value in values)
                if (!write(writer, value))
                    return null;
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, checked((int)stream.Length));
    }

    /// <summary>Writes a text, unless it holds half of a surrogate pair: JSON would replace it with another character.</summary>
    public static bool Text(Utf8JsonWriter writer, string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
                continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                return false;
            i++;
        }
        writer.WriteStringValue(text);
        return true;
    }
}
