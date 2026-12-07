namespace Frelis.SPO.Core.Query;

/// <summary>A query with an <c>Include</c> path; <c>ThenInclude</c> continues the path from <typeparamref name="TProperty"/>.</summary>
/// <typeparam name="TEntity">The entity type of the query.</typeparam>
/// <typeparam name="TProperty">The type of the navigation loaded last.</typeparam>
public interface ISpoIncludableQueryable<out TEntity, out TProperty> : IQueryable<TEntity>
{
}
