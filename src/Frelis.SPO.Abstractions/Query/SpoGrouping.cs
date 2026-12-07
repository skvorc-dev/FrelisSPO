namespace Frelis.SPO.Abstractions.Query;

/// <summary>The <c>GROUP BY</c> of a query: key columns, the values it returns and the filter on groups (G-01, D-66).</summary>
/// <remarks>
/// A grouped query returns one row per group, with <paramref name="Outputs"/> in the order given; a <see cref="SpoGroupFunction.Average"/> of a decimal
/// column returns two values (the sum, then the count) so the caller can divide exactly. Its ordering and paging apply to the groups.
/// </remarks>
/// <param name="Keys">The grouping columns, by name.</param>
/// <param name="Outputs">The values to return, in order.</param>
/// <param name="Having">The filter on groups, or null; it refers to keys and aggregates by <see cref="SpoGroupOutput.Name"/>.</param>
public sealed record SpoGrouping(IReadOnlyList<string> Keys, IReadOnlyList<SpoGroupOutput> Outputs, SpoPredicate? Having = null)
{
    /// <summary>Computed value expressions parallel to <see cref="Keys"/> (card P1.F5e.2b); entry <c>i</c> is non-null when key <c>i</c> is a value expression.</summary>
    internal IReadOnlyList<SpoValueExpression?>? KeyExpressions { get; init; }
}
