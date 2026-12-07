namespace Frelis.SPO.Abstractions.Query;

/// <summary>One <c>INNER JOIN</c> of a query with a second table on one column of each side (D-63); internally also a <c>LEFT JOIN</c> (card P1.F18.29).</summary>
/// <remarks>
/// The joined query keeps its own table, alias, filter and column list. The result rows carry the outer query's columns first, then the
/// inner query's columns. Both queries need an alias, and the two aliases differ. The inner query's ordering applies after the outer query's; it has no paging or join of its own.
/// Rows whose join column is NULL on either side do not match.
/// </remarks>
/// <param name="Inner">The joined query: table, alias, filter and the columns to read.</param>
/// <param name="OuterColumn">The join column of the outer query's table.</param>
/// <param name="InnerColumn">The join column of the inner query's table.</param>
public sealed record SpoJoin(SpoQuery Inner, string OuterColumn, string InnerColumn)
{
    /// <summary>Whether the join is a <c>LEFT JOIN</c> (card P1.F18.29): every outer row stays, and the inner side's filter is part of the join's <c>ON</c>.</summary>
    /// <remarks>A row of the inner side that the filter hides reads as <c>NULL</c> columns; it never removes or adds an outer row.</remarks>
    internal bool Left { get; init; }

    /// <summary>The alias of the side <see cref="OuterColumn"/> belongs to (card P1.F18.29): null for the outer query's table, else the alias of an earlier join's inner query.</summary>
    internal string? OuterAlias { get; init; }
}
