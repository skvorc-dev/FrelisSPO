using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Types the values of a text or JSON filter by the field they are compared with (card P1.F18.5): the one place that knows the literal
/// forms, so the text grammar, the JSON form and the <c>?</c> arguments give the same values, and those values are the ones a filter
/// lambda captures (the same tree, so the same SQL).
/// </summary>
/// <remarks>
/// The forms: text in single quotes; numbers in the invariant culture (an overflow is refused); a decimal within its declared precision
/// and scale; a <see cref="DateTime"/> in UTC with <c>Z</c>; <see cref="DateOnly"/> <c>yyyy-MM-dd</c>; <see cref="TimeOnly"/>
/// <c>HH:mm[:ss[.fffffff]]</c>; <see cref="DateTimeOffset"/> with <c>Z</c> or an offset; a <see cref="Guid"/> in the "D" form only; an enum as its exact member name, never a number; <c>true</c>/<c>false</c>. A JSON value
/// may also be a decimal or a 64-bit integer as a string (JavaScript cannot hold every such number) and bytes as Base64.
/// </remarks>
internal static class LiteralTyping
{
    private static readonly string[] UtcFormats = Formats("yyyy'-'MM'-'dd'T'HH':'mm':'ss", "'Z'");
    private static readonly string[] OffsetFormats = [.. Formats("yyyy'-'MM'-'dd'T'HH':'mm':'ss", "'Z'"), .. Formats("yyyy'-'MM'-'dd'T'HH':'mm':'ss", "zzz")];
    private static readonly string[] TimeFormats = ["HH':'mm", .. Formats("HH':'mm':'ss", "")];

    /// <summary>A value from a text-grammar token: a text literal, a number, or the keywords <c>true</c>, <c>false</c> and <c>null</c>.</summary>
    /// <returns>The value in the field's type (see <see cref="Normalize"/>), or null for <c>null</c>.</returns>
    public static object? FromToken(FilterField field, FilterToken token) => token switch
    {
        { Kind: SpoFilterTokenKind.Keyword, Keyword: "null" } => null,
        { Kind: SpoFilterTokenKind.Keyword, Keyword: "true" or "false" } when field.Type == typeof(bool) && !field.IsReference => token.Keyword == "true",
        { Kind: SpoFilterTokenKind.String } => FromText(field, token.Text!, token.Position, SpoFilterTokenKind.String, json: false), // Safe: a string token has text.
        { Kind: SpoFilterTokenKind.Number } => FromNumber(field, token.Text!, token.Position, SpoFilterTokenKind.Number), // Safe: a number token has text.
        _ => throw new SpoFilterSyntaxException(token.Position, token.Kind, SpoFilterSyntaxError.InvalidLiteral),
    };

    /// <summary>A value from text: a text literal, or a JSON string (which also takes a decimal, a 64-bit integer or Base64 bytes).</summary>
    public static object FromText(FilterField field, string text, int position, SpoFilterTokenKind kind, bool json)
    {
        var type = field.Type;
        object? value = null;
        if (type == typeof(string))
            value = text;
        else if (type == typeof(Guid))
            value = Guid.TryParseExact(text, "D", out var guid) ? guid : null;
        else if (type == typeof(DateTime))
            value = DateTime.TryParseExact(text, UtcFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var moment) ? moment : null;
        else if (type == typeof(DateTimeOffset))
            value = DateTimeOffset.TryParseExact(text, OffsetFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) ? stamp : null;
        else if (type == typeof(DateOnly))
            value = DateOnly.TryParseExact(text, "yyyy'-'MM'-'dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        else if (type == typeof(TimeOnly))
            value = TimeOnly.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
        else if (type.IsEnum)
            value = Array.IndexOf(Enum.GetNames(type), text) >= 0 ? Enum.Parse(type, text, ignoreCase: false) : null;
        else if (json && (type == typeof(decimal) || type == typeof(long)) && IsNumber(text))
            return FromNumber(field, text, position, kind);
        else if (json && type == typeof(byte[]))
            value = Base64(text);
        if (value is null)
            throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.InvalidLiteral);
        return Normalize(field, value, position, kind);
    }

    /// <summary>A value from an invariant number (text or JSON), checked against the field's type and size; a mixed whole-number comparison retains an exact decimal until its operator is known.</summary>
    public static object FromNumber(FilterField field, string text, int position, SpoFilterTokenKind kind)
    {
        var type = field.Type;
        var integral = !text.Contains('.') && !text.Contains('e') && !text.Contains('E');
        object? value;
        if (type == typeof(decimal))
        {
            value = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : throw OutOfRange(position, kind);
        }
        else if (type == typeof(double))
        {
            var number = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture); // the lexer and JSON allow only valid forms
            value = double.IsFinite(number) ? number : throw OutOfRange(position, kind);
        }
        else if (type == typeof(int) || type == typeof(long))
        {
            if (integral && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                && (type == typeof(long) || number is >= int.MinValue and <= int.MaxValue))
                value = type == typeof(int) ? (object)(int)number : number;
            else if (!field.IsReference)
                value = ExactDecimal(text, field);
            else if (!integral)
                throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.InvalidLiteral);
            else
                throw OutOfRange(position, kind);
        }
        else
        {
            throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.InvalidLiteral);
        }
        return Normalize(field, value, position, kind);
    }

    /// <summary>A <c>?</c> argument: normally the field's type (or a reference key/target). A numeric argument for a whole-number field is normalized by the comparison or membership builder.</summary>
    public static object? FromArgument(FilterField field, object? argument, int position)
    {
        if (argument is null)
            return null;
        if (field.IsReference && argument is SPOLiteObject target && field.Property?.PropertyType.IsInstanceOfType(target) == true)
            argument = target.SpoKeyObject;
        if (argument is null || (argument.GetType() != field.Type
            && (field.IsReference || !NumericComparisons.NeedsRewrite(field.Type, argument))))
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Placeholder, SpoFilterSyntaxError.ArgumentType);
        // A time of unknown zone has no UTC value: refused, as a lambda refuses it (local times are converted, as there).
        if (argument is DateTime { Kind: DateTimeKind.Unspecified })
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Placeholder, SpoFilterSyntaxError.ArgumentType);
        return Normalize(field, argument, position, SpoFilterTokenKind.Placeholder);
    }

    /// <summary>
    /// The value as a filter lambda captures it: an enum as C# promotes it for a comparison (its underlying value, as <see cref="int"/>
    /// when the underlying type is narrower), a <see cref="DateTime"/> in UTC, bytes copied; a decimal checked against the declared
    /// precision and scale.
    /// </summary>
    private static object Normalize(FilterField field, object value, int position, SpoFilterTokenKind kind)
    {
        if (value is decimal number && field.Precision is { } size && !DecimalStorage.Fits(number, size.Precision, size.Scale))
            throw OutOfRange(position, kind);
        return Promoted(value) switch
        {
            DateTime moment => moment.ToUniversalTime(), // UTC stays as it is; local is converted (FilterValues.Time)
            byte[] bytes => bytes.Clone(),
            var promoted => promoted,
        };
    }

    /// <summary>An enum as C# promotes it for a comparison, and a narrow whole number as an <see cref="int"/>; any other value as it is.</summary>
    internal static object Promoted(object value)
    {
        if (value is Enum)
            value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
        return value is byte or sbyte or short or ushort ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : value;
    }

    // Text may describe more significant digits or a smaller nonzero value than Decimal can store. Do not let TryParse round either.
    private static decimal ExactDecimal(string text, FilterField field)
    {
        var span = text.AsSpan();
        var exponentAt = span.IndexOfAny('e', 'E');
        var exponent = 0;
        if (exponentAt >= 0)
        {
            if (!int.TryParse(span[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                throw SpoQueryNotSupportedException.ForColumn(field.Name, field.Type.Name);
            span = span[..exponentAt];
        }
        var point = span.IndexOf('.');
        var fractionDigits = point < 0 ? 0 : span.Length - point - 1;
        var digits = 0;
        var trailingZeroes = 0;
        foreach (var character in span)
        {
            if (!char.IsAsciiDigit(character) || (digits == 0 && character == '0'))
                continue;
            digits++;
            trailingZeroes = character == '0' ? trailingZeroes + 1 : 0;
        }
        var significantDigits = digits - trailingZeroes;
        var scale = (long)fractionDigits - exponent - trailingZeroes;
        if (significantDigits > 29 || (significantDigits != 0 && (scale > 28 || significantDigits - scale > 29))
            || !decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw SpoQueryNotSupportedException.ForColumn(field.Name, field.Type.Name);
        if (significantDigits == 0)
            return value;

        // Compare the normalized decimal coefficient and scale to the literal, including the 29-digit decimal boundary.
        UInt128 literal = 0;
        var read = 0;
        foreach (var character in span)
        {
            if (!char.IsAsciiDigit(character) || (read == 0 && character == '0'))
                continue;
            literal = literal * 10 + (uint)(character - '0');
            if (++read == significantDigits)
                break;
        }
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var parsed = ((UInt128)(uint)bits[2] << 64) | ((UInt128)(uint)bits[1] << 32) | (uint)bits[0];
        var parsedScale = (bits[3] >> 16) & 0xFF;
        while (parsed != 0 && parsed % 10 == 0)
        {
            parsed /= 10;
            parsedScale--;
        }
        if (parsed != literal || parsedScale != scale)
            throw SpoQueryNotSupportedException.ForColumn(field.Name, field.Type.Name);
        return value;
    }

    // The invariant number form the lexer accepts: -?digits(.digits)?([eE][+-]?digits)?
    internal static bool IsNumber(string text)
    {
        var i = 0;
        if (i < text.Length && text[i] == '-')
            i++;
        var digits = Skip(text, ref i);
        if (digits == 0)
            return false;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            if (Skip(text, ref i) == 0)
                return false;
        }
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '+' or '-')
                i++;
            if (Skip(text, ref i) == 0)
                return false;
        }
        return i == text.Length;
    }

    private static int Skip(string text, ref int i)
    {
        var start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
            i++;
        return i - start;
    }

    private static byte[]? Base64(string text)
    {
        var buffer = new byte[(text.Length * 3 / 4) + 3];
        return Convert.TryFromBase64String(text, buffer, out var written) ? buffer[..written] : null;
    }

    private static string[] Formats(string head, string tail) =>
        [head + tail, .. Enumerable.Range(1, 7).Select(n => head + "'.'" + new string('f', n) + tail)];

    private static SpoFilterSyntaxException OutOfRange(int position, SpoFilterTokenKind kind) =>
        new(position, kind, SpoFilterSyntaxError.LiteralOutOfRange);
}
