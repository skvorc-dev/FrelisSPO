using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The availability check and monitor on a real database (card P1.F9.6, D-185). SQLite reports available and is not watched.</summary>
public abstract class AvailabilityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>The password every connection string of the unreachable case carries; it must appear nowhere.</summary>
    protected const string Marker = "MARKER6F13";

    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<IncludeModule>().Define();

    /// <summary>
    /// A provider whose server cannot be reached (a closed port on the loopback) and what to dispose with it, or null for a provider that is
    /// not watched. Its connection string holds <see cref="Marker"/> as the password.
    /// </summary>
    protected abstract (ISpoProvider Provider, IDisposable? Owner)? UnreachableProvider();

    /// <summary>Whether this provider's layers are watched (PostgreSQL, SQL Server) or not (SQLite).</summary>
    protected abstract bool Watched { get; }

    [ConformanceFact]
    public async Task AReachableDatabaseIsAvailable()
    {
        await using var factory = Db.CreateFactory(Definition());

        var result = await factory.CheckAvailabilityAsync();
        var monitor = factory.Availability();
        var state = await monitor.StartAndWaitAsync();

        Assert.True(result.IsAvailable);
        Assert.Null(result.ErrorCode);
        Assert.Equal(SpoAvailabilityState.Available, state);
        Assert.Equal(SpoAvailabilityState.Available, monitor.State);
        Assert.Equal(Watched, monitor.IsStarted);
    }

    [ConformanceFact]
    public async Task AnUnreachableServerIsUnavailableWithTheErrorCodeAndNoConnectionDetail()
    {
        if (UnreachableProvider() is not var (provider, owner))
            return;
        using var _ = owner;
        var definition = Definition();
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, null,
            o => o.Availability.RetryDelays = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)]));
        var events = new ConcurrentQueue<SpoAvailabilityChangedEventArgs>();
        factory.Availability().Changed += (_, e) => events.Enqueue(e);

        var result = await factory.CheckAvailabilityAsync();
        var state = await factory.Availability().StartAndWaitAsync();

        Assert.False(result.IsAvailable);
        Assert.Equal(SpoModelException.AvailabilityCheckFailed, result.ErrorCode);
        Assert.Equal(SpoAvailabilityState.Unavailable, state);
        Assert.Equal([SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Unavailable],
            events.Select(e => e.State));
        Assert.All(events, e => Assert.Equal(SpoModelException.AvailabilityCheckFailed, e.ErrorCode));
        var text = string.Join(" ", events.Select(e => $"{e.State} {e.Attempt} {e.Tries} {e.NextTry} {e.ErrorCode} {e.LastSuccess}")) + " " + result;
        Assert.DoesNotContain(Marker, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
    }
}
