using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Chunked streaming (card P1.F18.6b): the keys of the query first (one statement, no reader left open), then the objects chunk by chunk
/// with the query's own <c>Include</c>, each chunk through the buffered read path. The ObjectSpace is idle while a chunk is handed out.
/// </summary>
internal static class ChunkedStreaming
{
    internal const int DefaultChunkSize = 100;
    internal const int MaxChunkSize = 1000; // one IN list per chunk stays under the parameter limit of every provider

    public static bool HasInclude(Expression expression)
    {
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
            if (call.Method.DeclaringType == typeof(SpoQueryableExtensions) && call.Method.Name is nameof(SpoQueryableExtensions.Include) or nameof(SpoQueryableExtensions.ThenInclude))
                return true;
        return false;
    }

    // Whether a query reads read-only objects (ReadOnly()), which load nothing more (D-180: no backing field is filled for them).
    public static bool IsReadOnly(Expression expression)
    {
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
            if (call.Method.DeclaringType == typeof(SpoQueryableExtensions) && call.Method.Name == nameof(SpoQueryableExtensions.ReadOnly))
                return true;
        return false;
    }

    public static IEnumerable<T> Sync<T>(IQueryable<T> source, int chunkSize) => KeyType(source, chunkSize) switch
    {
        var key when key == typeof(Guid) => RunKeyed<T, Guid>(source, chunkSize),
        var key when key == typeof(string) => RunKeyed<T, string>(source, chunkSize),
        var key when key == typeof(int) => RunKeyed<T, int>(source, chunkSize),
        var key when key == typeof(long) => RunKeyed<T, long>(source, chunkSize),
        _ => throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.AsEnumerable)),
    };

    public static IAsyncEnumerable<T> Async<T>(IQueryable<T> source, int chunkSize, CancellationToken cancellationToken) => KeyType(source, chunkSize) switch
    {
        var key when key == typeof(Guid) => RunKeyedAsync<T, Guid>(source, chunkSize, cancellationToken),
        var key when key == typeof(string) => RunKeyedAsync<T, string>(source, chunkSize, cancellationToken),
        var key when key == typeof(int) => RunKeyedAsync<T, int>(source, chunkSize, cancellationToken),
        var key when key == typeof(long) => RunKeyedAsync<T, long>(source, chunkSize, cancellationToken),
        _ => throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.AsEnumerable)),
    };

    // The key type is the one of the entity's SPOLiteObject<TKey> base: Guid, string, int or long (D-110), so each is called directly
    // instead of through MakeGenericMethod, which trimming and native AOT cannot follow.
    private static Type KeyType(IQueryable source, int chunkSize)
    {
        ArgumentNullException.ThrowIfNull(source);
        // A middle-tier client has no key list to chunk over one operation: refused before the keys are read (card P1.F26.21).
        if (source.Provider is ISpoQueryRoot { Space: Frelis.SPO.Core.ObjectSpace.SpoObjectSpace space })
            space.RefuseRemoteRead("chunked streaming");
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chunkSize, MaxChunkSize);
        for (var baseType = source.ElementType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.IsGenericType
                && (baseType.GetGenericTypeDefinition() == typeof(SPOLiteObject<>) || baseType.GetGenericTypeDefinition() == typeof(SPOBaseView<>)))
                return baseType.GetGenericArguments()[0];
        }
        throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.AsEnumerable)); // not an entity or view query
    }

    // What a chunked read can repeat: filters, order, include, read options. Paging, projections, groups and joins have no key list to chunk.
    private static Expression Checked(Expression expression, bool stripIncludes)
    {
        if (expression is not MethodCallExpression { Arguments.Count: > 0 } call)
            return expression;
        var inner = Checked(call.Arguments[0], stripIncludes);
        var name = call.Method.Name;
        if (call.Method.DeclaringType == typeof(SpoQueryableExtensions))
        {
            if (name is nameof(SpoQueryableExtensions.Include) or nameof(SpoQueryableExtensions.ThenInclude))
                return stripIncludes ? inner : call.Update(null, [inner, .. call.Arguments.Skip(1)]);
            if (name is nameof(SpoQueryableExtensions.Where) or nameof(SpoQueryableExtensions.IncludeDeleted) or nameof(SpoQueryableExtensions.OnlyDeleted)
                or nameof(SpoQueryableExtensions.IgnoreFilter) or nameof(SpoQueryableExtensions.ReadOnly))
                return call.Update(null, [inner, .. call.Arguments.Skip(1)]);
            throw SpoQueryNotSupportedException.ForOperator(name);
        }
        if (call.Method.DeclaringType == typeof(Queryable) && name is nameof(Queryable.Where) or nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending)
            or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending))
            return call.Update(null, [inner, .. call.Arguments.Skip(1)]);
        throw SpoQueryNotSupportedException.ForOperator(name);
    }

    // T is an entity (SPOLiteObject<TKey>) or a view (SPOBaseView<TKey>), checked by KeyType.
    private static (IQueryable<TKey> Keys, IQueryable<T> Items) Plan<T, TKey>(IQueryable<T> source)
        where TKey : notnull
    {
        var keyed = source.Provider.CreateQuery<T>(Checked(source.Expression, stripIncludes: true));
        var items = source.Provider.CreateQuery<T>(Checked(source.Expression, stripIncludes: false));
        var x = Expression.Parameter(typeof(T), "x");
        var idProperty = FilterFields.IsViewType(typeof(T)) ? ViewKeyed<TKey>.Id : Keyed<TKey>.Id;
        return (keyed.Select(Expression.Lambda<Func<T, TKey>>(Expression.Property(x, idProperty), x)), items);
    }

    private static IQueryable<T> Chunk<T, TKey>(IQueryable<T> items, List<TKey> keys, int start, int size, out Dictionary<TKey, int> position)
        where TKey : notnull
    {
        var chunk = keys.GetRange(start, Math.Min(size, keys.Count - start));
        position = new Dictionary<TKey, int>(chunk.Count);
        for (var i = 0; i < chunk.Count; i++)
            position[chunk[i]] = i;
        var x = Expression.Parameter(typeof(T), "x");
        LambdaExpression contains = FilterFields.IsViewType(typeof(T))
            ? (Expression<Func<SPOBaseView<TKey>, bool>>)(o => chunk.Contains(o.Id))
            : (Expression<Func<SPOLiteObject<TKey>, bool>>)(o => chunk.Contains(o.Id));
        var filter = FilterBuilder.Build(Expression.Lambda<Func<T, bool>>(new Rebind(contains.Parameters[0], x).Visit(contains.Body), x));
        return items.Provider.CreateQuery<T>(Expression.Call(null, WhereFilter<T>(), items.Expression, Expression.Constant(filter)));
    }

    // The closed SpoQueryableExtensions.Where(IQueryable<T>, SpoFilter): T has no class constraint here, so the C# compiler cannot name it.
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Where<T> has no annotated type parameter; T is an entity or view class.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "T is an entity or view class, a reference type, so the shared canonical code serves it; the method is only an expression node the translator reads, never invoked.")]
    private static MethodInfo WhereFilter<T>() => WhereFilterDefinition.MakeGenericMethod(typeof(T));

    private static readonly MethodInfo WhereFilterDefinition = // Safe: Where(IQueryable<T>, SpoFilter) is declared once on that class.
        new Func<IQueryable<SPOLiteObject>, SpoFilter, IQueryable<SPOLiteObject>>(SpoQueryableExtensions.Where).Method.GetGenericMethodDefinition();

    private static TKey IdOf<T, TKey>(T row) where TKey : notnull =>
        row is SPOBaseView<TKey> view ? view.Id : ((SPOLiteObject<TKey>)(object)row!).Id; // Safe: a loaded row is never null.

    private static IEnumerable<T> RunKeyed<T, TKey>(IQueryable<T> source, int chunkSize)
        where TKey : notnull
    {
        var (keyQuery, items) = Plan<T, TKey>(source);
        var keys = keyQuery.ToList(); // the statement ends here: no reader stays open while the loop runs
        for (var start = 0; start < keys.Count; start += chunkSize)
        {
            var rows = Chunk(items, keys, start, chunkSize, out var position).ToList();
            // The chunk comes back in the query's order; sorting by the keys read first keeps that order even if a row changed meanwhile.
            rows.Sort((a, b) => position[IdOf<T, TKey>(a)].CompareTo(position[IdOf<T, TKey>(b)]));
            foreach (var row in rows)
                yield return row;
        }
    }

    private static async IAsyncEnumerable<T> RunKeyedAsync<T, TKey>(IQueryable<T> source, int chunkSize, [EnumeratorCancellation] CancellationToken cancellationToken)
        where TKey : notnull
    {
        var (keyQuery, items) = Plan<T, TKey>(source);
        var keys = await keyQuery.ToListAsync(cancellationToken).ConfigureAwait(false);
        for (var start = 0; start < keys.Count; start += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await Chunk(items, keys, start, chunkSize, out var position).ToListAsync(cancellationToken).ConfigureAwait(false);
            rows.Sort((a, b) => position[IdOf<T, TKey>(a)].CompareTo(position[IdOf<T, TKey>(b)]));
            foreach (var row in rows)
                yield return row;
        }
    }

    private static class Keyed<TKey> where TKey : notnull
    {
        // Safe: the body of this lambda is the member access o.Id.
        internal static readonly PropertyInfo Id = (PropertyInfo)((MemberExpression)((Expression<Func<SPOLiteObject<TKey>, TKey>>)(o => o.Id)).Body).Member;
    }

    private static class ViewKeyed<TKey> where TKey : notnull
    {
        internal static readonly PropertyInfo Id = (PropertyInfo)((MemberExpression)((Expression<Func<SPOBaseView<TKey>, TKey>>)(o => o.Id)).Body).Member;
    }

    // Puts the entity's parameter where the lambda over SPOLiteObject<TKey> had its own; the member it reads stays SPOLiteObject<TKey>.Id.
    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
