using System.Collections;
using System.Collections.Specialized;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The server-mode collection of cards P1.F18.7a and P1.F18.7b: pages read through an ObjectSpace of its own.</summary>
internal sealed class SpoServerCollection<T> : ISpoServerCollection<T> where T : class
{
    private const int CachedPages = 8;

    private readonly SpoObjectSpace reader;
    private readonly IQueryable<T> baseDefinition;
    private readonly PageCache<T> cache = new(CachedPages);
    private readonly SemaphoreSlim gate = new(1, 1); // one reader at a time; async callers wait without a thread
    private IQueryable<T> definition;
    private string? sort;
    private SpoFilter? filter;
    private bool ordered;
    private int? count;
    private bool disposed;

    public SpoServerCollection(SpoObjectSpace reader, Func<IQueryable<T>, IQueryable<T>> definition, int pageSize)
    {
        this.reader = reader;
        PageSize = pageSize;
        try
        {
            // The definition filters, sorts, includes and reads paths; paging belongs to the collection (the analyzer of card P1.F18.8 warns).
            baseDefinition = definition(reader.Query<T>().ReadOnly()) ?? throw new ArgumentException(null, nameof(definition));
            Check(baseDefinition.Expression);
            this.definition = baseDefinition;
            ordered = IsOrdered(baseDefinition.Expression);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public int PageSize { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    private static void Check(Expression expression)
    {
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
            if (call.Method.DeclaringType == typeof(Queryable)
                && call.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take) or nameof(Queryable.Select) or nameof(Queryable.GroupBy) or nameof(Queryable.Join))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
    }

    private static bool IsOrdered(Expression expression)
    {
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
            if (call.Method.DeclaringType == typeof(Queryable) && call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending))
                return true;
        return false;
    }

    // Sort replaces the order the definition gave, so the old keys are cut out of the expression before the new ones are added.
    private sealed class OrderStripper : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node) =>
            node.Method.DeclaringType == typeof(Queryable)
            && node.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                ? Visit(node.Arguments[0])
                : base.VisitMethodCall(node);
    }

    public int Count => RunSync(CountAsync(false, default));

    public Task<int> GetCountAsync(CancellationToken cancellationToken = default) => CountAsync(true, cancellationToken);

    public T this[int index] => RunSync(ItemAsync(false, index, default));

    public Task<T> GetItemAsync(int index, CancellationToken cancellationToken = default) => ItemAsync(true, index, cancellationToken);

    // A sync form never awaits a pending task: the work runs inline on the calling thread, so this does not block on async code.
    private static TResult RunSync<TResult>(Task<TResult> done) => done.GetAwaiter().GetResult();

    private async Task<int> CountAsync(bool async, CancellationToken ct)
    {
        await EnterAsync(async, ct);
        try
        {
            return await CountCoreAsync(async, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task EnterAsync(bool async, CancellationToken ct)
    {
        if (async)
            await gate.WaitAsync(ct);
        else
            gate.Wait(ct);
        if (disposed)
        {
            gate.Release();
            throw new ObjectDisposedException(GetType().FullName);
        }
    }

    private async Task<int> CountCoreAsync(bool async, CancellationToken ct)
    {
        if (count is { } known)
            return known;
        var counted = async ? await definition.LongCountAsync(ct) : definition.LongCount();
        return (count = checked((int)counted)).Value;
    }

    private async Task<T> ItemAsync(bool async, int index, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        T? row = default;
        var found = false;
        var reset = false;
        await EnterAsync(async, ct);
        try
        {
            // A page shorter than the count promised means rows went away since the count was read: count again and start over (once).
            for (var attempt = 0; attempt < 2 && !found; attempt++)
            {
                var total = await CountCoreAsync(async, ct);
                if (index >= total)
                    break;
                var page = index / PageSize;
                var expected = Math.Min(PageSize, total - page * PageSize);
                if (!cache.TryGet(page, out var entry))
                {
                    entry = await FetchAsync(async, page, ct);
                    if (entry.Rows.Length >= expected)
                        cache.Add(page, entry);
                }
                if (entry.Rows.Length >= expected)
                {
                    row = entry.Rows[index - page * PageSize];
                    found = true;
                }
                else
                {
                    cache.Clear();
                    count = null;
                    reset = true;
                }
            }
        }
        finally
        {
            gate.Release();
        }
        if (reset)
            RaiseReset(); // outside the gate, once, whatever the index finally gets
        // Safe: found is true only after a row was assigned.
        return found ? row! : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private async Task<CachedPage<T>> FetchAsync(bool async, int page, CancellationToken ct)
    {
        // The page after a cached page continues from its cursor, the first page starts one: the cost does not grow with the depth.
        // A jump has no cursor and uses offset; so does a query without an order or a cursor the query cannot issue.
        string? cursor = null;
        var keyset = ordered && (page == 0 || (cache.TryGet(page - 1, out var previous) && (cursor = previous.NextCursor) is not null));
        if (keyset)
        {
            try
            {
                var next = async ? await definition.ToPageAfterAsync(cursor, PageSize, false, ct) : definition.ToPageAfter(cursor, PageSize);
                return new CachedPage<T>([.. next.Items], next.NextCursor);
            }
            catch (SpoCursorException)
            {
                // A cursor the query cannot issue or accept: this page is read by offset instead.
            }
        }
        var paged = definition.Skip(page * PageSize).Take(PageSize);
        return new CachedPage<T>(async ? [.. await paged.ToListAsync(ct)] : [.. paged], null);
    }

    public void Refresh() => RunSync(ResetAsync(false, default));

    public Task RefreshAsync(CancellationToken cancellationToken = default) => ResetAsync(true, cancellationToken);

    private async Task<int> ResetAsync(bool async, CancellationToken ct)
    {
        await EnterAsync(async, ct);
        try
        {
            cache.Clear();
            count = null;
        }
        finally
        {
            gate.Release();
        }
        RaiseReset();
        return 0;
    }

    public void Sort(string? sort) => Reshape(sort, filter, changesSort: true);

    public void Filter(SpoFilter? filter) => Reshape(sort, filter, changesSort: false);

    private void Reshape(string? newSort, SpoFilter? newFilter, bool changesSort)
    {
        gate.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // The new definition is built and checked before anything changes: a refused sort or filter leaves the collection as it was.
            var next = baseDefinition;
            if (changesSort ? newSort is not null : sort is not null)
            {
                var text = changesSort ? newSort! : sort!;
                var stripped = next.Provider.CreateQuery<T>(new OrderStripper().Visit(next.Expression));
                next = stripped.OrderBy(text);
            }
            var activeFilter = changesSort ? filter : newFilter;
            if (activeFilter is not null)
                next = next.Where(activeFilter);
            Check(next.Expression);
            definition = next;
            ordered = IsOrdered(next.Expression);
            if (changesSort)
                sort = newSort;
            else
                filter = newFilter;
            cache.Clear();
            count = null;
        }
        finally
        {
            gate.Release();
        }
        RaiseReset();
    }

    private void RaiseReset() => CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

    public IEnumerator<T> GetEnumerator()
    {
        var total = Count;
        for (var i = 0; i < total; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Dispose()
    {
        gate.Wait();
        try
        {
            if (disposed)
                return;
            disposed = true;
            cache.Clear();
            reader.Dispose();
        }
        finally
        {
            gate.Release();
        }
    }
}
