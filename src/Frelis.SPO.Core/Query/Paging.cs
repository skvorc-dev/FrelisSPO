using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The work of <c>ToPage</c> (card P1.F18.3): the page's rows, and the count or the totals, as separate statements.</summary>
internal static class Paging
{
    // The expression the totals statement is translated from; it is never called.
    internal static IQueryable<TotalsResult> TotalsOf<T, TTotals>(IQueryable<T> source, Expression<Func<IQueryable<T>, TTotals>> totals) =>
        throw new NotSupportedException();

    public static async Task<SpoPage<T>> RunAsync<T>(bool async, IQueryable<T> source, int page, int size, bool count, CancellationToken ct)
    {
        var (items, hasNext) = await ItemsAsync(async, source, page, size, count, ct);
        long? total = null;
        if (count)
        {
            ct.ThrowIfCancellationRequested();
            total = async ? await source.LongCountAsync(ct) : source.LongCount();
            // The database count is the better answer where it exists: rows this ObjectSpace hides do not change it.
            hasNext = (long)page * size < total;
        }
        return new SpoPage<T>(items, page, size, total, hasNext);
    }

    public static async Task<SpoPage<T, TTotals>> RunAsync<T, TTotals>(bool async, IQueryable<T> source, int page, int size,
        Expression<Func<IQueryable<T>, TTotals>> totals, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(totals);
        // A middle-tier client sends no totals statement: refused before the page is read (card P1.F26.21).
        if (source.Provider is ISpoQueryRoot { Space: SpoObjectSpace space })
            space.RefuseRemoteRead("ToPage with totals");
        var (items, _) = await ItemsAsync(async, source, page, size, true, ct);
        ct.ThrowIfCancellationRequested();
        var marker = (Func<IQueryable<T>, Expression<Func<IQueryable<T>, TTotals>>, IQueryable<TotalsResult>>)TotalsOf;
        var call = Expression.Call(null, marker.Method, source.Expression, Expression.Quote(totals));
        var query = source.Provider.CreateQuery<TotalsResult>(call);
        var rows = async ? await query.ToListAsync(ct) : query.ToList();
        var result = rows[0]; // Safe: an aggregate statement without GROUP BY returns exactly one row.
        return new SpoPage<T, TTotals>(items, page, size, result.Count, (long)page * size < result.Count, (TTotals)result.Value!);
    }

    private static async Task<(List<T> Items, bool HasNext)> ItemsAsync<T>(bool async, IQueryable<T> source, int page, int size, bool count, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            throw SpoQueryNotSupportedException.ForOperator("ToPage");
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, space.MaxPageSize);
        var offset = (long)(page - 1) * size;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, int.MaxValue, nameof(page));
        CheckShape(source.Expression);

        // One row more than the page tells whether a row follows. A row this ObjectSpace holds marked for delete is dropped from the result,
        // so with such rows the read is exactly the page and a second statement asks for the row behind it (only without a count).
        var pending = space.PendingDeleteCount(root.EntityType);
        var paged = source.Skip((int)offset).Take(pending == 0 ? size + 1 : size);
        var items = async ? await paged.ToListAsync(ct) : paged.ToList();
        var hasNext = items.Count > size;
        if (hasNext)
            items.RemoveRange(size, items.Count - size);
        else if (pending > 0 && !count && offset + size <= int.MaxValue)
        {
            var behind = source.Skip((int)(offset + size)).Take(1);
            hasNext = (async ? await behind.LongCountAsync(ct) : behind.LongCount()) > 0;
        }
        return (items, hasNext);
    }

    // A page needs one order of its own and no paging of the query's: Skip and Take of the caller would move the page's rows and the count.
    private static void CheckShape(Expression expression)
    {
        var ordered = false;
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
        {
            if (call.Method.DeclaringType != typeof(Queryable))
                continue;
            if (call.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            ordered |= call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending);
        }
        if (!ordered)
            throw SpoPagingException.NeedsOrder();
    }
}
