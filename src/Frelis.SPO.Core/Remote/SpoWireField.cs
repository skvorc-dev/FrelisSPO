using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>One field of a row or change entry: its field number from metadata and its value, written as <c>[number, value]</c> (D-164).</summary>
/// <remarks>A field that is not granted for read, or unchanged in an update, is absent from the list; a present field with JSON <c>null</c> is null.</remarks>
[JsonConverter(typeof(SpoWireFieldConverter))]
internal readonly record struct SpoWireField(int Number, SpoWireValue Value);

/// <summary>Reads and writes <see cref="SpoWireField"/> as a two-element array; any other shape, a field number below 1 or an object or array as the value is refused.</summary>
internal sealed class SpoWireFieldConverter : JsonConverter<SpoWireField>
{
    public override SpoWireField Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray || !reader.Read()
            || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var number) || number < 1 || !reader.Read())
            throw new JsonException();
        var value = SpoWireValueConverter.ReadScalar(ref reader);
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray)
            throw new JsonException();
        return new SpoWireField(number, value);
    }

    public override void Write(Utf8JsonWriter writer, SpoWireField value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartArray();
        writer.WriteNumberValue(value.Number);
        value.Value.WriteTo(writer);
        writer.WriteEndArray();
    }
}
