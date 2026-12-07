using System.Collections.Frozen;

namespace Frelis.SPO.Security;

/// <summary>
/// What a sealed context carries that an application cannot make: the service that issued it and the identity it was issued for (D-177,
/// card P1.F14.2). Internal; a context is genuine only when its handle names the realm of the model that is asked.
/// </summary>
/// <remarks>
/// A built-in user has a key and the security stamp read when the context was issued; an external identity has neither and carries its
/// role names. The allowed companies are fixed when the context is issued, so <c>WithCompany</c> cannot widen them.
/// </remarks>
internal sealed class SecurityContextHandle
{
    internal SecurityContextHandle(SecurityRealm realm, string userId, Guid? userKey, Guid? stamp, Guid? tenantId, FrozenSet<Guid> allowedCompanies,
        FrozenSet<string> externalRoles, FrozenDictionary<Guid, FrozenSet<string>>? companyRoles = null)
    {
        ExternalCompanyRoles = companyRoles;
        Realm = realm;
        UserId = userId;
        UserKey = userKey;
        Stamp = stamp;
        TenantId = tenantId;
        AllowedCompanies = allowedCompanies;
        ExternalRoles = externalRoles;
    }

    /// <summary>The realm (the <c>UseSecurity</c> call of one model) that issued the context.</summary>
    internal SecurityRealm Realm { get; }

    /// <summary>The user as text: the supplied id of an external identity, the key of a built-in user.</summary>
    internal string UserId { get; }

    /// <summary>The key of a built-in user; null for an external identity.</summary>
    internal Guid? UserKey { get; }

    /// <summary>The security stamp of a built-in user at issue; null for an external identity.</summary>
    internal Guid? Stamp { get; }

    internal Guid? TenantId { get; }

    internal FrozenSet<Guid> AllowedCompanies { get; }

    /// <summary>The role names an external identity supplied (ordinal); empty for a built-in user.</summary>
    internal FrozenSet<string> ExternalRoles { get; }

    /// <summary>The roles per company an external identity supplied (D-178 (2)); null when it supplied one set for every company.</summary>
    internal FrozenDictionary<Guid, FrozenSet<string>>? ExternalCompanyRoles { get; }

    /// <summary>The role names an external identity holds for a company: its entry in the map (none without one), or the one set when there is no map.</summary>
    internal FrozenSet<string> ExternalRolesFor(Guid? company) =>
        ExternalCompanyRoles is null ? ExternalRoles
            : company is { } c && ExternalCompanyRoles.TryGetValue(c, out var roles) ? roles : FrozenSet<string>.Empty;
}
