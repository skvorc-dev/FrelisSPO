using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>The two places of the keyed-load path that later steps fill in (D-83, D-114); the defaults change nothing.</summary>
/// <remarks>
/// Every load of related rows (<c>Include</c>, <c>ThenInclude</c>, <c>Load</c>, <c>LoadAsync</c>) and <c>Query(parent, collection)</c>
/// asks here, so that what a later step adds covers all of them at once. Internal: not an extension point for applications.
/// </remarks>
internal class KeyedLoadSeams
{
    /// <summary>The seams that add nothing.</summary>
    public static readonly KeyedLoadSeams None = new();

    /// <summary>
    /// An extra predicate over the rows of <paramref name="target"/> that a keyed load may return, ANDed with the key list; null for none.
    /// The filter pipeline of tenant, company and row restrictions goes here.
    /// </summary>
    public virtual SpoPredicate? RowPredicate(EntityInfo target) => null;

    /// <summary>
    /// The entity whose table is read for rows declared as <paramref name="declared"/>. Loads over a hierarchy resolve the concrete
    /// class of a row here.
    /// </summary>
    public virtual EntityInfo RowType(EntityInfo declared) => declared;
}
