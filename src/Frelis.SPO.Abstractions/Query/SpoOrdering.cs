namespace Frelis.SPO.Abstractions.Query;

/// <summary>One ordering key.</summary>
/// <param name="Column">The column name.</param>
/// <param name="Descending">True for descending order. Null values sort first when ascending, as in C#.</param>
public sealed record SpoOrdering(string Column, bool Descending)
{
    /// <summary>The SQL name of the FrankenSPO collation the text column is ordered by (D-154), for example <c>spo_hr_hr_ci</c>; null for the
    /// column's own order.</summary>
    /// <remarks>
    /// Set by the LINQ translator for <c>OrderBy(x =&gt; x.Name, StringComparer.Create(culture, ignoreCase))</c>. Only a provider with
    /// FrankenSPO collations (SQLite) renders it; another provider refuses the query, and a name that is no FrankenSPO collation is refused
    /// before any SQL is built. The order is never evaluated on the client. Experimental (D-64).
    /// </remarks>
    public string? Collation { get; init; }

    /// <summary>A computed value expression to order by (card P1.F5e.2b), or null to order by <see cref="Column"/>.</summary>
    internal SpoValueExpression? Expression { get; init; }
}
