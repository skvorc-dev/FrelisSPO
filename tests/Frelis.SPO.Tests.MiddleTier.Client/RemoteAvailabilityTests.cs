using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

/// <summary>Card P1.F26.44 (D-185): the remote factory checks and watches the server through the anonymous ping, on a fake clock and a test server.</summary>
public sealed class RemoteAvailabilityTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(120);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        public Fixture(ClientHost host, Action<SpoMiddleTierClientOptions>? configure = null)
        {
            Clock = new FakeClock();
            Handler = new ScriptedHandler(host.Server)
            {
                Before = (route, _, _) => Down && !Gateway
                    ? throw new HttpRequestException("connection refused")
                    : ValueTask.FromResult<HttpResponseMessage?>(Gateway && route == "ping" ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null),
            };
            provider = ClientHost.Client(Handler, o =>
            {
                o.SessionCacheDuration = TimeSpan.Zero; // every ObjectSpace is a real call
                o.Availability = new SpoAvailabilityOptions { TimeProvider = Clock, CheckTimeout = TimeSpan.FromHours(1) };
                configure?.Invoke(o);
            });
            Factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
            Monitor = Factory.Availability();
            Monitor.Changed += (_, e) => Events.Enqueue(e);
        }

        public FakeClock Clock { get; }

        public ScriptedHandler Handler { get; }

        public SpoMiddleTierObjectSpaceFactory Factory { get; }

        public ISpoAvailabilityMonitor Monitor { get; }

        public ConcurrentQueue<SpoAvailabilityChangedEventArgs> Events { get; } = new();

        /// <summary>The server cannot be reached: every request is a refused connection.</summary>
        public volatile bool Down;

        /// <summary>A gateway answers 502 to the ping instead of the server.</summary>
        public volatile bool Gateway;

        public async ValueTask DisposeAsync() => await provider.DisposeAsync();
    }

    [Fact]
    public async Task AReachableServerChecksAsAvailableWithNoTokenAndNoProtocolHeader()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        string?[]? seen = null;
        fixture.Handler.Before = (route, request, _) =>
        {
            if (route == "ping")
                seen = [request.Headers.Authorization?.ToString(), request.Headers.Contains("Spo-Model") ? "model" : null, request.Method.Method, request.Content is null ? null : "body"];
            return ValueTask.FromResult<HttpResponseMessage?>(null);
        };

        var result = await fixture.Factory.CheckAvailabilityAsync();

        Assert.True(result.IsAvailable);
        Assert.Null(result.ErrorCode);
        Assert.Equal(["", "", "GET", ""], (seen ?? []).Select(static s => s ?? ""));
        Assert.Equal(1, fixture.Handler.Count("ping"));
    }

    [Fact]
    public async Task AServerWhoseDatabaseIsDownIsTheCodeOf503NotOfUnreachable()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        fixture.Handler.Before = (route, _, _) => ValueTask.FromResult<HttpResponseMessage?>(route == "ping" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null);

        var result = await fixture.Factory.CheckAvailabilityAsync();

        Assert.False(result.IsAvailable);
        Assert.Equal(SpoMiddleTierClientException.ServerDatabaseUnavailable, result.ErrorCode);
        Assert.Equal("SPO1352", result.ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoAnswerOrAGatewayPageIsUnreachable(bool gateway)
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        fixture.Down = !gateway;
        fixture.Gateway = gateway;

        var result = await fixture.Factory.CheckAvailabilityAsync();

        Assert.False(result.IsAvailable);
        Assert.Equal(SpoMiddleTierClientException.Unreachable, result.ErrorCode);
        Assert.Equal("SPO1244", result.ErrorCode);
    }

    [Fact]
    public async Task AStoppedServerGivesRetryingThenUnavailableAndARestartedOneAvailable()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        fixture.Down = true; // the client app starts while the server is down
        var start = fixture.Clock.GetUtcNow();

        fixture.Monitor.Start();
        await Wait.UntilAsync(() => fixture.Events.Count == 1, "attempt 1");

        Assert.True(fixture.Events.TryPeek(out var first));
        Assert.Equal((SpoAvailabilityState.Retrying, 1, 3, SpoMiddleTierClientException.Unreachable), (first.State, first.Attempt, first.Tries, first.ErrorCode));
        Assert.Equal(start + TimeSpan.FromSeconds(10), first.NextTry);

        await fixture.Clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => fixture.Events.Count == 2, "attempt 2");
        await fixture.Clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(20));
        await Wait.UntilAsync(() => fixture.Events.Count == 3, "attempt 3");
        await fixture.Clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(() => fixture.Events.Count == 4, "unavailable");

        Assert.Equal([SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Unavailable],
            fixture.Events.Select(static e => e.State));
        Assert.Equal(SpoAvailabilityState.Unavailable, fixture.Monitor.State);

        fixture.Down = false; // the server is restarted; the next check at the normal interval finds it
        await fixture.Clock.AdvanceWhenArmedAsync(Interval);
        await Wait.UntilAsync(() => fixture.Events.Count == 5, "available");

        var last = fixture.Events.Last();
        Assert.Equal((SpoAvailabilityState.Available, null), (last.State, last.ErrorCode));
        Assert.Equal(SpoAvailabilityState.Available, fixture.Monitor.State);
        Assert.NotNull(fixture.Monitor.LastSuccess);
        fixture.Monitor.Stop();
    }

    [Fact]
    public async Task ADatabaseDownOnTheServerIsReportedWith1352ByTheMonitor()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        fixture.Handler.Before = (route, _, _) => ValueTask.FromResult<HttpResponseMessage?>(route == "ping" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null);

        fixture.Monitor.Start();
        await Wait.UntilAsync(() => fixture.Events.Count == 1, "attempt 1");

        Assert.True(fixture.Events.TryPeek(out var first));
        Assert.Equal((SpoAvailabilityState.Retrying, "SPO1352"), (first.State, first.ErrorCode));
        fixture.Monitor.Stop();
    }

    [Fact]
    public async Task RealCallsFeedTheState()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        fixture.Monitor.Start();
        await Wait.UntilAsync(() => fixture.Monitor.LastSuccess is not null, "the first check");
        Assert.Equal(SpoAvailabilityState.Available, fixture.Monitor.State);

        // A call that cannot reach the server starts the retries at once, without waiting for the interval.
        fixture.Down = true;
        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await fixture.Factory.CreateObjectSpaceAsync());
        Assert.Equal(SpoMiddleTierClientException.Unreachable, error.Code);
        await Wait.UntilAsync(() => fixture.Events.Count == 1, "the retry started by the call");
        Assert.True(fixture.Events.TryPeek(out var retry));
        Assert.Equal((SpoAvailabilityState.Retrying, 1, SpoMiddleTierClientException.Unreachable), (retry.State, retry.Attempt, retry.ErrorCode));

        // A call that succeeds ends the retries at once.
        fixture.Down = false;
        await using (await fixture.Factory.CreateObjectSpaceAsync())
        {
        }
        await Wait.UntilAsync(() => fixture.Events.Count == 2, "available again");
        Assert.Equal(SpoAvailabilityState.Available, fixture.Events.Last().State);
        Assert.Equal(SpoAvailabilityState.Available, fixture.Monitor.State);
        fixture.Monitor.Stop();
    }

    [Fact]
    public async Task ACommitThatLosesItsAnswerAlsoStartsTheRetries()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        await using var space = await fixture.Factory.CreateObjectSpaceAsync();
        fixture.Monitor.Start();
        await Wait.UntilAsync(() => fixture.Monitor.LastSuccess is not null, "the first check");
        space.CreateObject<ClOrder>().Name = "a";

        fixture.Down = true;
        await Assert.ThrowsAnyAsync<Exception>(async () => await space.CommitChangesAsync());

        await Wait.UntilAsync(() => !fixture.Events.IsEmpty, "the retry started by the commit");
        Assert.Equal(SpoAvailabilityState.Retrying, fixture.Events.First().State);
        fixture.Monitor.Stop();
    }

    [Fact]
    public async Task ACancelledCheckThrowsOperationCanceledException()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        using var already = new CancellationTokenSource();
        await already.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Factory.CheckAvailabilityAsync(cancellationToken: already.Token));

        // Cancelled while the ping is in flight: the caller's cancellation, not an unreachable server and not a failed result.
        using var cancel = new CancellationTokenSource();
        fixture.Handler.Before = async (route, _, token) =>
        {
            if (route != "ping")
                return null;
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Factory.CheckAvailabilityAsync(cancellationToken: cancel.Token));
        Assert.Equal(SpoAvailabilityState.Available, fixture.Monitor.State);
    }

    [Fact]
    public async Task ANamedLayerIsRefusedAndAnUnstartedMonitorHoldsNoTimer()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);

        await Assert.ThrowsAsync<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => fixture.Factory.CheckAvailabilityAsync("archive"));
        Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => fixture.Factory.Availability("archive"));
        Assert.False(fixture.Monitor.IsStarted);
        Assert.Equal(0, fixture.Clock.TimerCount);
        Assert.Equal(0, fixture.Handler.Count("ping"));
    }

    [Fact]
    public async Task TheMonitorIsSharedByEveryScopeAndTheFactoryIsTheOneOfTheInterface()
    {
        await using var host = await ClientHost.StartAsync();
        await using var fixture = new Fixture(host);
        var second = ClientHost.Client(fixture.Handler, o => o.Availability = new SpoAvailabilityOptions { TimeProvider = fixture.Clock });
        await using (second)
        {
            using var scopeA = second.CreateScope();
            using var scopeB = second.CreateScope();

            Assert.Same(scopeA.ServiceProvider.GetRequiredService<ISpoObjectSpaceFactory>().Availability(), scopeB.ServiceProvider.GetRequiredService<ISpoObjectSpaceFactory>().Availability());
            Assert.NotSame(fixture.Monitor, scopeA.ServiceProvider.GetRequiredService<ISpoObjectSpaceFactory>().Availability());
        }
    }
}
