using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// A query filter that also gets the ObjectSpace it filters for (card P1.F14.6). Internal: the security package reads what the ObjectSpace
/// knows of its context's permissions, which the public <see cref="ISpoQueryFilter"/> (context only) cannot reach.
/// </summary>
/// <remarks>The seam asks this member instead of the public one when the filter implements it; the rules of the public interface (asked once per type and operation, answer kept for the ObjectSpace's life) hold.</remarks>
internal interface ISpoSpaceQueryFilter : ISpoQueryFilter
{
    /// <summary>The restriction on the rows of <paramref name="type"/> for <paramref name="operation"/>, or null for no restriction.</summary>
    SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space);

    /// <summary>Resolves an exact internal write for a filter that distinguishes it from the public operation.</summary>
    SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space, SpoWriteOperation? exactWrite) =>
        FilterFor(type, operation, context, space);

    /// <summary>
    /// Whether the context may read <paramref name="type"/> at all (D-178 (1)). False makes a direct read of the type (a query, a find, a read by key)
    /// <see cref="Abstractions.Exceptions.SpoAccessDeniedException"/> before any statement; a reference or an include of the type still gets the rows of
    /// <see cref="FilterFor(EntityMetadata, SpoOperation, ISpoExecutionContext, ISpoObjectSpace)"/>, which are none then. Asked once per type, like the filter.
    /// </summary>
    bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => true;
}
