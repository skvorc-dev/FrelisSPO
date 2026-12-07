using System.Collections;
using System.Linq.Expressions;

namespace Frelis.SPO.Core.Query;

/// <summary>The result of <c>Include</c>: the same query, typed so that <c>ThenInclude</c> knows the previous navigation.</summary>
internal sealed class IncludableQueryable<T, TProperty>(IQueryable<T> inner) : ISpoIncludableQueryable<T, TProperty>, ISpoQuerySource<T>
{
    public Type ElementType => inner.ElementType;

    public Expression Expression => inner.Expression;

    public IQueryProvider Provider => inner.Provider;

    public IEnumerator<T> GetEnumerator() => inner.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Safe: the inner query comes from the ObjectSpace's provider, whose queryable is the query source.
    public Task<List<T>> ToListAsync(CancellationToken cancellationToken) => ((ISpoQuerySource<T>)inner).ToListAsync(cancellationToken);

    public Task<TResult> ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken) =>
        ((ISpoQuerySource<T>)inner).ExecuteAsync<TResult>(expression, cancellationToken);
}
