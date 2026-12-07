namespace Frelis.SPO.Abstractions.Query;

/// <summary>One page of a list with totals computed over the whole filtered query, from <c>ToPage</c> (card P1.F18.3).</summary>
/// <typeparam name="T">The element type of the query.</typeparam>
/// <typeparam name="TTotals">The type the totals expression builds.</typeparam>
/// <remarks><see cref="SpoPage{T}.TotalCount"/> comes from the same statement as <see cref="Totals"/>. Experimental (D-64).</remarks>
public sealed class SpoPage<T, TTotals> : SpoPage<T>
{
    internal SpoPage(IReadOnlyList<T> items, int pageNumber, int pageSize, long totalCount, bool hasNext, TTotals totals)
        : base(items, pageNumber, pageSize, totalCount, hasNext) => Totals = totals;

    /// <summary>The totals over every row the query matches, not only this page.</summary>
    public TTotals Totals { get; }
}
