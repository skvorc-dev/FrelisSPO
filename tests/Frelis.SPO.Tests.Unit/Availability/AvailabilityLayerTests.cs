using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Availability;

/// <summary>A data layer's availability through the factory: the provider probe, the real-call feed and the error code only (card P1.F9.6, D-185).</summary>
[Collection(AvailabilityCollection.Name)]
public sealed class AvailabilityLayerTests
{
    private const string Marker = "MARKER5E90";

    /// <summary>A provider whose server is steered by the test; its exceptions quote a connection string, as a driver's may.</summary>
    internal sealed class ProbingProvider : ISpoProvider, ISpoAvailabilityProbe
    {
        private int probes;

        public volatile bool Up;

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
            return Up ? Task.CompletedTask : throw new IOException($"Host=db.internal;Password={Marker}");
        }

        public bool IsUnreachable(Exception exception) => exception is IOException;
    }

    private static SpoModelDefinition Definition() => new SpoModelBuilder().Define();

    [Fact]
    public async Task AFailedCheckHoldsTheErrorCodeAndNothingTheDriverSaid()
    {
        var provider = new ProbingProvider();
        var clock = new FakeClock();
        await using var factory = SpoDataLayers.Create(d => d.Default(Definition(), provider, null, o => o.Availability.TimeProvider = clock));

        var down = await factory.CheckAvailabilityAsync();
        provider.Up = true;
        var up = await factory.CheckAvailabilityAsync();

        Assert.False(down.IsAvailable);
        Assert.Equal(SpoModelException.AvailabilityCheckFailed, down.ErrorCode);
        Assert.DoesNotContain(Marker, down.ToString(), StringComparison.Ordinal);
        Assert.True(up.IsAvailable);
        Assert.Null(up.ErrorCode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.CheckAvailabilityAsync(null, new CancellationToken(true)));
    }

    [Fact]
    public async Task AnUnreachableOpenOfARealCallStartsTheRetriesAndNothingQuotesTheDriver()
    {
        var provider = new ProbingProvider { Up = true };
        var clock = new FakeClock();
        await using var factory = SpoDataLayers.Create(d => d.Default(Definition(), provider, null, o => o.Availability.TimeProvider = clock));
        var monitor = factory.Availability();
        var events = new ConcurrentQueue<SpoAvailabilityChangedEventArgs>();
        monitor.Changed += (_, e) => events.Enqueue(e);
        monitor.Start();
        await Wait.UntilAsync(() => provider.Probes == 1 && clock.HasTimerIn(TimeSpan.FromSeconds(120)), "the first check");

        var error = Assert.Throws<SpoModelException>(() => factory.Activate());
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        await Wait.UntilAsync(() => events.Count == 1, "the retries");

        var started = events.Single();
        Assert.Equal((SpoAvailabilityState.Retrying, 1, 3, SpoModelException.AvailabilityCheckFailed), (started.State, started.Attempt, started.Tries, started.ErrorCode));
        Assert.DoesNotContain(Marker, $"{started.State} {started.ErrorCode} {started.NextTry} {started.LastSuccess}", StringComparison.Ordinal);
        Assert.Equal(1, provider.Probes);
    }

    [Fact]
    public async Task AFactoryHasOneMonitorPerLayerAndDisposingTheFactoryStopsIt()
    {
        var provider = new ProbingProvider { Up = true };
        var clock = new FakeClock();
        var factory = SpoDataLayers.Create(d => d.Default(Definition(), provider, null, o => o.Availability.TimeProvider = clock));
        var monitor = factory.Availability();
        Assert.Same(monitor, factory.Availability());
        monitor.Start();
        await Wait.UntilAsync(() => provider.Probes == 1 && clock.HasTimerIn(TimeSpan.FromSeconds(120)), "the first check");

        await factory.DisposeAsync();

        await Wait.UntilAsync(() => clock.TimerCount == 0, "every timer gone");
        Assert.False(monitor.IsStarted);
    }

    [Fact]
    public async Task AProviderThatCannotBeProbedIsNotWatched()
    {
        var provider = new PlainProvider();
        var clock = new FakeClock();
        await using var factory = SpoDataLayers.Create(d => d.Default(Definition(), provider, null, o => o.Availability.TimeProvider = clock));

        var result = await factory.CheckAvailabilityAsync();
        factory.Availability().Start();

        Assert.True(result.IsAvailable);
        Assert.False(factory.Availability().IsStarted);
        Assert.Equal(SpoAvailabilityState.Available, await factory.Availability().StartAndWaitAsync());
        Assert.Equal(0, clock.TimerCount);
    }

    private sealed class PlainProvider : ISpoProvider
    {
        public string Name => "Plain";

        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>
        {
            SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints, SpoCapability.TransactionIsolation, SpoCapability.RowLocks,
            SpoCapability.TenantPolicy, SpoCapability.RowPolicy, SpoCapability.FieldPolicy,
        };

        public int MaxIdentifierLength => 63;

        public int MaxParameters => 1000;

        public bool HasConnectionSource => true;

        public ISpoConnection Open() => throw new NotSupportedException();

        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
    }
}
