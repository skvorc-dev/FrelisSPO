namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// The company scope of a statement on a company-owned table: the hidden company column is one of the ObjectSpace's active companies
/// (D-88, D-157, card P1.F10.5a-2).
/// </summary>
/// <remarks>
/// Internal: only Core's row scope creates it, always behind the tenant scope (or first, without tenant mode), and the renderer refuses
/// a query on a company-owned table without it. The companies reach the database as typed Guid parameters, never as text; an empty set
/// renders as false, never as <c>IN ()</c>.
/// </remarks>
/// <param name="Column">The company column of the table.</param>
/// <param name="Companies">The active companies of the ObjectSpace, in a fixed order.</param>
internal sealed record SpoCompanyScopePredicate(string Column, IReadOnlyList<Guid> Companies) : SpoPredicate
{
    /// <summary>Every company of the tenant (a system ObjectSpace without chosen companies, card P1.F10.10): the scope is stated, and renders no condition.</summary>
    public bool AllCompanies { get; init; }

    /// <summary>For a joined company-owned source of a view (card P1.F19.4): a NULL from a LEFT JOIN that matched nothing keeps the row (<c>col IS NULL OR col IN (...)</c>).</summary>
    public bool AllowNull { get; init; }
}
