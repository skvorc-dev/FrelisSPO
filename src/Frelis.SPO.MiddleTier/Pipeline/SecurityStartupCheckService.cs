using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// Fails startup when the served model has <c>UseSecurity</c> enabled without a security service created for it
/// (card P1.F14.15, SPO1370).
/// </summary>
internal sealed class SecurityStartupCheckService(IServiceProvider services) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        // AddSpoSecurity registers the service, but nothing has asked for it before the first request.
        if (services.GetService<SpoModelDefinition>() is { Options.ContextAdmission: { HasService: false } admission })
            services.GetService<ISpoSecurityStarter>()?.Start();
        else
            return Task.CompletedTask;
        if (!admission.HasService)
            throw SpoMiddleTierException.NoSecurityService();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
