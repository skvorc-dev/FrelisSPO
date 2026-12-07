namespace Frelis.SPO.Core.Diagnostics;

/// <summary>What a statement was run for, when the ObjectSpace knows it (card P1.F5e.3): the association a load serves, or the delayed property.</summary>
/// <param name="IsDelayed">True for a delayed property, false for an association.</param>
/// <param name="Name">The owner class and the member, <c>Order.Customer</c> or <c>Scan.Image</c>.</param>
internal readonly record struct StatementCause(bool IsDelayed, string Name);

/// <summary>
/// Counts how often one ObjectSpace runs the same reading statement and reports a statement that went over the threshold once (card P1.F5e.3, D-105 (2)):
/// a loop that loads related objects or delayed values one at a time shows as one statement text run again and again.
/// </summary>
/// <remarks>
/// It is a warning only: it never fails, slows or changes a call. It exists only while a trace is active (the scope creates it on the first counted
/// statement), keeps one small dictionary of statement texts, which are parameter markers and never values, and is dropped with the ObjectSpace's
/// connection. The number of different texts it keeps is bounded, so a stream of different statements cannot grow it. Not thread-safe, like the scope.
/// </remarks>
internal sealed class RepeatedStatementWatch(int threshold)
{
    // Past this many different texts nothing new is counted: the bound of what a long-lived ObjectSpace keeps.
    internal const int MaxTexts = 256;

    // The count of a text; a negative count means the warning was given.
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);

    /// <summary>How many different statement texts are kept; for the tests.</summary>
    internal int Texts => counts.Count;

    /// <summary>Counts one run of <paramref name="sql"/>. True exactly once for a text: when its count passes the threshold; <paramref name="count"/> is then the count.</summary>
    public bool Note(string sql, out int count)
    {
        count = 0;
        if (threshold <= 0)
            return false;
        if (!counts.TryGetValue(sql, out var seen))
        {
            if (counts.Count >= MaxTexts)
                return false;
            seen = 0;
        }
        else if (seen < 0)
        {
            return false; // given already: one warning for a statement, no more
        }
        seen++;
        if (seen <= threshold)
        {
            counts[sql] = seen;
            return false;
        }
        counts[sql] = -1;
        count = seen;
        return true;
    }
}
