namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares the size of a <see cref="decimal"/> property: the most digits and the digits after the decimal point (D-67).</summary>
/// <remarks>
/// Every provider honours it. PostgreSQL creates <c>numeric(precision,scale)</c>. A value with more fraction digits than
/// <c>scale</c> or more integer digits than <c>precision - scale</c> is rejected when it is saved (SPO1039), never rounded. Values
/// read back carry the declared scale. It is required (with a precision of at most 18) when the model stores decimals as
/// <c>SpoDecimalFormat.ScaledInteger</c>. On a property that is not a <see cref="decimal"/>, or with a scale above the
/// precision, the source generator reports SPO0034 or SPO0035.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoPrecisionAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="precision">The most digits in total, 1 to 29.</param>
    /// <param name="scale">The digits after the decimal point, 0 to <paramref name="precision"/> (and at most 28).</param>
    public SpoPrecisionAttribute(int precision, int scale)
    {
        Precision = precision;
        Scale = scale;
    }

    /// <summary>The most digits in total.</summary>
    public int Precision { get; }

    /// <summary>The digits after the decimal point.</summary>
    public int Scale { get; }
}
