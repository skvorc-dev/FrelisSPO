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
/// <para>Built-in mode (<see cref="SpoAuthenticationOptions.BuiltInIdentity"/>) calls <see cref="ISpoSecurity.CreateContextAsync"/> on every request.
/// No usable identity, or a user, tenant or stamp the service refuses (<see cref="SpoSecurityException"/>,
/// <see cref="SpoSecurityContextExpiredException"/>), is 401 Unauthorized, so the host's session can challenge or sign out; a company the user
/// may not use is 403 Forbidden. The next delegate is never invoked on a refusal.</para>
/// </remarks>
internal sealed class SpoAuthenticationMiddleware(RequestDelegate next, SpoAuthenticationOptions options)
{
    public async Task InvokeAsync(HttpContext httpContext, ISpoSecurity security, SpoScopeOverride scopeOverride)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(scopeOverride);

        if (options.BuiltInMapper is { } builtIn)
        {
            await InvokeBuiltInAsync(httpContext, security, scopeOverride, builtIn);
            return;
        }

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

    private async Task InvokeBuiltInAsync(HttpContext httpContext, ISpoSecurity security, SpoScopeOverride scopeOverride,
        Func<System.Security.Claims.ClaimsPrincipal, SpoBuiltInIdentity?> map)
    {
        var identity = map(httpContext.User);
        if (identity is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        SpoSecurityContext sealedContext;
        try
        {
            // The user, tenant and stamp are checked first, so that a refused one is 401 and only a company refusal below is 403.
            sealedContext = await security.CreateContextAsync(identity.TenantId, identity.UserKey, identity.SecurityStamp,
                cancellationToken: httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is SpoSecurityException or SpoSecurityContextExpiredException)
        {
            httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        try
        {
            if (options.CompanySelector?.Invoke(httpContext) is { } company)
                sealedContext = sealedContext.WithCompany(company);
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
