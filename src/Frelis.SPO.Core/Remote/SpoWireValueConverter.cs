using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>Reads and writes <see cref="SpoWireValue"/>: a scalar JSON value is kept raw on read and decoded later with its slot type.</summary>
/// <remarks>
/// An object or an array is refused where a value belongs (SPO1200, card P1.F26.19): no slot type has that form, and keeping one raw would hold
/// an arbitrarily nested tree in memory until something decodes it.
/// </remarks>
internal sealed class SpoWireValueConverter : JsonConverter<SpoWireValue>
{
    public override bool HandleNull => true;

    public override SpoWireValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadScalar(ref reader);

    /// <summary>The value at the reader's token; an object or array is a <see cref="JsonException"/>, which the wire reader turns into SPO1200.</summary>
    internal static SpoWireValue ReadScalar(ref Utf8JsonReader reader) =>
        reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray
            ? throw new JsonException()
            : SpoWireValue.FromJson(JsonElement.ParseValue(ref reader));

    public override void Write(Utf8JsonWriter writer, SpoWireValue value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        value.WriteTo(writer);
    }
}
