namespace Frelis.SPO.Abstractions.Query;

/// <summary>One page of a list, from <c>ToPage</c> (card P1.F18.3).</summary>
/// <typeparam name="T">The element type of the query.</typeparam>
/// <remarks>
/// <para>
/// The items follow the identity-map rule of every query: a tracked instance wins with its in-memory values, and a row marked for delete
/// is hidden. A page may therefore hold fewer than <see cref="PageSize"/> items while <see cref="TotalCount"/> is the database's count.
/// </para>
/// <para>
/// The items, the count and the totals are separate statements, not one snapshot: a row written between them can make the numbers differ
/// by that row. Experimental (D-64).
/// </para>
/// </remarks>
public class SpoPage<T>
{
    internal SpoPage(IReadOnlyList<T> items, int pageNumber, int pageSize, long? totalCount, bool hasNext)
    {
        Items = items;
        PageNumber = pageNumber;
        PageSize = pageSize;
        TotalCount = totalCount;
        HasNext = hasNext;
    }

    /// <summary>The items of the page, in the query's order.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>The page number, starting at 1.</summary>
    public int PageNumber { get; }

    /// <summary>The page size that was asked for.</summary>
    public int PageSize { get; }

    /// <summary>The number of rows the query matches in the database; null when the call said <c>count: false</c>.</summary>
    public long? TotalCount { get; }

    /// <summary>The number of pages of <see cref="PageSize"/> rows in <see cref="TotalCount"/>; null when the count is not known; 0 for no rows.</summary>
    public int? TotalPages => TotalCount is { } count ? (int)Math.Min(int.MaxValue, (count + PageSize - 1) / PageSize) : null;

    /// <summary>True when a row follows this page.</summary>
    public bool HasNext { get; }

    /// <summary>True when this is not the first page.</summary>
    public bool HasPrevious => PageNumber > 1;
}
