using System.Globalization;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Core.Sql;

/// <summary>
/// The text of constants in SQL (card P1.F19.2): the one place where a value becomes SQL text, shared by the dialects' <c>Literal</c>.
/// </summary>
/// <remarks>
/// Only a value that has an exact text form is written: a string must be well-formed UTF-16 without NUL, a floating-point number must be
/// finite. Anything else is refused with SPO1013 naming the column, never rounded, cut or guessed, and no value is ever put in a message.
/// Quotes are doubled; no dialect writes a comment mark or a semicolon differently from any other character, because everything between
/// the quotes is data. A dialect whose strings may read a backslash as an escape doubles it as well.
/// </remarks>
internal static class SqlLiteralText
{
    /// <summary>The text of <paramref name="value"/> in quotes with its quotes doubled, behind <paramref name="prefix"/> (<c>N</c> or <c>E</c> where the dialect needs it).</summary>
    public static string Text(SchemaColumn column, string value, string prefix = "", bool escapeBackslash = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsExact(value))
            throw SpoQueryNotSupportedException.ForLiteral(column.Name);
        var text = value.Replace("'", "''", StringComparison.Ordinal);
        if (escapeBackslash)
            text = text.Replace("\\", "\\\\", StringComparison.Ordinal);
        return prefix + "'" + text + "'";
    }

    /// <summary>Whether the text has no NUL and no lone surrogate: what every provider stores exactly.</summary>
    public static bool IsExact(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\0')
                return false;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                    return false;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>A whole number in invariant digits.</summary>
    public static string Integer(SchemaColumn column, object value) => value switch
    {
        // Written as a sum: the digits of the smallest long alone are read as a number too large for it, then negated.
        long.MinValue => "(-9223372036854775807 - 1)",
        long number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        short number => number.ToString(CultureInfo.InvariantCulture),
        byte number => number.ToString(CultureInfo.InvariantCulture),
        _ => throw SpoQueryNotSupportedException.ForLiteral(column.Name),
    };

    /// <summary>A finite floating-point number in the shortest text that reads back as the same value, always with an exponent or a fraction.</summary>
    public static string Float(SchemaColumn column, double value)
    {
        if (!double.IsFinite(value))
            throw SpoQueryNotSupportedException.ForLiteral(column.Name);
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.AsSpan().IndexOfAny('.', 'E') >= 0 ? text : text + ".0";
    }

    /// <summary>A decimal in invariant digits; its scale is kept (<c>1.50</c>).</summary>
    public static string Decimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The digits and the scale of a decimal, for a dialect that types its number literals.</summary>
    public static (int Precision, int Scale) Size(decimal value)
    {
        var scale = (decimal.GetBits(value)[3] >> 16) & 0xFF;
        var whole = decimal.Truncate(Math.Abs(value));
        var digits = whole == 0 ? 1 : whole.ToString(CultureInfo.InvariantCulture).Length;
        return (Math.Max(digits + scale, 1), scale);
    }

    /// <summary>Upper-case hexadecimal digits of the bytes.</summary>
    public static string Hex(byte[] value) => Convert.ToHexString(value);

    /// <summary>A moment in UTC to the microsecond, as <c>yyyy-MM-ddTHH:mm:ss.ffffff</c>; finer ticks are refused, never rounded.</summary>
    public static string Timestamp(SchemaColumn column, DateTime value) =>
        value.Ticks % TimeSpan.TicksPerMicrosecond == 0
            ? value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture)
            : throw SpoQueryNotSupportedException.ForLiteral(column.Name);

    /// <summary>A date as <c>yyyy-MM-dd</c>.</summary>
    public static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A time of day to the microsecond, as <c>HH:mm:ss.ffffff</c>; finer ticks are refused.</summary>
    public static string Time(SchemaColumn column, TimeOnly value) =>
        value.Ticks % 10 == 0
            ? value.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture)
            : throw SpoQueryNotSupportedException.ForLiteral(column.Name);
}
