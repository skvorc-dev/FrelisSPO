using System.Collections;
using System.Linq.Expressions;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The ObjectSpace and entity type a query started from; a join accepts only a second query of the same ObjectSpace.</summary>
internal interface ISpoQueryRoot
{
    object Space { get; }

    Type EntityType { get; }

    /// <summary>A predicate every query from this root carries, ANDed with its own filters; null for none. Set for <c>Query(parent, collection)</c> (D-83).</summary>
    Abstractions.Query.SpoPredicate? Restriction { get; }
}

/// <summary>The queryable of one entity type, or of the results of a Select over it: it only records the expression; translation happens when it runs.</summary>
internal sealed class SpoQueryable<T> : IOrderedQueryable<T>, IQueryProvider, ISpoQuerySource<T>, ISpoQueryRoot
{
    private readonly SpoObjectSpace space;
    private readonly Type entityType;

    public SpoQueryable(SpoObjectSpace space, Type entityType) : this(space, entityType, (Expression?)null) { }

    /// <summary>A root whose every query is restricted by <paramref name="restriction"/>; the translator reads it from the root constant.</summary>
    public SpoQueryable(SpoObjectSpace space, Type entityType, Abstractions.Query.SpoPredicate restriction) : this(space, entityType, (Expression?)null) =>
        Restriction = restriction;

    private SpoQueryable(SpoObjectSpace space, Type entityType, Expression? expression)
    {
        this.space = space;
        this.entityType = entityType;
        Expression = expression ?? Expression.Constant(this);
    }

    public Abstractions.Query.SpoPredicate? Restriction { get; }

    object ISpoQueryRoot.Space => space;

    Type ISpoQueryRoot.EntityType => entityType;

    public Type ElementType => typeof(T);
    public Expression Expression { get; }
    public IQueryProvider Provider => this;

    public Task<List<T>> ToListAsync(CancellationToken cancellationToken) => space.ExecuteQueryAsync<T>(true, entityType, Expression, cancellationToken);

    public Task<TResult> ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken) =>
        space.ExecuteScalarAsync<TResult>(true, entityType, expression, cancellationToken);

    public IEnumerator<T> GetEnumerator() => space.ExecuteQueryAsync<T>(false, entityType, Expression, default).GetAwaiter().GetResult().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
        new SpoQueryable<TElement>(space, entityType, expression);

    public IQueryable CreateQuery(Expression expression) =>
        expression.Type.IsAssignableTo(typeof(IQueryable<T>))
            ? new SpoQueryable<T>(space, entityType, expression)
            : throw SpoQueryNotSupportedException.ForOperator("Select");

    public object Execute(Expression expression) =>
        // Safe: ExecuteScalarAsync with TResult object returns the boxed result, which is null only for FirstOrDefault/SingleOrDefault.
        space.ExecuteScalarAsync<object>(false, entityType, expression, default).GetAwaiter().GetResult()!;

    public TResult Execute<TResult>(Expression expression) =>
        space.ExecuteScalarAsync<TResult>(false, entityType, expression, default).GetAwaiter().GetResult();
}
