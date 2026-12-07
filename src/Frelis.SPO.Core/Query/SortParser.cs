using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Parses a text sort (card P1.F18.5) and appends it to a query as the <c>OrderBy</c>/<c>ThenBy</c> calls the LINQ form writes, so the
/// query translator sees the same expression and renders the same SQL; it adds no path of its own to SQL.
/// </summary>
/// <remarks>
/// <code>
/// sort := key ( ',' key )*
/// key  := name ( 'asc' | 'desc' )?
/// </code>
/// Names are member paths matched against the stored members (a reference path such as <c>Customer.Name</c> is passed on, and the
/// translator decides whether it takes it); keywords are ASCII and case-insensitive. Limits: input length, terms (keys), name length.
/// </remarks>
internal static class SortParser
{
    /// <summary>The keys of <paramref name="text"/>: the property path and the direction of each, in order.</summary>
    public static IReadOnlyList<(IReadOnlyList<PropertyInfo> Path, bool Descending)> Parse(Type entity, string text, SpoFilterOptions options)
    {
        var lexer = new FilterLexer(text, options);
        if (lexer.Peek().Kind == SpoFilterTokenKind.End)
            throw new SpoFilterSyntaxException(0, SpoFilterTokenKind.End, SpoFilterSyntaxError.Empty);
        var keys = new List<(IReadOnlyList<PropertyInfo>, bool)>();
        while (true)
        {
            var name = lexer.Next();
            if (name.Kind is not (SpoFilterTokenKind.Name or SpoFilterTokenKind.Keyword))
                throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.UnexpectedToken);
            if (keys.Count == options.MaxTerms)
                throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.TooManyTerms);
            if (lexer.Peek().Kind == SpoFilterTokenKind.OpenParenthesis)
                throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.FunctionCall);
            var path = FilterFields.ResolveSort(entity, name.Text!, name.Position); // Safe: a name or keyword token has text.
            var descending = false;
            if (lexer.Peek().Is("asc") || lexer.Peek().Is("desc"))
                descending = lexer.Next().Is("desc");
            keys.Add((path, descending));

            var next = lexer.Next();
            if (next.Kind == SpoFilterTokenKind.End)
                return keys;
            if (next.Kind != SpoFilterTokenKind.Comma)
                throw new SpoFilterSyntaxException(next.Position, next.Kind, SpoFilterSyntaxError.UnexpectedToken);
        }
    }

    /// <summary>Appends the keys of <paramref name="text"/> to <paramref name="source"/>: the first as <c>OrderBy</c> unless <paramref name="thenBy"/>, the rest as <c>ThenBy</c>.</summary>
    public static IOrderedQueryable<T> Apply<T>(IQueryable<T> source, string text, SpoFilterOptions options, bool thenBy)
    {
        var expression = source.Expression;
        foreach (var (path, descending) in Parse(typeof(T), text, options))
        {
            var x = Expression.Parameter(typeof(T), "x");
            Expression body = x;
            foreach (var property in path)
            {
                body = Expression.Property(body, property);
                if (FilterFields.CollectionChildType(body.Type) is { } child)
                    body = InverseHop(body, child);
            }
            var method = (thenBy, descending) switch
            {
                (false, false) => OrderByDefinition,
                (false, true) => OrderByDescendingDefinition,
                (true, false) => ThenByDefinition,
                (true, true) => ThenByDescendingDefinition,
            };
            expression = SortCall(method, typeof(T), expression, body, x);
            thenBy = true;
        }
        // Safe: the last call is OrderBy/ThenBy, whose result the provider returns as an ordered query.
        return (IOrderedQueryable<T>)source.Provider.CreateQuery<T>(expression);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The internal marker is translated into a SQL join and is never invoked.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "The internal marker has no dynamically accessed members requirements.")]
    private static MethodCallExpression InverseHop(Expression collection, Type child) =>
        Expression.Call(null, ReferencePaths.InverseHop.MakeGenericMethod(child), collection);

    // The definitions of Queryable.OrderBy, OrderByDescending, ThenBy and ThenByDescending with a key selector, taken from delegates.
    private static readonly MethodInfo OrderByDefinition =
        new Func<IQueryable<object>, Expression<Func<object, object>>, IOrderedQueryable<object>>(Queryable.OrderBy).Method.GetGenericMethodDefinition();
    private static readonly MethodInfo OrderByDescendingDefinition =
        new Func<IQueryable<object>, Expression<Func<object, object>>, IOrderedQueryable<object>>(Queryable.OrderByDescending).Method.GetGenericMethodDefinition();
    private static readonly MethodInfo ThenByDefinition =
        new Func<IOrderedQueryable<object>, Expression<Func<object, object>>, IOrderedQueryable<object>>(Queryable.ThenBy).Method.GetGenericMethodDefinition();
    private static readonly MethodInfo ThenByDescendingDefinition =
        new Func<IOrderedQueryable<object>, Expression<Func<object, object>>, IOrderedQueryable<object>>(Queryable.ThenByDescending).Method.GetGenericMethodDefinition();

    // OrderBy<T, TKey> (or ThenBy, ...) with x => body, for a key type the text names, so known only at run time: an inherent limit of a text
    // sort. A typed sort per member, generated with the metadata, would remove it.
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "The Queryable sort operators carry no DynamicallyAccessedMembers annotation on TSource or TKey.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The tree is only read by the query translator, never compiled or invoked, so OrderBy<T, TKey> and Func<T, TKey> need no native code; T is an entity class and TKey a stored member's type.")]
    private static MethodCallExpression SortCall(MethodInfo definition, Type entity, Expression source, Expression body, ParameterExpression x) =>
        Expression.Call(null, definition.MakeGenericMethod(entity, body.Type), source, Expression.Quote(Expression.Lambda(body, x)));
}
