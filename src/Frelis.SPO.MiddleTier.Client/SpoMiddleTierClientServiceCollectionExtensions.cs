using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Registers the middle-tier client (D-164, card P1.F26.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoMiddleTierClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers an <see cref="ISpoObjectSpaceFactory"/> whose ObjectSpaces work against a middle-tier server: the same API as against a database, with
    /// no connection string and no ASP.NET Core.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="model">The model the server serves: the same modules, so that the model fingerprints match exactly.</param>
    /// <param name="configure">Sets the base address and the token callbacks.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="model"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="SpoMiddleTierClientException">
    /// Invalid client options (<c>SPO1240</c>). See <see cref="SpoMiddleTierClientOptions.BaseAddress"/>,
    /// <see cref="SpoMiddleTierClientOptions.Handler"/>, <see cref="SpoMiddleTierClientOptions.MaxResponseBytes"/>,
    /// <see cref="SpoMiddleTierClientOptions.Timeout"/>, <see cref="SpoMiddleTierClientOptions.FileTimeout"/>
    /// and <see cref="SpoMiddleTierClientOptions.SessionCacheDuration"/>.
    /// </exception>
    /// <exception cref="ArgumentException">A middle-tier client was already registered on <paramref name="services"/>.</exception>
    /// <remarks>
    /// The factory is scoped: resolve it from the scope of the user it works for, which is the circuit in Blazor Server. A desktop application resolves it
    /// once. Registration performs no network calls.
    /// </remarks>
    public static IServiceCollection AddSpoMiddleTierClient(this IServiceCollection services, SpoModelDefinition model, Action<SpoMiddleTierClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(static d => d.ServiceType == typeof(ClientCore)))
            throw new ArgumentException(Resources.ClientMessages.ClientAlreadyAdded, nameof(services));
        var options = new SpoMiddleTierClientOptions();
        configure(options);
        ClientCore.Validate(options);
        services.AddSingleton(provider => new ClientCore(model, options, clock: provider.GetService<TimeProvider>()));
        services.TryAddScoped(provider => new SpoMiddleTierObjectSpaceFactory(provider.GetRequiredService<ClientCore>(), provider));
        services.TryAddScoped<ISpoObjectSpaceFactory>(static provider => provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>());
        return services;
    }
}
