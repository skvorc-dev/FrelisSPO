using System.Linq.Expressions;
using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>Runs an ObjectSpace query aggregate over a filter (D-186, P1.F18.32).</summary>
public static class SpoEvaluationExtensions
{
    /// <summary>Evaluates one aggregate in the database over the visible rows that match a filter.</summary>
    /// <typeparam name="T">The registered entity or view type.</typeparam>
    /// <typeparam name="TResult">The result type of the LINQ aggregate.</typeparam>
    /// <param name="space">The ObjectSpace that owns the query and its read scope.</param>
    /// <param name="filter">The filter applied before aggregation.</param>
    /// <param name="aggregate">Count, LongCount or Any directly over the query parameter, or Sum, Min, Max or Average with a selector.</param>
    /// <returns>The aggregate result with the same empty-set rules as the corresponding LINQ query.</returns>
    /// <exception cref="SpoQueryNotSupportedException">The expression is not one supported aggregate directly over the input query.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="space"/>, <paramref name="filter"/>, or <paramref name="aggregate"/> is null.</exception>
    /// <remarks>Experimental (D-64).</remarks>
    [UnsupportedOSPlatform("browser")]
    public static TResult Evaluate<T, TResult>(this ISpoObjectSpace space, SpoFilter filter, Expression<Func<IQueryable<T>, TResult>> aggregate)
        where T : class
    {
        var (query, _, expression) = Prepare(space, filter, aggregate);
        return query.Provider.Execute<TResult>(expression);
    }

    /// <summary>Asynchronously evaluates one aggregate over the visible rows that match a filter.</summary>
    /// <inheritdoc cref="Evaluate{T,TResult}" path="/typeparam|/returns|/exception|/remarks"/>
    /// <param name="space">The ObjectSpace that owns the query and its read scope.</param>
    /// <param name="filter">The filter applied before aggregation.</param>
    /// <param name="aggregate">The supported aggregate expression over the filtered query.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public static Task<TResult> EvaluateAsync<T, TResult>(this ISpoObjectSpace space, SpoFilter filter,
        Expression<Func<IQueryable<T>, TResult>> aggregate, CancellationToken cancellationToken = default)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (_, execution, expression) = Prepare(space, filter, aggregate);
        return execution.ExecuteAsync<TResult>(expression, cancellationToken);
    }

    private static (IQueryable<T> Query, ISpoQuerySource<T> Execution, MethodCallExpression Expression) Prepare<T, TResult>(
        ISpoObjectSpace space, SpoFilter filter, Expression<Func<IQueryable<T>, TResult>> aggregate) where T : class
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(aggregate);

        if (aggregate.Body is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable)
            || call.Arguments.Count == 0 || call.Arguments[0] != aggregate.Parameters[0])
            throw Unsupported();

        var argumentCount = call.Method.Name switch
        {
            nameof(Queryable.Count) or nameof(Queryable.LongCount) or nameof(Queryable.Any) => 1,
            nameof(Queryable.Sum) or nameof(Queryable.Min) or nameof(Queryable.Max) or nameof(Queryable.Average) => 2,
            _ => throw Unsupported(),
        };
        if (call.Arguments.Count != argumentCount || (argumentCount == 2 && call.Arguments[1] is not UnaryExpression { NodeType: ExpressionType.Quote }))
            throw Unsupported();

        var source = space.Query<T>();
        if (source is not ISpoQueryRoot { Space: SpoObjectSpace owner })
            throw Unsupported();
        _ = owner.QueryableInfo(typeof(T)); // A registered non-persistent source cannot execute a database aggregate.
        var query = source.Where(filter);
        if (query is not ISpoQuerySource<T> execution)
            throw Unsupported();
        var arguments = call.Arguments.ToArray();
        arguments[0] = query.Expression;
        return (query, execution, call.Update(null, arguments));
    }

    internal static SpoQueryNotSupportedException Unsupported() => SpoQueryNotSupportedException.ForOperator(nameof(Evaluate));
}
