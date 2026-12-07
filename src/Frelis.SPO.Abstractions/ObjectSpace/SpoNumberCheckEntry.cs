namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One series of a sequential property that <c>CheckNumbers</c> reports (D-87).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoNumberCheckEntry
{
    internal SpoNumberCheckEntry(IReadOnlyList<object> seriesValues, long highestNumber, long? nextNumber, SpoNumberCheckState state)
    {
        SeriesValues = seriesValues;
        HighestNumber = highestNumber;
        NextNumber = nextNumber;
        State = state;
    }

    /// <summary>The values of the series fields, in <c>SeriesBy</c> order; empty for a property with one series.</summary>
    public IReadOnlyList<object> SeriesValues { get; }

    /// <summary>The highest number a row of the series holds, soft-deleted rows included.</summary>
    public long HighestNumber { get; }

    /// <summary>The counter as it was read: the number the next save would take. Null when the series has no counter.</summary>
    public long? NextNumber { get; }

    /// <summary>What was found, and whether it was repaired.</summary>
    public SpoNumberCheckState State { get; }
}
