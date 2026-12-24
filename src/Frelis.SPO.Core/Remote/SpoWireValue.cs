using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>One value on the middle-tier wire, in the forms of the values table (D-164; remote-access design, "Values on the wire").</summary>
/// <remarks>
/// <para>A value made on this side holds the CLR value and is written by its runtime type. A value read from JSON holds the raw
/// <see cref="JsonElement"/> until the reader knows the slot it belongs to: JSON alone cannot tell a <c>long</c> from a <c>decimal</c>
/// string, so <see cref="ToClr(SpoWireType)"/> decodes with the type from metadata and refuses any other form (fail closed).</para>
/// <para>JSON <c>null</c> is a value. "Not granted" and "unchanged" are not values: they are the absence of the field from a row.</para>
/// </remarks>
[JsonConverter(typeof(SpoWireValueConverter))]
internal readonly struct SpoWireValue
{
    internal const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK";
    internal const string DateTimeOffsetFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz";
    internal const string DateTimeOffsetUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";
    internal const string DateOnlyFormat = "yyyy-MM-dd";
    internal const string TimeOnlyFormat = "HH:mm:ss.FFFFFFF";

    private const string PendingKeyPrefix = "pending:";

    private readonly object? raw;

    private SpoWireValue(object? raw) => this.raw = raw;

    /// <summary>The <c>null</c> value.</summary>
    public static SpoWireValue Null => default;

    /// <summary>True for JSON <c>null</c> (read) or a CLR <c>null</c> (made here).</summary>
    public bool IsNull => raw is null || raw is JsonElement { ValueKind: JsonValueKind.Null };

    /// <summary>A value made from a CLR value; its form is checked when it is written.</summary>
    public static SpoWireValue From(object? value) => new(value is JsonElement { ValueKind: JsonValueKind.Null } ? null : value);

    internal static SpoWireValue FromPendingKey(int index) => From(PendingKeyPrefix + index.ToString(CultureInfo.InvariantCulture));

    // Only numeric generated-key slots in a change set interpret this prefix. Normal decoding still reads a scalar of the slot type.
    internal int? PendingKeyIndex()
    {
        var value = raw is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : raw as string;
        return value is not null && value.StartsWith(PendingKeyPrefix, StringComparison.Ordinal)
            && int.TryParse(value.AsSpan(PendingKeyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index : null;
    }

    internal static SpoWireValue FromJson(JsonElement element) => new(element.ValueKind == JsonValueKind.Null ? null : element);

    /// <summary>The CLR value of a property's slot.</summary>
    /// <exception cref="SpoWireException">The value does not have the property type's form, or is <c>null</c> for a property that cannot be null (SPO1200); the message names the field.</exception>
    public object? ToClr(PropertyMetadata property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Decode(SpoWireType.Of(property), property.Number);
    }

    /// <summary>The CLR value for a wire type.</summary>
    /// <exception cref="SpoWireException">The value does not have the type's form, or is <c>null</c> where the type cannot be null (SPO1200).</exception>
    public object? ToClr(SpoWireType type) => Decode(type, null);

    private object? Decode(SpoWireType type, int? field)
    {
        if (IsNull)
            return type.IsNullable ? null : throw Invalid(type, field);
        if (raw is not JsonElement element)
            return LocalMatches(type) ? raw : throw Invalid(type, field);
        var value = Parse(element, type.Kind) ?? throw Invalid(type, field);
        return type.EnumType is null ? value : Enum.ToObject(type.EnumType, value);
    }

    // A value made on this side (in-process use and tests) is checked against the type rather than trusted.
    private bool LocalMatches(SpoWireType type)
    {
        var actual = raw!.GetType();
        if (type.EnumType is not null)
            return actual == type.EnumType;
        return SpoWireType.TryKindOf(actual, null, out var kind, out var enumType) && enumType is null && kind == type.Kind;
    }

    private static object? Parse(JsonElement e, SpoWireKind kind)
    {
        var invariant = CultureInfo.InvariantCulture;
        switch (kind)
        {
            case SpoWireKind.Boolean:
                return e.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
            case SpoWireKind.Byte:
                return e.ValueKind == JsonValueKind.Number && e.TryGetByte(out var u8) ? u8 : null;
            case SpoWireKind.SByte:
                return e.ValueKind == JsonValueKind.Number && e.TryGetSByte(out var i8) ? i8 : null;
            case SpoWireKind.Int16:
                return e.ValueKind == JsonValueKind.Number && e.TryGetInt16(out var i16) ? i16 : null;
            case SpoWireKind.UInt16:
                return e.ValueKind == JsonValueKind.Number && e.TryGetUInt16(out var u16) ? u16 : null;
            case SpoWireKind.Int32:
                return e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i32) ? i32 : null;
            case SpoWireKind.UInt32:
                return e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out var u32) ? u32 : null;
            case SpoWireKind.Int64:
                return e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), NumberStyles.AllowLeadingSign, invariant, out var i64) ? i64 : null;
            case SpoWireKind.UInt64:
                return e.ValueKind == JsonValueKind.String && ulong.TryParse(e.GetString(), NumberStyles.None, invariant, out var u64) ? u64 : null;
            case SpoWireKind.Decimal:
                return e.ValueKind == JsonValueKind.String
                    && decimal.TryParse(e.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, invariant, out var m) ? m : null;
            case SpoWireKind.Single:
                return e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out var f) && float.IsFinite(f) ? f
                    : e.ValueKind == JsonValueKind.String ? NonFinite(e.GetString()) is { } nf ? (float)nf : null : null;
            case SpoWireKind.Double:
                return e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) && double.IsFinite(d) ? d
                    : e.ValueKind == JsonValueKind.String ? NonFinite(e.GetString()) : null;
            case SpoWireKind.Char:
                return e.ValueKind == JsonValueKind.String && Text(e) is { Length: 1 } c ? c[0] : null;
            case SpoWireKind.String:
                return e.ValueKind == JsonValueKind.String ? Text(e) : null;
            case SpoWireKind.Guid:
                return e.ValueKind == JsonValueKind.String && Guid.TryParseExact(e.GetString(), "D", out var g) ? g : null;
            case SpoWireKind.DateTime:
                return e.ValueKind == JsonValueKind.String
                    && DateTime.TryParseExact(e.GetString(), DateTimeFormat, invariant, DateTimeStyles.RoundtripKind, out var dt) ? dt : null;
            case SpoWireKind.DateTimeOffset:
                return e.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParseExact(e.GetString(), [DateTimeOffsetFormat, DateTimeOffsetUtcFormat], invariant, DateTimeStyles.AssumeUniversal, out var dto)
                    ? dto : null;
            case SpoWireKind.DateOnly:
                return e.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(e.GetString(), DateOnlyFormat, invariant, DateTimeStyles.None, out var date) ? date : null;
            case SpoWireKind.TimeOnly:
                return e.ValueKind == JsonValueKind.String && TimeOnly.TryParseExact(e.GetString(), TimeOnlyFormat, invariant, DateTimeStyles.None, out var time) ? time : null;
            case SpoWireKind.TimeSpan:
                return e.ValueKind == JsonValueKind.String && TimeSpan.TryParseExact(e.GetString(), "c", invariant, out var span) ? span : null;
            case SpoWireKind.Binary:
                return e.ValueKind == JsonValueKind.String && e.TryGetBytesFromBase64(out var bytes) ? bytes : null;
            default:
                return null;
        }
    }

    // A stored text that is not Unicode (another program's) is read back as it is, never changed and never refused: the writer of
    // System.Text.Json would put U+FFFD in its place, so each surrogate is escaped here. A server refuses such a text in a request (SPO1317).
    private static void WriteText(Utf8JsonWriter writer, string text)
    {
        if (!Data.UnicodeText.HasLoneSurrogate(text))
        {
            writer.WriteStringValue(text);
            return;
        }
        var json = new System.Text.StringBuilder(text.Length + 16).Append('"');
        foreach (var c in text)
        {
            if (c is '"' or '\\' || char.IsControl(c) || char.IsSurrogate(c))
                json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else
                json.Append(c);
        }
        writer.WriteRawValue(json.Append('"').ToString(), skipInputValidation: true);
    }

    private static string? Text(JsonElement element)
    {
        try
        {
            return element.GetString();
        }
        catch (InvalidOperationException)
        {
            return Unescape(element.GetRawText());
        }
    }

    // The JSON string, quotes included, that the reader has accepted and cannot turn into Unicode.
    private static string Unescape(string json)
    {
        var text = new System.Text.StringBuilder(json.Length);
        for (var i = 1; i < json.Length - 1; i++)
        {
            if (json[i] != '\\')
            {
                text.Append(json[i]);
                continue;
            }
            var escaped = json[++i];
            if (escaped == 'u')
            {
                text.Append((char)int.Parse(json.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 4;
            }
            else
            {
                text.Append(escaped switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => escaped });
            }
        }
        return text.ToString();
    }

    private static double? NonFinite(string? text) => text switch
    {
        "NaN" => double.NaN,
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        _ => null,
    };

    /// <summary>Writes the value in its wire form.</summary>
    /// <exception cref="SpoWireException">The CLR type has no wire form (SPO1200).</exception>
    internal void WriteTo(Utf8JsonWriter writer)
    {
        var invariant = CultureInfo.InvariantCulture;
        switch (raw)
        {
            case null:
                writer.WriteNullValue();
                return;
            case JsonElement element:
                element.WriteTo(writer);
                return;
            case Enum value:
                WriteEnum(writer, value);
                return;
            case bool b: writer.WriteBooleanValue(b); return;
            case byte u8: writer.WriteNumberValue(u8); return;
            case sbyte i8: writer.WriteNumberValue(i8); return;
            case short i16: writer.WriteNumberValue(i16); return;
            case ushort u16: writer.WriteNumberValue(u16); return;
            case int i32: writer.WriteNumberValue(i32); return;
            case uint u32: writer.WriteNumberValue(u32); return;
            case long i64: writer.WriteStringValue(i64.ToString(invariant)); return;
            case ulong u64: writer.WriteStringValue(u64.ToString(invariant)); return;
            case decimal m: writer.WriteStringValue(m.ToString(invariant)); return;
            case float f:
                if (float.IsFinite(f)) writer.WriteNumberValue(f); else writer.WriteStringValue(NonFiniteText(f));
                return;
            case double d:
                if (double.IsFinite(d)) writer.WriteNumberValue(d); else writer.WriteStringValue(NonFiniteText(d));
                return;
            case char c: WriteText(writer, c.ToString()); return;
            case string s: WriteText(writer, s); return;
            case Guid g: writer.WriteStringValue(g.ToString("D")); return;
            case DateTime dt: writer.WriteStringValue(dt.ToString("O", invariant)); return;
            case DateTimeOffset dto: writer.WriteStringValue(dto.ToString("O", invariant)); return;
            case DateOnly date: writer.WriteStringValue(date.ToString(DateOnlyFormat, invariant)); return;
            case TimeOnly time: writer.WriteStringValue(time.ToString(TimeOnlyFormat, invariant)); return;
            case TimeSpan span: writer.WriteStringValue(span.ToString("c", invariant)); return;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); return;
            default:
                throw new SpoWireException(WireMessages.WireValueUnsupported(raw.GetType().Name));
        }
    }

    private static void WriteEnum(Utf8JsonWriter writer, Enum value)
    {
        // An enum travels as its underlying value, in that type's form (a long or ulong underlying type as a string).
        switch (Type.GetTypeCode(Enum.GetUnderlyingType(value.GetType())))
        {
            case TypeCode.Int64:
                writer.WriteStringValue(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                break;
            case TypeCode.UInt64:
                writer.WriteStringValue(Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                break;
            case TypeCode.UInt32:
                writer.WriteNumberValue(Convert.ToUInt32(value, CultureInfo.InvariantCulture));
                break;
            default:
                writer.WriteNumberValue(Convert.ToInt32(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static string NonFiniteText(double value) => double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity";

    private static string KindName(SpoWireType type) => type.EnumType?.Name ?? type.Kind.ToString();

    private static SpoWireException Invalid(SpoWireType type, int? field) =>
        new(field is { } number ? WireMessages.WireFieldValueInvalid(KindName(type), number) : WireMessages.WireValueInvalid(KindName(type)));
}
