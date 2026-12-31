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

    internal Func<ClaimsPrincipal, SpoBuiltInIdentity?>? BuiltInMapper { get; private set; }

    internal Func<HttpContext, Guid?>? CompanySelector { get; private set; }

    internal Func<HttpContext, IReadOnlyList<Guid>?>? ActiveCompaniesSelector { get; private set; }

    /// <summary>
    /// Maps the host's authenticated <see cref="ClaimsPrincipal"/> to an <see cref="SpoExternalIdentity"/> that
    /// <see cref="ISpoSecurity.CreateContext(SpoExternalIdentity, Guid?, IEnumerable{Guid}?)"/> seals for the request's scope (external identity mode, D-149).
    /// </summary>
    /// <param name="map">Returns the external identity for the request, or <see langword="null"/> to reject the request as 403 Forbidden.</param>
    /// <returns>This options instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    public SpoAuthenticationOptions ExternalIdentity(Func<ClaimsPrincipal, SpoExternalIdentity?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        ExternalMapper = map;
        return this;
    }

    /// <summary>
    /// Maps the host's authenticated <see cref="ClaimsPrincipal"/> to the <see cref="SpoBuiltInIdentity"/> of a built-in user (built-in mode).
    /// On every request the middleware calls <see cref="ISpoSecurity.CreateContextAsync"/> with it, which refuses an unknown, inactive or locked
    /// user and a stale security stamp.
    /// </summary>
    /// <param name="map">Returns the identity for the request, or <see langword="null"/> to reject the request as 401 Unauthorized
    /// (for example <see cref="SpoBuiltInIdentity.FromPrincipal"/>).</param>
    /// <returns>This options instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <remarks><c>AddSpoAuthentication</c> requires exactly one identity mapper. Use this method for built-in identities.</remarks>
    public SpoAuthenticationOptions BuiltInIdentity(Func<ClaimsPrincipal, SpoBuiltInIdentity?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        BuiltInMapper = map;
        return this;
    }

    /// <summary>
    /// Selects the current company for the request in company mode (validated against <see cref="SpoExternalIdentity.AllowedCompanyIds"/>, or in built-in mode against the user's stored companies).
    /// </summary>
    /// <param name="selector">Returns the current company id for the request, or <see langword="null"/>.</param>
    /// <returns>This options instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> is null.</exception>
    /// <remarks>In external identity mode, the default selection is the identity's sole allowed company when it has exactly one.</remarks>
    public SpoAuthenticationOptions SelectCompany(Func<HttpContext, Guid?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        CompanySelector = selector;
        return this;
    }

    /// <summary>
    /// Selects the active companies for reads in company mode. Each is validated against
    /// <see cref="SpoExternalIdentity.AllowedCompanyIds"/> or the built-in user's stored companies.
    /// </summary>
    /// <param name="selector">Returns the active company ids for the request. An empty list or <see langword="null"/> uses the default scope.</param>
    /// <returns>This options instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="selector"/> is null.</exception>
    public SpoAuthenticationOptions SelectActiveCompanies(Func<HttpContext, IReadOnlyList<Guid>?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ActiveCompaniesSelector = selector;
        return this;
    }
}
