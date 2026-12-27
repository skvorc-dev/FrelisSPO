using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.44 (D-185): the anonymous ping route answers 200 or 503 with nothing in it, from a database check at most 5 seconds old.</summary>
public sealed class PingRouteTests
{
    private const string Route = "/spo/v1/ping";

    /// <summary>A clock a test moves by hand.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long ticks;

        public override long GetTimestamp() => Volatile.Read(ref ticks);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan span) => Interlocked.Add(ref ticks, span.Ticks);
    }

    /// <summary>A database check a test steers.</summary>
    private sealed class FakeDatabase
    {
        private int calls;

        public volatile bool Up = true;

        public volatile bool Throws;

        public Task? Hold { get; set; }

        public int Calls => Volatile.Read(ref calls);

        public async Task<SpoAvailabilityResult> CheckAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            if (Hold is { } hold)
                await hold.WaitAsync(cancellationToken);
            if (Throws)
                throw new InvalidOperationException("Host=db.internal;Password=secret");
            return Up ? new SpoAvailabilityResult(true, null, TimeSpan.Zero) : new SpoAvailabilityResult(false, "SPO1350", TimeSpan.Zero);
        }
    }

    private static Task<TestServerHost> StartAsync(FakeDatabase database, ManualClock clock, Action? endpointYielded = null) =>
        TestServerHost.StartAsync(services: s => s.AddSingleton(new PingProbe(database.CheckAsync, clock)),
            pipeline: endpointYielded is null ? null : app => app.Use(next => context =>
            {
                // The ping endpoint calls the shared probe before its first incomplete await.
                var pending = next(context);
                endpointYielded();
                return pending;
            }));

    private static async Task AssertNothingRevealedAsync(HttpResponseMessage response)
    {
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        var names = response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // No Server, X-Powered-By, version, content type or name: the cache rule and the empty length only.
        Assert.Subset(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cache-Control", "Content-Length" }, names);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task APingToAHealthyServerIs200WithAnEmptyBodyAndNothingInTheHeaders()
    {
        await using var host = await TestServerHost.StartAsync();

        // The real path: the factory's own check; SQLite is a local file and always answers.
        using var response = await host.Client.GetAsync(Route);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await AssertNothingRevealedAsync(response);
    }

    [Fact]
    public async Task APingWhenTheDatabaseDoesNotAnswerIs503WithAnEmptyBodyAndNothingInTheHeaders()
    {
        var database = new FakeDatabase { Up = false };
        await using var host = await StartAsync(database, new ManualClock());

        using var response = await host.Client.GetAsync(Route);

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await AssertNothingRevealedAsync(response);
    }

    [Fact]
    public async Task ACheckThatThrowsIs503AndItsTextNeverLeaves()
    {
        var database = new FakeDatabase { Throws = true };
        await using var host = await StartAsync(database, new ManualClock());

        using var response = await host.Client.GetAsync(Route);

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await AssertNothingRevealedAsync(response);
    }

    [Fact]
    public async Task ThePingNeedsNoCredentialAndAnExpiredOneGetsTheSamePlainAnswer()
    {
        await using var host = await TestServerHost.StartAsync();

        using var anonymous = await host.Client.GetAsync(Route);
        using var expired = new HttpRequestMessage(HttpMethod.Get, Route);
        expired.Headers.Add("Test-Expired", "1");
        expired.Headers.Add("Test-User", "u1");
        using var answer = await host.Client.SendAsync(expired);

        Assert.Equal(System.Net.HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        await AssertNothingRevealedAsync(answer);
    }

    [Fact]
    public async Task AnAuthorizationRequirementOnTheGroupDoesNotApplyToThePing()
    {
        var (app, path) = TestServerHost.Build(services: s => s.AddAuthorization());
        try
        {
            await using var host = app;
            host.UseAuthorization();
            host.MapSpoMiddleTier("/spo").RequireAuthorization();
            await host.StartAsync();
            try
            {
                using var client = host.GetTestClient();
                using var ping = await client.GetAsync(Route);
                using var session = await client.PostAsync("/spo/v1/session", new StringContent("{}"));

                Assert.Equal(System.Net.HttpStatusCode.OK, ping.StatusCode);
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, session.StatusCode);
            }
            finally
            {
                await host.StopAsync();
            }
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
                File.Delete(file);
        }
    }

    [Fact]
    public async Task TwoPingsWithinFiveSecondsRunOneDatabaseCheck()
    {
        var database = new FakeDatabase();
        var clock = new ManualClock();
        await using var host = await StartAsync(database, clock);

        using (await host.Client.GetAsync(Route))
        {
        }
        clock.Advance(TimeSpan.FromSeconds(4));
        database.Up = false; // the database fails, but the answer is still the cached one
        using var second = await host.Client.GetAsync(Route);

        Assert.Equal(System.Net.HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, database.Calls);

        clock.Advance(TimeSpan.FromSeconds(1));
        using var third = await host.Client.GetAsync(Route);

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, third.StatusCode);
        Assert.Equal(2, database.Calls);
    }

    [Fact]
    public async Task PingsWhileACheckIsRunningShareThatOneCheck()
    {
        const int requestCount = 20;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = requestCount;
        var database = new FakeDatabase { Hold = release.Task };
        await using var host = await StartAsync(database, new ManualClock(), () =>
        {
            if (Interlocked.Decrement(ref remaining) == 0)
                arrived.TrySetResult();
        });
        var pings = Enumerable.Range(0, requestCount).Select(_ => host.Client.GetAsync(Route)).ToArray();
        try
        {
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, database.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
        var answers = await Task.WhenAll(pings).WaitAsync(TimeSpan.FromSeconds(10));
        foreach (var answer in answers)
        {
            using (answer)
                Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        }
    }

    [Fact]
    public async Task APingThatTheCallerCancelsLeavesTheSharedCheckToTheOthers()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = 2;
        var database = new FakeDatabase { Hold = release.Task };
        await using var host = await StartAsync(database, new ManualClock(), () =>
        {
            if (Interlocked.Decrement(ref remaining) == 0)
                arrived.TrySetResult();
        });
        using var cancel = new CancellationTokenSource();

        var cancelled = host.Client.GetAsync(Route, cancel.Token);
        var other = host.Client.GetAsync(Route);
        try
        {
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.TrySetResult();
        }

        using var answer = await other.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(1, database.Calls);
    }

    [Fact]
    public async Task OtherMethodsAndOtherRoutesAreNotThePing()
    {
        await using var host = await TestServerHost.StartAsync();

        using var post = await host.Client.PostAsync(Route, new StringContent("{}"));
        using var unknown = await host.Client.GetAsync("/spo/v1/pong");

        Assert.NotEqual(System.Net.HttpStatusCode.OK, post.StatusCode);
        Assert.NotEqual(System.Net.HttpStatusCode.OK, unknown.StatusCode);
    }
}
