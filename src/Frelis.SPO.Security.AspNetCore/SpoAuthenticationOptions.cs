using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Frelis.SPO.Security.AspNetCore;

/// <summary>
/// Options for <see cref="SpoAspNetCoreServiceCollectionExtensions.AddSpoAuthentication"/> (D-89, D-149, card P1.F14.13).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuthenticationOptions
{
    internal SpoAuthenticationOptions()
    {
    }

    internal Func<ClaimsPrincipal, SpoExternalIdentity?>? ExternalMapper { get; private set; }

    internal Func<HttpContext, Guid?>? CompanySelector { get; private set; }

    internal Func<HttpContext, IReadOnlyList<Guid>?>? ActiveCompaniesSelector { get; private set; }

    /// <summary>
    /// Maps the host's authenticated <see cref="ClaimsPrincipal"/> to an <see cref="SpoExternalIdentity"/> that
    /// <see cref="ISpoSecurity.CreateContext"/> seals for the request's scope (external identity mode, D-149).
    /// </summary>
    /// <param name="map">Returns the external identity for the request, or <see langword="null"/> to reject the request as 403 Forbidden.</param>
    /// <returns>This options instance, for chaining.</returns>
    public SpoAuthenticationOptions ExternalIdentity(Func<ClaimsPrincipal, SpoExternalIdentity?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        ExternalMapper = map;
        return this;
    }

    /// <summary>
    /// Selects the current company for the request in company mode (validated against <see cref="SpoExternalIdentity.AllowedCompanyIds"/>).
    /// </summary>
    /// <param name="selector">Returns the current company id for the request, or <see langword="null"/>.</param>
    /// <returns>This options instance, for chaining.</returns>
    public SpoAuthenticationOptions SelectCompany(Func<HttpContext, Guid?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        CompanySelector = selector;
        return this;
    }

    /// <summary>
    /// Selects the active companies for reads in company mode (each validated against <see cref="SpoExternalIdentity.AllowedCompanyIds"/>).
    /// </summary>
    /// <param name="selector">Returns the active company ids for the request, or <see langword="null"/> to use only the current company.</param>
    /// <returns>This options instance, for chaining.</returns>
    public SpoAuthenticationOptions SelectActiveCompanies(Func<HttpContext, IReadOnlyList<Guid>?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ActiveCompaniesSelector = selector;
        return this;
    }
}
