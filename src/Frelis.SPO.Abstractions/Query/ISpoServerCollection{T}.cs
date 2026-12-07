using System.Collections.Specialized;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>A list that reads its rows from the database page by page, for a grid with many rows (card P1.F18.7a).</summary>
/// <typeparam name="T">The entity type of the rows.</typeparam>
/// <remarks>
/// <para>
/// UI-neutral: it is an <see cref="IReadOnlyList{T}"/> that raises <see cref="INotifyCollectionChanged.CollectionChanged"/> with a
/// <c>Reset</c> and nothing else (after <see cref="Refresh"/>, <see cref="Sort"/>, <see cref="Filter"/>, or when a page shows the count was stale:
/// rows are not observed one by one). The rows are read-only objects of an ObjectSpace of the collection's own, with its own
/// connection (one per open collection: meant for desktop use), so the user's ObjectSpace never gets busy or grows because a grid
/// scrolls. A setter on a row throws the read-only error; edit through the user's ObjectSpace (<c>GetObject(row)</c>), commit, then
/// call <see cref="Refresh"/>. Dispose it before the ObjectSpace it was created from. Calls are
/// serialized. The pages next to a cached page are read by keyset (<c>ToPageAfter</c>), a jump by offset. The async members work in a host that
/// refuses synchronous database calls (a browser). Experimental (D-64).
/// </para>
/// </remarks>
public interface ISpoServerCollection<T> : IReadOnlyList<T>, INotifyCollectionChanged, IDisposable
{
    /// <summary>The number of rows in a page the collection reads at once.</summary>
    int PageSize { get; }

    /// <summary>Drops the cached pages and the cached count and raises a <c>Reset</c>; the next read asks the database again.</summary>
    void Refresh();

    /// <summary>The async twin of <see cref="Refresh"/>.</summary>
    /// <param name="cancellationToken">Cancels the wait for the collection.</param>
    /// <returns>A task that ends when the cache is dropped and the <c>Reset</c> is raised.</returns>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>The async twin of <see cref="IReadOnlyCollection{T}.Count"/>: reads the count once and caches it until a refresh, sort or filter.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of rows the definition, the sort and the filter match.</returns>
    Task<int> GetCountAsync(CancellationToken cancellationToken = default);

    /// <summary>The async twin of the indexer, for a host that refuses synchronous database calls (a browser).</summary>
    /// <param name="index">The zero-based row number.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The row.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative or past the end, also when rows deleted by another connection made the count stale (the collection then counts again and raises a <c>Reset</c>).</exception>
    Task<T> GetItemAsync(int index, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the order of the definition with a text sort (<c>"Total desc, Customer.Name"</c>, the grammar of <c>OrderBy(string)</c>), drops the
    /// cache and the count and raises one <c>Reset</c>. Null goes back to the definition's own order.
    /// </summary>
    /// <param name="sort">The sort text; the primary key is still the last key.</param>
    /// <exception cref="Exceptions.SpoFilterSyntaxException">SPO1230: the text breaks the grammar or names a member that cannot be sorted by; the collection stays as it was and raises nothing.</exception>
    void Sort(string? sort);

    /// <summary>
    /// Sets a filter on top of the definition (it replaces the previous one), drops the cache and the count and raises one <c>Reset</c>.
    /// Null removes the collection's filter; the definition's own conditions stay.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <exception cref="ArgumentException">The filter was parsed for another entity; the collection stays as it was and raises nothing.</exception>
    void Filter(SpoFilter? filter);
}
