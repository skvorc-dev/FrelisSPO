namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The kind of scope a system ObjectSpace was created with (D-166, card P1.F10.20; experimental, D-64). It names the kind, never a tenant or company.</summary>
public enum SpoSystemScopeKind
{
    /// <summary>The default scope: no tenant and no companies, as for a model without tenant mode.</summary>
    Unscoped = 0,

    /// <summary>One tenant, with every one of its companies.</summary>
    Tenant = 1,

    /// <summary>Limited to chosen companies (of one tenant, or of a model without tenant mode).</summary>
    Companies = 2,

    /// <summary>Every tenant, read-only projections (<see cref="SpoTenantScope.AllTenants"/>).</summary>
    AllTenants = 3,
}
