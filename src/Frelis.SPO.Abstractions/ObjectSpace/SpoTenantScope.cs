namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The rows a system ObjectSpace works on: one tenant, and all or some of its companies (D-88, card P1.F10.10; experimental, D-64).</summary>
/// <remarks>
/// A system ObjectSpace skips the query filters, the write gates and field access, but never the tenant: in tenant mode it needs one and
/// sees only that tenant's rows. Without companies it sees every company of the tenant (the company filter is off) and must choose the
/// company of a new top-level row with <c>SetCompanyOf</c>; with companies it sees only those. The default value has neither a tenant nor
/// companies: the scope of a model without tenant mode. <see cref="AllTenants"/> is the one scope across tenants, for reads only.
/// </remarks>
public readonly record struct SpoTenantScope
{
    private SpoTenantScope(Guid? tenantId, IReadOnlyList<Guid>? companyIds, bool isAllTenants = false)
    {
        TenantId = tenantId;
        CompanyIds = companyIds;
        IsAllTenants = isAllTenants;
    }

    /// <summary>Every tenant and every company, read-only and projections only (card P1.F10.10), for maintenance reports.</summary>
    /// <remarks>
    /// Valid only for a model in tenant mode (otherwise <c>SPO1171</c>). The ObjectSpace runs queries that project columns
    /// (<c>Select</c>), counts and other aggregates across all tenants; <c>SpoFilterContext.RowTenant</c> in a projection selects each
    /// row's tenant. It never holds an object: materializing an entity (a query of entities, <c>GetObjectByKey</c>, a lazy load),
    /// <c>CreateObject</c> and <c>CommitChanges</c> fail with <c>SpoObjectSpaceException</c> <c>SPO1172</c>.
    /// </remarks>
    public static SpoTenantScope AllTenants { get; } = new(null, null, isAllTenants: true);

    /// <summary>Whether this is <see cref="AllTenants"/>.</summary>
    public bool IsAllTenants { get; }

    /// <summary>The tenant, or null for a model without tenant mode.</summary>
    public Guid? TenantId { get; }

    /// <summary>The companies the ObjectSpace sees, or null for every company of the tenant.</summary>
    public IReadOnlyList<Guid>? CompanyIds { get; }

    /// <summary>One tenant; with <paramref name="companyIds"/>, only those of its companies.</summary>
    /// <param name="tenantId">The tenant; not empty.</param>
    /// <param name="companyIds">The companies, or null for all of them; not empty and without an empty <see cref="Guid"/> when given.</param>
    /// <returns>The scope.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is empty, or <paramref name="companyIds"/> is empty or holds an empty <see cref="Guid"/>.</exception>
    public static SpoTenantScope ForTenant(Guid tenantId, IEnumerable<Guid>? companyIds = null)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException(null, nameof(tenantId));
        return new(tenantId, Companies(companyIds));
    }

    /// <summary>Some companies of a model in company mode without tenant mode.</summary>
    /// <param name="companyIds">The companies; not empty and without an empty <see cref="Guid"/>.</param>
    /// <returns>The scope.</returns>
    /// <exception cref="ArgumentException"><paramref name="companyIds"/> is empty or holds an empty <see cref="Guid"/>.</exception>
    public static SpoTenantScope ForCompanies(IEnumerable<Guid> companyIds)
    {
        ArgumentNullException.ThrowIfNull(companyIds);
        return new(null, Companies(companyIds));
    }

    private static Guid[]? Companies(IEnumerable<Guid>? companyIds)
    {
        if (companyIds is null)
            return null;
        Guid[] companies = [.. companyIds.Distinct().Order()];
        if (companies.Length == 0 || Array.IndexOf(companies, Guid.Empty) >= 0)
            throw new ArgumentException(null, nameof(companyIds));
        return companies;
    }
}
