using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>A server host checks that the database answers and retries before it starts (card P1.F9.6, D-185).</summary>
public sealed class AvailabilityStartupTests
{
    private const string Marker = "MARKER2B77";

    private sealed class DownProvider : ISpoProvider, ISpoAvailabilityProbe
    {
        private int probes;

        public int Probes => Volatile.Read(ref probes);

        public string Name => "Fake";

        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>
        {
            SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints, SpoCapability.TransactionIsolation, SpoCapability.RowLocks,
            SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy,
        };

        public int MaxIdentifierLength => 63;

        public int MaxParameters => 1000;

        public bool HasConnectionSource => true;

        public ISpoConnection Open() => throw new IOException($"Host=db.internal;Password={Marker}");

        public ISpoConnection Open(string connectionString) => Open();

        public Task ProbeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref probes);
            throw new IOException($"Host=db.internal;Password={Marker}");
        }

        public bool IsUnreachable(Exception exception) => exception is IOException;
    }

    private static IHost Host(DownProvider provider, Action<SpoHostingOptions> configure)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSpo(HostingModel.Definition(), o =>
        {
            o.DataLayer.UseProvider(provider, null);
            configure(o);
        });
        return builder.Build();
    }

    [Fact]
    public async Task AHostWhoseDatabaseIsUnreachableFailsStartAfterTheThirdRetry()
    {
        var provider = new DownProvider();
        using var host = Host(provider, o => o.Availability.RetryDelays = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)]);

        var error = await Assert.ThrowsAsync<SpoModelException>(() => host.StartAsync());

        Assert.Equal(SpoModelException.DatabaseUnavailable, error.Code);
        Assert.Equal(4, provider.Probes); // the first check and three retries
        Assert.DoesNotContain(Marker, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("db.internal", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingStartStopsTheWaitsBetweenTheRetries()
    {
        var provider = new DownProvider();
        using var host = Host(provider, o => o.Availability.RetryDelays = [TimeSpan.FromHours(1)]);
        using var cts = new CancellationTokenSource();

        var start = host.StartAsync(cts.Token);
        while (provider.Probes == 0)
            await Task.Delay(2);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start).WaitAsync(TimeSpan.FromSeconds(10));
        var layer = ((SpoObjectSpaceFactory)host.Services.GetRequiredService<Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpaceFactory>()).Layer(null);
        Assert.False(layer.Availability.IsStarted);
    }

    [Fact]
    public async Task ADisabledMonitorLetsTheHostGoOnToTheActivation()
    {
        var provider = new DownProvider();
        using var host = Host(provider, o => o.Availability.Enabled = false);

        // The check is off, so the failure that stops this start is the activation's own (SPO1132), not the availability's.
        var error = await Assert.ThrowsAsync<SpoModelException>(() => host.StartAsync());

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.Equal(0, provider.Probes);
    }
}
