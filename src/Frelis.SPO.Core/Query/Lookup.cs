using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>The work of <c>ToLookupList</c> (card P1.F18.5c): the key and the default property as one two-column projection.</summary>
internal static class Lookup
{
    public static IQueryable<SpoLookupItem<TKey>> Build<T, TKey>(IQueryable<T> source)
        where T : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            throw SpoQueryNotSupportedException.ForOperator("ToLookupList");
        var name = space.DefaultPropertyOf(root.EntityType) ?? throw SpoLookupException.NoDefaultProperty(space.ClassNameOf(root.EntityType));
        var property = EntityMembers.Find(typeof(T), name) ?? EntityMembers.Find(root.EntityType, name) ?? throw SpoLookupException.NoDefaultProperty(space.ClassNameOf(root.EntityType));
        if (property.PropertyType != typeof(string))
            throw SpoLookupException.NotText(space.ClassNameOf(root.EntityType), name);

        return Compose<T, TKey>(source, property);
    }

    /// <summary>The projection over a query: the key and the text property, ordered by the text unless the query is ordered.</summary>
    internal static IQueryable<SpoLookupItem<TKey>> Compose<T, TKey>(IQueryable<T> source, System.Reflection.PropertyInfo property)
        where T : class
        where TKey : notnull
    {
        var id = EntityMembers.Find(typeof(T), "Id") ?? throw new ArgumentException(typeof(T).Name, nameof(source));
        if (id.PropertyType != typeof(TKey))
            throw new ArgumentException(typeof(T).Name, nameof(source));
        var x = Expression.Parameter(typeof(T), "x");
        var text = Expression.Property(x, property);
        var query = source;
        if (!IsOrdered(source.Expression))
            query = query.OrderBy(Expression.Lambda<Func<T, string>>(Expression.Convert(text, typeof(string)), x));
        var constructor = typeof(SpoLookupItem<TKey>).GetConstructor([typeof(TKey), typeof(string)])!; // Safe: the record's positional constructor.
        var item = Expression.New(constructor, Expression.Property(x, id), text);
        return query.Select(Expression.Lambda<Func<T, SpoLookupItem<TKey>>>(item, x));
    }

    private static bool IsOrdered(Expression expression)
    {
        for (var e = expression; e is MethodCallExpression { Arguments.Count: > 0 } call; e = call.Arguments[0])
            if (call.Method.DeclaringType == typeof(Queryable) && call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending))
                return true;
        return false;
    }
}
