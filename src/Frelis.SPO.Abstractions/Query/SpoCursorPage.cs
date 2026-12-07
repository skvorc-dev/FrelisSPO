namespace Frelis.SPO.Abstractions.Query;

/// <summary>One page of a list read by cursor, from <c>ToPageAfter</c> (card P1.F18.4).</summary>
/// <typeparam name="T">The element type of the query.</typeparam>
/// <remarks>
/// <para>
/// <see cref="NextCursor"/> is an opaque text to hand back to <c>ToPageAfter</c> for the following page: do not parse or build it. It
/// is signed, so a changed or foreign cursor is refused, but it is not encrypted: it holds the values of the last row's sort keys, in a
/// form anyone who has the text can read. Do not sort by a field whose value must stay secret from the person who holds the cursor.
/// </para>
/// <para>
/// The items follow the identity-map rule of every query: a tracked instance wins with its in-memory values, and a row marked for delete
/// is hidden, so a page may hold fewer than <see cref="PageSize"/> items. The next cursor still names the last row the database
/// returned for the page. The statements are not one snapshot. Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoCursorPage<T>
{
    internal SpoCursorPage(IReadOnlyList<T> items, int pageSize, string? nextCursor, long? totalCount)
    {
        Items = items;
        PageSize = pageSize;
        NextCursor = nextCursor;
        TotalCount = totalCount;
    }

    /// <summary>The items of the page, in the query's order.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>The page size that was asked for.</summary>
    public int PageSize { get; }

    /// <summary>The cursor of the next page; null when no row follows this page.</summary>
    public string? NextCursor { get; }

    /// <summary>The number of rows the whole query matches, or null when the call said <c>count: false</c>. The count of the query, not of the rows after the cursor.</summary>
    public long? TotalCount { get; }

    /// <summary>True when a row follows this page, that is, when <see cref="NextCursor"/> is set.</summary>
    public bool HasNext => NextCursor is not null;
}
