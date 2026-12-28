using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Frelis.SPO.Hosting;

namespace Frelis.SPO.Security.AspNetCore;

/// <summary>
/// Registers the Frelis SPO ASP.NET Core authentication hand-off (external identity mode, D-89, D-149, card P1.F14.13, and built-in mode).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoAspNetCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ISpoSecurity"/>, <see cref="Abstractions.Audit.ISpoAuditAccess"/> and the ASP.NET Core
    /// hand-off middleware options.
    /// </summary>
    /// <param name="services">The service collection on which <c>AddSpo</c> registered the default data layer.</param>
    /// <param name="configure">Configures <see cref="SpoAuthenticationOptions.ExternalIdentity"/> or <see cref="SpoAuthenticationOptions.BuiltInIdentity"/>, and optional company selectors.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Neither or both of <see cref="SpoAuthenticationOptions.ExternalIdentity"/> and <see cref="SpoAuthenticationOptions.BuiltInIdentity"/> were configured.</exception>
    public static IServiceCollection AddSpoAuthentication(this IServiceCollection services, Action<SpoAuthenticationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SpoAuthenticationOptions();
        configure(options);
        if (options.ExternalMapper is not null && options.BuiltInMapper is not null)
            throw new InvalidOperationException("AddSpoAuthentication takes ExternalIdentity(...) or BuiltInIdentity(...), not both.");
        if (options.ExternalMapper is null && options.BuiltInMapper is null)
            throw new InvalidOperationException("AddSpoAuthentication requires ExternalIdentity(...) or BuiltInIdentity(...) to be configured.");

        services.AddSpoSecurity();
        services.AddSingleton(options);
        services.TryAddScoped<SpoScopeOverride>();
        return services;
    }

    /// <summary>
    /// Adds the Frelis SPO authentication hand-off middleware to the ASP.NET Core request pipeline.
    /// Place it after the host's <c>UseAuthentication()</c> and before the request first resolves <c>ISpoObjectSpace</c>.
    /// On success the middleware supplies the request's execution context and cancellation token to the scoped ObjectSpace.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns><paramref name="app"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is null.</exception>
    public static IApplicationBuilder UseSpoAuthentication(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<SpoAuthenticationMiddleware>();
    }
}
