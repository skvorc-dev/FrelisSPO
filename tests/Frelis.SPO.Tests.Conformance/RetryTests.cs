using System.Diagnostics.Metrics;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The retry of whole reads after a transient error (card P1.F23.6, D-120 (2); the retry of commits is in <see cref="CommitRetryTests"/>). The failure is injected where
/// a typed read would throw it, with the real error type of the provider; the clock is injected, so no test sleeps: its timers fire at once and the time moves by the delay.
/// </summary>
public abstract class RetryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>The provider's error for a connection that dropped in the middle of a statement.</summary>
    protected abstract Exception LostConnection();

    // A clock whose timers fire at once on the pool and move the time by what they were asked to wait; Hold keeps them from firing.
    private sealed class InstantClock : TimeProvider
    {
        private long ticks;

        public List<TimeSpan> Delays { get; } = [];

        public bool Hold { get; set; }

        public event Action? Asked;

        public override long GetTimestamp() => Interlocked.Read(ref ticks);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (Delays)
                Delays.Add(dueTime);
            Asked?.Invoke();
            if (!Hold)
            {
                Interlocked.Add(ref ticks, dueTime.Ticks);
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Rig : IDisposable
    {
        public InstantClock Clock { get; } = new();

        public int Reads;
        public int Failures; // reads that still fail; int.MaxValue fails them all
        public Func<Exception> Error = null!;
        public ISpoObjectSpaceFactory Factory = null!;

        public void Dispose() => Factory.Dispose();
    }

    private Rig NewRig(Action<SpoDataLayerOptions>? configure = null)
    {
        var rig = new Rig();
        rig.Error = LostConnection;
        var definition = new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(rig.Clock).Define();
        var provider = CommitFaultProvider.Wrap(Db.CreateProvider(), onRows: (_, _) => { }); // makes the connection the typed row connection
        provider.OnRead = () =>
        {
            Interlocked.Increment(ref rig.Reads);
            var left = Volatile.Read(ref rig.Failures);
            if (left <= 0)
                return;
            if (left != int.MaxValue)
                Interlocked.Decrement(ref rig.Failures);
            throw rig.Error();
        };
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        rig.Factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => configure?.Invoke(o)));
        using var seed = rig.Factory.CreateObjectSpace();
        var person = seed.CreateObject<Person>();
        person.Name = "ann";
        person.Joined = DateTimeOffset.UnixEpoch;
        seed.CommitChanges();
        rig.Reads = 0;
        return rig;
    }

    [ConformanceFact]
    public void AReadThatFailsTransientlyOnceSucceedsOnTheRetryAndPausesOnTheClock()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(200)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = 1;

        var rows = space.Query<Person>().ToList();

        Assert.Single(rows);
        Assert.Equal("ann", rows[0].Name);
        Assert.Equal(2, rig.Reads);
        var pause = Assert.Single(rig.Clock.Delays);
        Assert.InRange(pause, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200));
    }

    [ConformanceFact]
    public async Task TheAsyncReadsAreRetriedToo()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(200)));
        using var space = rig.Factory.CreateObjectSpace();
        var id = space.Query<Person>().Select(p => p.Id).ToList().Single();
        space.Dispose();

        using var again = rig.Factory.CreateObjectSpace();
        rig.Reads = 0;
        rig.Failures = 1;
        Assert.Single(await again.Query<Person>().ToListAsync());
        Assert.Equal(2, rig.Reads);

        rig.Reads = 0;
        rig.Failures = 1;
        Assert.NotNull(await again.FindObjectAsync<Person>(p => p.Name == "ann"));
        Assert.Equal(2, rig.Reads);

        using var third = rig.Factory.CreateObjectSpace();
        rig.Reads = 0;
        rig.Failures = 1;
        Assert.NotNull(await third.GetObjectByKeyAsync<Person>(id));
        Assert.Equal(2, rig.Reads);
    }

    [ConformanceFact]
    public void ARetryOpensANewConnectionAndDropsTheFailedOne()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(10)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = 2;

        var found = space.FindObject<Person>(p => p.Name == "ann");

        Assert.NotNull(found);
        Assert.Equal(3, rig.Reads);
        Assert.Equal(2, rig.Clock.Delays.Count);
    }

    [ConformanceFact]
    public void RetryIsOffByDefaultAndATransientErrorSurfacesAtOnce()
    {
        using var rig = NewRig();
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = 1;

        Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        Assert.Equal(1, rig.Reads);
        Assert.Empty(rig.Clock.Delays);
    }

    [ConformanceFact]
    public void AfterTheMaximumRetriesTheLastTransientErrorSurfaces()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(2, TimeSpan.FromSeconds(1)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = int.MaxValue;

        var error = Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        Assert.Equal("SPO1260", error.Code);
        Assert.Equal(3, rig.Reads); // the first attempt and two retries
        Assert.Equal(2, rig.Clock.Delays.Count);
        Assert.InRange(rig.Clock.Delays[0], TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
        Assert.InRange(rig.Clock.Delays[1], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)); // doubled
    }

    [ConformanceFact]
    public void TheBackOffNeverExceedsFiveSeconds()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(6, TimeSpan.FromSeconds(3)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = int.MaxValue;

        Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        Assert.Equal(6, rig.Clock.Delays.Count);
        Assert.All(rig.Clock.Delays, d => Assert.True(d <= TimeSpan.FromSeconds(5)));
    }

    [ConformanceFact]
    public void ThePerCallTimeoutCoversAllAttemptsTogether()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(10, TimeSpan.FromSeconds(1)));
        using var space = rig.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Timeout = TimeSpan.FromSeconds(4) });
        rig.Failures = int.MaxValue;

        Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        // The pauses (at least 0.5 s, 1 s, 2 s, ...) stop the retries before the fourth second: far fewer than ten.
        Assert.InRange(rig.Reads, 2, 5);
        Assert.True(rig.Clock.Delays.Aggregate(TimeSpan.Zero, (sum, d) => sum + d) < TimeSpan.FromSeconds(4));
    }

    [ConformanceFact]
    public async Task CancellingDuringTheBackOffStopsTheRetries()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromSeconds(1)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Clock.Hold = true; // the pause never ends by itself
        using var cts = new CancellationTokenSource();
        var paused = new TaskCompletionSource();
        rig.Clock.Asked += () => paused.TrySetResult();
        rig.Failures = int.MaxValue;

        var call = space.Query<Person>().ToListAsync(cts.Token);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(1, rig.Reads);
    }

    [ConformanceFact]
    public void ACancelledCallIsNotRetried()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(100)));
        using var space = rig.Factory.CreateObjectSpace();
        using var cts = new CancellationTokenSource();
        rig.Failures = int.MaxValue;
        rig.Error = () =>
        {
            cts.Cancel();
            return LostConnection();
        };

        try
        {
            space.Query<Person>().ToListAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception failure) when (failure is SpoTransientException or OperationCanceledException)
        {
        }

        Assert.Equal(1, rig.Reads);
        Assert.Empty(rig.Clock.Delays);
    }

    [ConformanceFact]
    public void NothingIsRetriedInsideATransactionBlock()
    {
        using var rig = NewRig(o => o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(100)));
        using var space = rig.Factory.CreateObjectSpace();
        rig.Failures = 1;

        Assert.Throws<SpoTransientException>(() => space.ExecuteInTransaction(_ => space.Query<Person>().ToList()));

        Assert.Equal(1, rig.Reads);
        Assert.Empty(rig.Clock.Delays);
    }

    [ConformanceFact]
    public void EachRetryCountsOnTheInstrumentAndWarnsOnceWithoutTheErrorText()
    {
        var counted = 0L;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SpoMetrics.MeterName && instrument.Name == "spo.retry.attempts")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref counted, value));
        listener.Start();
        var messages = new List<(SpoTraceEvent Id, string Text)>();
        using var rig = NewRig(o =>
        {
            o.RetryOnTransientError(3, TimeSpan.FromMilliseconds(100));
            o.Trace = new Trace(messages);
        });
        using var space = rig.Factory.CreateObjectSpace();
        rig.Error = () => new InvalidOperationException("not used"); // replaced below by the provider's own error
        rig.Error = LostConnection;
        rig.Failures = 2;

        _ = space.Query<Person>().ToList();

        Assert.Equal(2, Interlocked.Read(ref counted));
        var warnings = messages.Where(m => m.Id == SpoTraceEvent.RetryAttempt).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("SPO1260", warnings[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-driver-text", warnings[0].Text, StringComparison.Ordinal);
    }

    private sealed class Trace(List<(SpoTraceEvent Id, string Text)> messages) : ISpoTrace
    {
        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
        }

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
            lock (messages)
                messages.Add((id, message));
        }
    }
}
