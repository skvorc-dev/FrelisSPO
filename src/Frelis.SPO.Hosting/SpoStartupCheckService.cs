using Microsoft.Extensions.Hosting;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Hosting;

/// <summary>Checks that the databases answer, then activates every data layer, when the generic host starts, before any hosted service starts (cards P1.F9.3b, P1.F9.6).</summary>
/// <remarks>
/// <see cref="IHostedLifecycleService.StartingAsync"/> runs before the <c>StartAsync</c> of every hosted service, whatever the
/// registration order, so a hosted service finds its layers activated. First every layer on PostgreSQL or SQL Server runs its
/// availability check and, after a failure, its retries (D-185 (2)); a layer that is still unavailable after the last retry makes
/// <c>Host.StartAsync</c> throw <see cref="SpoModelException.DatabaseUnavailable"/> (a container or service manager restarts the host).
/// The waits honour the start cancellation. The monitors then keep watching while the host runs. Then a failure of the activation, such
/// as a schema that differs or a pending migration, makes <c>Host.StartAsync</c> throw. The check adds no migration: a layer migrates at
/// activation only in <see cref="Frelis.SPO.Abstractions.Schema.SpoSchemaMode.Migrate"/>, which the application chose, as at any first open.
/// </remarks>
internal sealed class SpoStartupCheckService(ISpoObjectSpaceFactory factory, SpoHostingRegistrations registrations) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        // The layers resolved at run time have no database known at start; the factory's own activation leaves them out too.
        foreach (var layer in registrations.Layers)
        {
            if (layer.Options.Resolver is not null)
                continue;
            var monitor = factory.Availability(layer.Name);
            if (await monitor.StartAndWaitAsync(cancellationToken).ConfigureAwait(false) == SpoAvailabilityState.Unavailable)
                throw new SpoModelException(SpoModelException.DatabaseUnavailable,
                    CoreMessages.ModelDatabaseUnavailable(layer.Name ?? CoreMessages.DefaultDataLayer, layer.Options.Availability.RetryDelays.Count));
        }
        await factory.ActivateAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
