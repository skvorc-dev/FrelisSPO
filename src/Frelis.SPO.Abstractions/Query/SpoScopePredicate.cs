namespace Frelis.SPO.Abstractions.Query;

/// <summary>The row scope of a statement on a tenant table: the hidden tenant column equals the ObjectSpace's tenant (D-88, card P1.F10.4).</summary>
/// <remarks>
/// Internal: only Core's row scope creates it, always as the first conjunct of a query's filter, and the renderer refuses a query on a
/// tenant table without it. The value reaches the database as a typed Guid parameter, never as text.
/// </remarks>
/// <param name="Column">The tenant column of the table.</param>
/// <param name="Tenant">The tenant of the ObjectSpace.</param>
internal sealed record SpoScopePredicate(string Column, Guid Tenant) : SpoPredicate
{
    /// <summary>The read-only scope of the all-tenants system ObjectSpace (card P1.F10.10): no condition; <see cref="Tenant"/> is unused.</summary>
    public bool AllTenants { get; init; }
}
