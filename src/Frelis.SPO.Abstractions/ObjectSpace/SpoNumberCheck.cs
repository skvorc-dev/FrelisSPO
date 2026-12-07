namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The result of <c>CheckNumbers</c>: the counters of one sequential property compared with the stored numbers (D-87).</summary>
/// <remarks>
/// A series whose counter is ahead of its numbers is in order and is not listed. The check reads without locks: with savers at
/// work a counter can be listed that a saver has moved on meanwhile; a repair never lowers a counter. Experimental (D-64).
/// </remarks>
public sealed class SpoNumberCheck
{
    internal SpoNumberCheck(IReadOnlyList<SpoNumberCheckEntry> entries, int seriesChecked)
    {
        Entries = entries;
        SeriesChecked = seriesChecked;
    }

    /// <summary>The series that are not in order or have no counter yet, in the order of their series values as the database sorts them.</summary>
    public IReadOnlyList<SpoNumberCheckEntry> Entries { get; }

    /// <summary>How many series with at least one stored number were compared.</summary>
    public int SeriesChecked { get; }

    /// <summary>Whether a counter is still behind its numbers: true after a check that found one and did not repair it.</summary>
    public bool HasCountersBehind
    {
        get
        {
            foreach (var entry in Entries)
                if (entry.State == SpoNumberCheckState.Behind)
                    return true;
            return false;
        }
    }
}
