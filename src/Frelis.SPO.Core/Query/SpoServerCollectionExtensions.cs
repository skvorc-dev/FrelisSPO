using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>Creates server-mode collections (card P1.F18.7a).</summary>
public static class SpoServerCollectionExtensions
{
    /// <summary>
    /// Creates a list that reads its rows page by page through an ObjectSpace of its own, for a grid over many rows (card P1.F18.7a).
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="space">The ObjectSpace whose model, context and connection source the collection uses; it stays free for the application.</param>
    /// <param name="definition">What the list shows: it may filter, sort, include and use reference paths. It must not page (<c>Skip</c>, <c>Take</c>), project or group.</param>
    /// <param name="pageSize">The rows read per statement, 1 to the model's maximum page size.</param>
    /// <returns>The collection; dispose it before <paramref name="space"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageSize"/> is outside 1 to the model's maximum.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the definition pages, projects, groups or joins.</exception>
    /// <exception cref="InvalidOperationException">The ObjectSpace has no way to open a second connection (one made on the application's own connection).</exception>
    /// <remarks>
    /// The collection opens <b>its own connection</b> when it first reads (one per open collection: meant for desktop use) and runs read-only
    /// queries on it, so the application's ObjectSpace tracks nothing for it and is never busy because a grid scrolls. A database that
    /// exists per connection only (an in-memory SQLite database) cannot be shared. The count is read once and cached until
    /// <see cref="ISpoServerCollection{T}.Refresh"/>. Rows are read-only objects: edit with <c>space.GetObject(row)</c>, commit, then refresh.
    /// Experimental (D-64).
    /// </remarks>
    public static ISpoServerCollection<T> CreateServerCollection<T>(this ISpoObjectSpace space, Func<IQueryable<T>, IQueryable<T>> definition, int pageSize = 100)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(definition);
        if (space is not SpoObjectSpace own)
            throw new ArgumentException(Resources.CoreMessages.BulkNotAnObjectSpaceQuery, nameof(space));
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, own.MaxPageSize);
        return new SpoServerCollection<T>(own.CreateReader(), definition, pageSize);
    }
}
