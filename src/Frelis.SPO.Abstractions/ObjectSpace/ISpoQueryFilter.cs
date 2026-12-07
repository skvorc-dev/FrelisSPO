using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// A row restriction a data layer applies to every statement of its ObjectSpaces (the query-filter seam, D-88, card P1.F10.7;
/// experimental, D-64): rows the filter does not let through are not returned, counted, changed or deleted.
/// </summary>
/// <remarks>
/// Registered with <c>SpoDataLayerOptions.UseQueryFilter</c>. An ObjectSpace asks each registered filter once per entity type and
/// operation and keeps the answer for its life, so the answer may depend on the context but must not change while the ObjectSpace lives.
/// The filters of a layer are ANDed, behind the tenant and company scope; each is rendered to SQL with parameters, never evaluated in
/// memory: a filter the provider cannot render fails the statement with <c>SPO1013</c>, and a filter built for another entity type is
/// <c>SPO1164</c>. A row the filter hides is "not there": a reference to it loads as null, a collection leaves it out,
/// <c>GetObjectByKey</c> returns null, and an update or delete of it changes no row, which is the existing concurrency or row-missing
/// error. Not filtered, because they return no row data and need every row of the tenant: the seeding <c>MAX</c> and the administrative
/// calls of a number series, and the check in front of a delete for rows that still refer to the object (its error names only the keys
/// of referrers the filter lets the context read, and counts the rest). Inserts are not filtered (the write gate, card P1.F10.8).
/// </remarks>
public interface ISpoQueryFilter
{
    /// <summary>The restriction on the rows of <paramref name="type"/> for <paramref name="operation"/>, or null for no restriction.</summary>
    /// <param name="type">The entity type of the rows.</param>
    /// <param name="operation">What the statement does with the rows.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <returns>A filter built for <paramref name="type"/> (or one without an entity type, such as <see cref="SpoFilter.False"/>), or null.</returns>
    SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context);
}
