namespace Frelis.SPO.Abstractions.Query;

/// <summary>One value of a grouped query: a key column or an aggregate of a column (G-01, D-66).</summary>
/// <remarks>
/// <see cref="Name"/> is how a <see cref="SpoComparisonPredicate"/> in <see cref="SpoGrouping.Having"/> and a <see cref="SpoOrdering"/> of the
/// query refer to the value: the key column's own name, or <c>$Function</c> / <c>$Function:Column</c> for an aggregate. The renderer validates
/// every name against the table; an aggregate's column is never concatenated into SQL unchecked.
/// </remarks>
/// <param name="Function">What the value is.</param>
/// <param name="Column">The key column or the aggregated column; null for <see cref="SpoGroupFunction.Count"/>.</param>
public sealed record SpoGroupOutput(SpoGroupFunction Function, string? Column = null)
{
    /// <summary>The name that predicates and orderings use for this value.</summary>
    public string Name => Function switch
    {
        SpoGroupFunction.Key => Column ?? string.Empty,
        SpoGroupFunction.Count => "$Count",
        _ => "$" + Function + ":" + Column,
    };

    /// <summary>Computed value expression for a key or aggregate over a value alias (card P1.F5e.2b), or null for a stored column.</summary>
    internal SpoValueExpression? Expression { get; init; }
}
