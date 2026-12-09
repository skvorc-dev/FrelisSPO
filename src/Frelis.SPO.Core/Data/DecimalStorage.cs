using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>The decimal rules every provider shares: declared sizes (D-67) and the scaled-integer form.</summary>
/// <remarks>Exact or rejected: nothing here rounds a value that does not fit.</remarks>
internal static class DecimalStorage
{
    private static readonly decimal[] PowersOfTen =
    [
        1m, 10m, 100m, 1_000m, 10_000m, 100_000m, 1_000_000m, 10_000_000m, 100_000_000m, 1_000_000_000m,
        10_000_000_000m, 100_000_000_000m, 1_000_000_000_000m, 10_000_000_000_000m, 100_000_000_000_000m,
        1_000_000_000_000_000m, 10_000_000_000_000_000m, 100_000_000_000_000_000m, 1_000_000_000_000_000_000m,
        10_000_000_000_000_000_000m, 100_000_000_000_000_000_000m, 1_000_000_000_000_000_000_000m,
        10_000_000_000_000_000_000_000m, 100_000_000_000_000_000_000_000m, 1_000_000_000_000_000_000_000_000m,
        10_000_000_000_000_000_000_000_000m, 100_000_000_000_000_000_000_000_000m, 1_000_000_000_000_000_000_000_000_000m,
        10_000_000_000_000_000_000_000_000_000m,
    ];

    /// <summary>Whether <paramref name="value"/> has at most <c>scale</c> fraction digits and at most <c>precision - scale</c> integer digits.</summary>
    public static bool Fits(decimal value, int precision, int scale)
    {
        if (decimal.Round(value, Math.Min(scale, 28)) != value)
            return false;
        var integerDigits = precision - scale;
        return integerDigits >= PowersOfTen.Length || Math.Abs(value) < PowersOfTen[integerDigits];
    }

    /// <summary>Throws <c>SPO1039</c> when the column declares a size that <paramref name="value"/> does not fit; nothing is rounded.</summary>
    public static void Validate(SchemaColumn column, decimal value, string table)
    {
        if (column is { Precision: { } precision, Scale: { } scale } && !Fits(value, precision, scale))
            throw SpoValueException.DecimalNotRepresentable(table, column.Name);
    }

    /// <summary>The value with exactly the declared scale (1.5 with scale 2 becomes 1.50); unchanged when the column declares none.</summary>
    public static decimal WithDeclaredScale(SchemaColumn column, decimal value) =>
        column.Scale is { } scale ? WithScale(value, scale) : value;

    /// <summary>The value, which fits the scale, with exactly that many fraction digits.</summary>
    public static decimal WithScale(decimal value, int scale) => decimal.Round(value, scale) + new decimal(0, 0, 0, false, (byte)scale);

    /// <summary>The value times 10 to the power of the scale, as stored in a <see cref="SpoDecimalFormat.ScaledInteger"/> column.</summary>
    public static long ToScaledInteger(SchemaColumn column, decimal value, string table)
    {
        Validate(column, value, table);
        // Safe: the model rejects ScaledInteger without a declared size of at most 18 digits (SPO1040), and the value fits it.
        return (long)(value * PowersOfTen[column.Scale!.Value]);
    }

    /// <summary>The decimal for a stored scaled integer, carrying the declared scale.</summary>
    public static decimal FromScaledInteger(SchemaColumn column, long stored) => FromScaledInteger(stored, column.Scale!.Value);

    /// <summary>The decimal for a stored scaled integer with the given scale.</summary>
    public static decimal FromScaledInteger(long stored, int scale)
    {
        var negative = stored < 0;
        var magnitude = unchecked((ulong)(negative ? -stored : stored));
        return new decimal((int)(magnitude & 0xFFFFFFFF), (int)(magnitude >> 32), 0, negative, (byte)scale);
    }

    /// <summary>The average of a decimal column: the sum divided by the count, as decimal and never through floating point (D-67).</summary>
    public static decimal Average(decimal sum, long count) => sum / count;
}
