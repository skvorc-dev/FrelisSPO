using Microsoft.AspNetCore.Http;
using Frelis.SPO.Hosting;

namespace Frelis.SPO.Security.AspNetCore;

/// <summary>
/// Turns the host's authenticated <see cref="HttpContext.User"/> into a sealed <see cref="SpoSecurityContext"/> and installs it
/// on the request's <see cref="SpoScopeOverride"/> before any ObjectSpace is created (D-89, D-149, card P1.F14.13).
/// </summary>
/// <remarks>
/// Fail closed: if the configured mapper returns <see langword="null"/>, or <see cref="ISpoSecurity.CreateContext"/> /
/// <see cref="SpoSecurityContext.WithCompany"/> / <see cref="SpoSecurityContext.WithActiveCompanies"/> refuses the identity
/// (<see cref="SpoSecurityException"/>), the middleware ends the request with 403 Forbidden and never invokes the next delegate.
/// </remarks>
internal sealed class SpoAuthenticationMiddleware(RequestDelegate next, SpoAuthenticationOptions options)
{
    public async Task InvokeAsync(HttpContext httpContext, ISpoSecurity security, SpoScopeOverride scopeOverride)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(scopeOverride);

        var mapper = options.ExternalMapper;
        if (mapper is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var identity = mapper(httpContext.User);
        if (identity is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        SpoSecurityContext sealedContext;
        try
        {
            sealedContext = security.CreateContext(identity);
            var company = options.CompanySelector is { } selectCompany
                ? selectCompany(httpContext)
                : (identity.AllowedCompanyIds is { Count: 1 } single ? single.First() : (Guid?)null);
            if (company is { } currentCompany)
                sealedContext = sealedContext.WithCompany(currentCompany);
            if (options.ActiveCompaniesSelector?.Invoke(httpContext) is { Count: > 0 } activeCompanies)
                sealedContext = sealedContext.WithActiveCompanies(activeCompanies);
        }
        catch (SpoSecurityException)
        {
            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        scopeOverride.Set(sealedContext, httpContext.RequestAborted);
        await next(httpContext);
    }
}
