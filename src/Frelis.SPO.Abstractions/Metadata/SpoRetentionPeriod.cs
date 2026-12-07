using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>A retention period: an ISO 8601 duration without a time part, in years, months and days, or in weeks (D-94).</summary>
/// <remarks>
/// <para>
/// The grammar is <c>P&lt;n&gt;Y&lt;n&gt;M&lt;n&gt;D</c> (each part optional, in that order, at least one) or <c>P&lt;n&gt;W</c> (weeks alone, never mixed). Every number is one to four
/// ASCII digits, the letters are upper case, and a sign, a space, a time part (<c>T</c>), a fraction, a repeated or out-of-order part, an empty <c>P</c> and a period
/// of length zero (<c>P0D</c>) are refused. The parts are kept as written, so <c>P1Y</c> and <c>P12M</c> are different values although they add the same time.
/// </para>
/// <para>
/// Arithmetic first moves by the months (years times twelve plus months) with calendar clamping to the end of a shorter month (31 March plus one month is 30 April;
/// 29 February plus one year is 28 February), then by the days (weeks times seven plus days). It adds to and subtracts from a <see cref="DateOnly"/>, a
/// <see cref="DateTime"/> (the kind is kept) and a <see cref="DateTimeOffset"/> (the offset is kept). A result outside the range of the type is an
/// <see cref="ArgumentOutOfRangeException"/>. Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoRetentionPeriod : IEquatable<SpoRetentionPeriod>
{
    private const int MaxDigits = 4;

    /// <summary>Creates a period from its parts.</summary>
    /// <param name="years">Years, 0 to 9999.</param>
    /// <param name="months">Months, 0 to 9999.</param>
    /// <param name="days">Days, 0 to 9999.</param>
    /// <exception cref="ArgumentOutOfRangeException">A part is negative or above 9999, or all three are zero.</exception>
    public SpoRetentionPeriod(int years = 0, int months = 0, int days = 0)
        : this(years, months, 0, days)
    {
    }

    private SpoRetentionPeriod(int years, int months, int weeks, int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(years);
        ArgumentOutOfRangeException.ThrowIfNegative(months);
        ArgumentOutOfRangeException.ThrowIfNegative(weeks);
        ArgumentOutOfRangeException.ThrowIfNegative(days);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(years, 9999);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(months, 9999);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weeks, 9999);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, 9999);
        if (years == 0 && months == 0 && weeks == 0 && days == 0)
            throw new ArgumentOutOfRangeException(nameof(days), "A retention period is longer than zero.");
        Years = years;
        Months = months;
        Weeks = weeks;
        Days = days;
    }

    /// <summary>Creates a period of whole weeks.</summary>
    /// <param name="weeks">Weeks, 1 to 9999.</param>
    /// <returns>The period, written <c>P&lt;n&gt;W</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number of weeks is not between 1 and 9999.</exception>
    public static SpoRetentionPeriod FromWeeks(int weeks) => new(0, 0, weeks, 0);

    /// <summary>The years part.</summary>
    public int Years { get; }

    /// <summary>The months part.</summary>
    public int Months { get; }

    /// <summary>The weeks part; when it is not zero the others are.</summary>
    public int Weeks { get; }

    /// <summary>The days part.</summary>
    public int Days { get; }

    /// <summary>Reads a period.</summary>
    /// <param name="text">The text, in the grammar of the type.</param>
    /// <returns>The period.</returns>
    /// <exception cref="FormatException">The text is not a period of the grammar.</exception>
    public static SpoRetentionPeriod Parse(string text) =>
        TryParse(text, out var period) ? period : throw new FormatException("The text is not a retention period of the form P<n>Y<n>M<n>D or P<n>W.");

    /// <summary>Reads a period, or says that the text is none.</summary>
    /// <param name="text">The text, in the grammar of the type.</param>
    /// <param name="period">The period when the text is valid.</param>
    /// <returns>True when the text is a period of the grammar.</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out SpoRetentionPeriod? period)
    {
        period = null;
        if (text is null || text.Length < 3 || text[0] != 'P')
            return false;
        var at = 1;
        int years = 0, months = 0, weeks = 0, days = 0;
        var seen = 0; // 0 nothing, 1 Y, 2 M, 3 D, 4 W
        while (at < text.Length)
        {
            var start = at;
            while (at < text.Length && text[at] is >= '0' and <= '9')
                at++;
            var digits = at - start;
            if (digits is 0 or > MaxDigits || at >= text.Length)
                return false;
            var number = int.Parse(text.AsSpan(start, digits), NumberStyles.None, CultureInfo.InvariantCulture);
            var part = text[at++] switch { 'Y' => 1, 'M' => 2, 'D' => 3, 'W' => 4, _ => 0 };
            if (part == 0 || part <= seen || (part == 4 && seen != 0) || seen == 4)
                return false;
            seen = part;
            switch (part)
            {
                case 1: years = number; break;
                case 2: months = number; break;
                case 3: days = number; break;
                default: weeks = number; break;
            }
        }
        if (years == 0 && months == 0 && weeks == 0 && days == 0)
            return false;
        period = new SpoRetentionPeriod(years, months, weeks, days);
        return true;
    }

    /// <summary>The date that lies this period after <paramref name="date"/>.</summary>
    /// <param name="date">The date.</param>
    /// <returns>The date after the months (clamped to a month's end) and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateOnly"/>.</exception>
    public DateOnly AddTo(DateOnly date) => date.AddMonths(TotalMonths).AddDays(TotalDays);

    /// <summary>The date that lies this period before <paramref name="date"/>.</summary>
    /// <param name="date">The date.</param>
    /// <returns>The date before the months (clamped to a month's end) and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateOnly"/>.</exception>
    public DateOnly SubtractFrom(DateOnly date) => date.AddMonths(-TotalMonths).AddDays(-TotalDays);

    /// <summary>The time that lies this period after <paramref name="time"/>; its kind is kept.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The time after the months and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateTime"/>.</exception>
    public DateTime AddTo(DateTime time) => time.AddMonths(TotalMonths).AddDays(TotalDays);

    /// <summary>The time that lies this period before <paramref name="time"/>; its kind is kept.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The time before the months and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateTime"/>.</exception>
    public DateTime SubtractFrom(DateTime time) => time.AddMonths(-TotalMonths).AddDays(-TotalDays);

    /// <summary>The moment that lies this period after <paramref name="time"/>; its offset is kept and the calendar is that of the offset.</summary>
    /// <param name="time">The moment.</param>
    /// <returns>The moment after the months and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateTimeOffset"/>.</exception>
    public DateTimeOffset AddTo(DateTimeOffset time) => time.AddMonths(TotalMonths).AddDays(TotalDays);

    /// <summary>The moment that lies this period before <paramref name="time"/>; its offset is kept and the calendar is that of the offset.</summary>
    /// <param name="time">The moment.</param>
    /// <returns>The moment before the months and then the days.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the range of <see cref="DateTimeOffset"/>.</exception>
    public DateTimeOffset SubtractFrom(DateTimeOffset time) => time.AddMonths(-TotalMonths).AddDays(-TotalDays);

    private int TotalMonths => Years * 12 + Months;

    private int TotalDays => Weeks * 7 + Days;

    /// <summary>The period in its grammar, with the parts that are not zero.</summary>
    /// <returns>For example <c>P10Y</c>, <c>P1Y6M</c> or <c>P2W</c>.</returns>
    public override string ToString()
    {
        var text = new StringBuilder("P");
        if (Weeks > 0)
            return text.Append(Weeks.ToString(CultureInfo.InvariantCulture)).Append('W').ToString();
        if (Years > 0)
            text.Append(Years.ToString(CultureInfo.InvariantCulture)).Append('Y');
        if (Months > 0)
            text.Append(Months.ToString(CultureInfo.InvariantCulture)).Append('M');
        if (Days > 0)
            text.Append(Days.ToString(CultureInfo.InvariantCulture)).Append('D');
        return text.ToString();
    }

    /// <summary>Whether two periods have the same parts: <c>P1Y</c> and <c>P12M</c> are not equal.</summary>
    /// <param name="other">The other period.</param>
    /// <returns>True when all four parts are equal.</returns>
    public bool Equals(SpoRetentionPeriod? other) =>
        other is not null && Years == other.Years && Months == other.Months && Weeks == other.Weeks && Days == other.Days;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as SpoRetentionPeriod);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Years, Months, Weeks, Days);
}
