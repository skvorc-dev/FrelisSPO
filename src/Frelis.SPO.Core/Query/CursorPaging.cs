using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The checks of <c>ToPageAfter</c> that need no database (card P1.F18.4); the work is in the ObjectSpace.</summary>
internal static class CursorPaging
{
    public static async Task<SpoCursorPage<T>> RunAsync<T>(bool async, IQueryable<T> source, string? cursor, int size, bool count, CancellationToken ct,
        bool offsetForComputedSort = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, space.MaxPageSize);
        CheckShape(source.Expression);
        // A cursor longer than the cap is no cursor: nothing is decoded, hashed or queried for it.
        if (cursor is not null && cursor.Length > CursorToken.MaxChars)
            throw SpoCursorException.Invalid();
        return await space.PageAfterAsync<T>(async, root.EntityType, source.Expression, cursor, size, count, ct, offsetForComputedSort);
    }

    // A cursor page keeps the query's rows as they are: the page's own limit is the only one, and the entity is what is read.
    private static void CheckShape(Expression expression)
    {
        var ordered = false;
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
        {
            if (call.Method.DeclaringType != typeof(Queryable))
                continue;
            if (call.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take) or nameof(Queryable.Select) or nameof(Queryable.GroupBy)
                or nameof(Queryable.Join) or nameof(Queryable.GroupJoin) or nameof(Queryable.SelectMany))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            ordered |= call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending);
        }
        if (!ordered)
            throw SpoPagingException.NeedsOrderAfter();
    }
}
