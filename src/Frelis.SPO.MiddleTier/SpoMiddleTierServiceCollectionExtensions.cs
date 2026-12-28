using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier.Pipeline;
using Frelis.SPO.MiddleTier.Resources;

namespace Frelis.SPO.MiddleTier;

/// <summary>Registers a middle-tier server for the default data layer of <c>AddSpo</c> (D-164, card P1.F26.7).</summary>
/// <remarks>
/// Experimental (D-64). One data layer per server: the default one. The request's ObjectSpace is the layer's scoped ObjectSpace, created
/// with the identity <see cref="SpoMiddleTierOptions.MapIdentity"/> built and cancelled with the request; the layer's own
/// <c>UseScopeContext</c> and <c>UseScopeCancellation</c> are not used for a middle-tier request.
/// </remarks>
public static class SpoMiddleTierServiceCollectionExtensions
{
    /// <summary>Registers the middle-tier server; map its routes with <c>MapSpoMiddleTier</c>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Exposes entities, maps the identity and sets the limits.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException">A middle-tier server was already registered on <paramref name="services"/>.</exception>
    /// <exception cref="SpoMiddleTierException"><see cref="SpoMiddleTierOptions.MapIdentity"/> was not called (SPO1202).</exception>
    /// <exception cref="ArgumentException"><c>AddSpoMiddleTier</c> was already called on <paramref name="services"/>: a server has one set of options, and a second call would not be applied.</exception>
    public static IServiceCollection AddSpoMiddleTier(this IServiceCollection services, Action<SpoMiddleTierOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(static d => d.ServiceType == typeof(SpoMiddleTierOptions)))
            throw new ArgumentException(MiddleTierMessages.MiddleTierAlreadyAdded, nameof(services));
        var options = new SpoMiddleTierOptions();
        configure(options);
        if (options.IdentityMap is null)
            throw SpoMiddleTierException.NoIdentityMapping();

        var operations = new RemoteOperations();
        operations.Set(RemoteRoute.Session, SessionOperation.For(options));
        services.AddSingleton(options);
        services.AddSingleton(operations);
        // Card P1.F26.44: the ping answers from the default layer's availability check, at most 5 seconds old.
        services.TryAddSingleton(static provider => new PingProbe(
            token => provider.GetRequiredService<ISpoObjectSpaceFactory>().CheckAvailabilityAsync(null, token),
            provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped<SpoScopeOverride>();
        // Card P1.F26.9: the request log and its purge on RequestLogPurgeInterval.
        services.AddSingleton<Operations.RequestLog>();
        services.AddHostedService<Operations.RequestLogPurgeService>();
        // Card P1.F14.15: stop at startup if the served model uses security without a registered security service.
        services.AddHostedService<SecurityStartupCheckService>();
        return services;
    }
}
