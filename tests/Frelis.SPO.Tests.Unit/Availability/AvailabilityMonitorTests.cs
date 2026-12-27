using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Core.Availability;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Availability;

/// <summary>The availability monitor on a fake clock and a fake check (card P1.F9.6, D-185): the schedule, the real-call feed, one check at a time, no timer when idle.</summary>
[Collection(AvailabilityCollection.Name)]
public sealed class AvailabilityMonitorTests
{
    private const string Code = "SPO1350";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(120);

    /// <summary>A check a test steers: it answers ok or failed, counts its calls, and can be held.</summary>
    private sealed class FakeCheck
    {
        private int calls;

        public volatile bool Ok;

        public int Calls => Volatile.Read(ref calls);

        public TaskCompletionSource<bool>? Hold { get; set; }

        public async ValueTask<SpoAvailabilityResult> RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            if (Hold is { } hold)
                await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return Ok ? new SpoAvailabilityResult(true, null, TimeSpan.Zero) : new SpoAvailabilityResult(false, Code, TimeSpan.Zero);
        }
    }

    private static (SpoAvailabilityMonitor Monitor, FakeClock Clock, FakeCheck Check, ConcurrentQueue<SpoAvailabilityChangedEventArgs> Events) Create(
        Action<SpoAvailabilityOptions>? configure = null, bool ok = false)
    {
        var clock = new FakeClock();
        var check = new FakeCheck { Ok = ok };
        // A long timeout, so only the tests of the timeout meet it.
        var options = new SpoAvailabilityOptions { TimeProvider = clock, CheckTimeout = TimeSpan.FromHours(1) };
        configure?.Invoke(options);
        var monitor = new SpoAvailabilityMonitor(check.RunAsync, options, Code);
        var events = new ConcurrentQueue<SpoAvailabilityChangedEventArgs>();
        monitor.Changed += (_, e) => events.Enqueue(e);
        return (monitor, clock, check, events);
    }

    [Fact]
    public async Task AFailureFollowsTheScheduleThenUnavailableThenOneAvailable()
    {
        var (monitor, clock, check, events) = Create();
        var start = clock.GetUtcNow();
        monitor.Start();

        await Wait.UntilAsync(() => events.Count == 1, "attempt 1");
        Assert.True(events.TryPeek(out var first));
        Assert.Equal((SpoAvailabilityState.Retrying, 1, 3, Code), (first.State, first.Attempt, first.Tries, first.ErrorCode));
        Assert.Equal(start + TimeSpan.FromSeconds(10), first.NextTry);

        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => events.Count == 2, "attempt 2");
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(20));
        await Wait.UntilAsync(() => events.Count == 3, "attempt 3");
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(() => events.Count == 4, "unavailable");

        var all = events.ToArray();
        Assert.Equal([SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Unavailable], all.Select(e => e.State));
        Assert.Equal([1, 2, 3, 0], all.Select(e => e.Attempt));
        Assert.Equal(start + TimeSpan.FromSeconds(30), all[1].NextTry);
        Assert.Equal(start + TimeSpan.FromSeconds(60), all[2].NextTry);
        Assert.Equal(SpoAvailabilityState.Unavailable, monitor.State);
        Assert.Equal(4, check.Calls);

        // Unavailable: a check every 120 s, and no further event while it keeps failing.
        for (var i = 1; i <= 3; i++)
        {
            await clock.AdvanceWhenArmedAsync(Interval);
            await Wait.UntilAsync(() => check.Calls == 4 + i, "a check");
        }
        await Wait.UntilAsync(() => clock.HasTimerIn(Interval), "the next wait");
        Assert.Equal(4, events.Count);

        check.Ok = true;
        await clock.AdvanceWhenArmedAsync(Interval);
        await Wait.UntilAsync(() => events.Count == 5, "available");
        var last = events.Last();
        Assert.Equal((SpoAvailabilityState.Available, 0, null), (last.State, last.Attempt, last.ErrorCode));
        Assert.NotNull(last.LastSuccess);
        Assert.Equal(SpoAvailabilityState.Available, monitor.State);

        // Available again: the next check is at the interval, and nothing more is raised.
        await clock.AdvanceWhenArmedAsync(Interval);
        await Wait.UntilAsync(() => check.Calls == 9, "the check while available");
        Assert.Equal(5, events.Count);
        monitor.Dispose();
    }

    [Fact]
    public void RetryDelaysAreValidatedReadOnlySnapshots()
    {
        var options = new SpoAvailabilityOptions();
        var defaultDelays = Assert.IsAssignableFrom<IList<TimeSpan>>(options.RetryDelays);
        Assert.Throws<NotSupportedException>(() => defaultDelays[0] = TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(10), new SpoAvailabilityOptions().RetryDelays[0]);

        var delays = new[] { TimeSpan.FromSeconds(2) };
        options.RetryDelays = delays;
        delays[0] = TimeSpan.Zero;
        Assert.Equal(TimeSpan.FromSeconds(2), options.RetryDelays[0]);
        var configuredDelays = Assert.IsAssignableFrom<IList<TimeSpan>>(options.RetryDelays);
        Assert.Throws<NotSupportedException>(() => configuredDelays[0] = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.RetryDelays = delays);
        Assert.Same(configuredDelays, options.RetryDelays);
    }

    [Fact]
    public async Task ACustomIntervalDelaysAndTriesAreHonoured()
    {
        var (monitor, clock, check, events) = Create(o =>
        {
            o.CheckInterval = TimeSpan.FromSeconds(7);
            o.RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];
        }, ok: true);
        monitor.Start();
        await Wait.UntilAsync(() => check.Calls == 1, "the first check");
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(7));
        await Wait.UntilAsync(() => check.Calls == 2, "a check at the custom interval");
        Assert.Empty(events);

        check.Ok = false;
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(7));
        await Wait.UntilAsync(() => events.Count == 1, "attempt 1");
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => events.Count == 2, "attempt 2");
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(2));
        await Wait.UntilAsync(() => events.Count == 3, "unavailable");

        var all = events.ToArray();
        Assert.Equal([SpoAvailabilityState.Retrying, SpoAvailabilityState.Retrying, SpoAvailabilityState.Unavailable], all.Select(e => e.State));
        Assert.All(all, e => Assert.Equal(2, e.Tries));
        monitor.Dispose();
    }

    [Fact]
    public async Task NoRetryDelaysMakeTheFirstFailureUnavailable()
    {
        var (monitor, _, _, events) = Create(o => o.RetryDelays = []);
        monitor.Start();
        await Wait.UntilAsync(() => events.Count == 1, "unavailable");
        Assert.Equal(SpoAvailabilityState.Unavailable, events.Single().State);
        monitor.Dispose();
    }

    // Card P1.F9.15: the first event with no retry delays needs no timer, clock step or signal, only the loop's work item; no start may lose it.
    [Fact]
    public async Task ManyStartsWithNoRetryDelaysEachRaiseTheirOneEvent()
    {
        const int Starts = 1000;
        const int Together = 50;
        for (var done = 0; done < Starts; done += Together)
        {
            var batch = Enumerable.Range(0, Together).Select(_ => Create(o => o.RetryDelays = [])).ToArray();
            // StartAndWaitAsync ends when the first cycle does, and the event is raised before that, so no polling is needed.
            var states = await Task.WhenAll(batch.Select(m => m.Monitor.StartAndWaitAsync())).WaitAsync(Wait.Limit);
            Assert.All(states, s => Assert.Equal(SpoAvailabilityState.Unavailable, s));
            Assert.All(batch, m => Assert.Equal(SpoAvailabilityState.Unavailable, Assert.Single(m.Events).State));
            Assert.All(batch, m => m.Monitor.Dispose());
        }
    }

    // The same through Start, Stop and Start again on one monitor: a restart waits for the loop before it and must still run.
    // On the real clock: quick restarts run one loop on top of another's completion, and the stack FakeClock records per timer
    // then grows with every restart.
    [Fact]
    public async Task RestartsWithNoRetryDelaysAlwaysReachTheFirstCycle()
    {
        var check = new FakeCheck();
        var monitor = new SpoAvailabilityMonitor(check.RunAsync, new SpoAvailabilityOptions { CheckTimeout = TimeSpan.FromHours(1), RetryDelays = [] }, Code);
        var events = new ConcurrentQueue<SpoAvailabilityChangedEventArgs>();
        monitor.Changed += (_, e) => events.Enqueue(e);
        for (var i = 0; i < 1000; i++)
        {
            monitor.Start();
            monitor.Stop();
            Assert.Equal(SpoAvailabilityState.Unavailable, await monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
            monitor.Stop();
        }
        monitor.Dispose();
        await monitor.Completion.WaitAsync(Wait.Limit);
        Assert.True(check.Calls >= 1000, $"{check.Calls} checks for 1000 awaited starts");
        // The state stays unavailable across restarts, so the one change is the one event.
        Assert.Single(events);
    }

    [Fact]
    public async Task AFailingRealCallStartsTheRetriesAtOnceAndASuccessfulOneEndsThem()
    {
        var (monitor, clock, check, events) = Create(ok: true);
        monitor.Start();
        await Wait.UntilAsync(() => check.Calls == 1 && clock.HasTimerIn(Interval), "the first check");

        monitor.ReportFailure(Code);
        await Wait.UntilAsync(() => events.Count == 1, "attempt 1 from the real call");
        Assert.Equal(1, events.Single().Attempt);
        Assert.Equal(1, check.Calls);

        // While retrying, another failure adds nothing.
        monitor.ReportFailure(Code);
        await Task.Delay(50);
        Assert.Single(events);

        monitor.ReportSuccess();
        await Wait.UntilAsync(() => events.Count == 2, "available from the real call");
        Assert.Equal(SpoAvailabilityState.Available, events.Last().State);
        Assert.Equal(SpoAvailabilityState.Available, monitor.State);
        monitor.Dispose();
    }

    [Fact]
    public async Task RealCallsAreIgnoredWhileTheMonitorIsNotStarted()
    {
        var (monitor, clock, check, events) = Create();
        monitor.ReportFailure(Code);
        monitor.ReportSuccess();
        await Task.Delay(30);
        Assert.Empty(events);
        Assert.Equal(0, check.Calls);
        Assert.Equal(0, clock.TimerCount);
        Assert.Equal(SpoAvailabilityState.Available, monitor.State);
        monitor.Dispose();
    }

    [Fact]
    public async Task NoTimerOrTaskExistsUntilStartedAndNoneAfterDispose()
    {
        var (monitor, clock, _, _) = Create();
        Assert.Equal(0, clock.TimerCount);
        Assert.False(monitor.IsStarted);

        monitor.Start();
        await Wait.UntilAsync(() => clock.TimerCount > 0, "the loop's wait");
        Assert.True(monitor.IsStarted);

        monitor.Dispose();
        await monitor.Completion.WaitAsync(Wait.Limit);
        await Wait.UntilAsync(() => clock.TimerCount == 0, "every timer gone " + clock.Describe());
        Assert.False(monitor.IsStarted);
    }

    [Fact]
    public async Task StopEndsTheLoopAndItCanStartAgain()
    {
        var (monitor, clock, check, events) = Create(ok: true);
        monitor.Start();
        await Wait.UntilAsync(() => check.Calls == 1 && clock.HasTimerIn(Interval), "the first check");
        monitor.Stop();
        await monitor.Completion.WaitAsync(Wait.Limit);
        Assert.Equal(0, clock.TimerCount);

        monitor.Start();
        await Wait.UntilAsync(() => check.Calls == 2, "a check after the restart");
        Assert.Empty(events);
        monitor.Dispose();
    }

    [Fact]
    public async Task OneCheckRunsAtATimeForTheLoopAndManualChecks()
    {
        var (monitor, _, check, _) = Create(ok: true);
        check.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = monitor.CheckAsync(CancellationToken.None);
        var second = monitor.CheckAsync(CancellationToken.None);
        monitor.Start();
        await Wait.UntilAsync(() => check.Calls >= 1, "the check to start");
        await Task.Delay(50);
        Assert.Equal(1, check.Calls);

        check.Hold.SetResult(true);
        Assert.True((await first).IsAvailable);
        Assert.True((await second).IsAvailable);
        Assert.Equal(1, check.Calls);
        monitor.Dispose();
    }

    [Fact]
    public async Task ACancelledManualCheckThrowsAndTheSharedCheckGoesOn()
    {
        var (monitor, _, check, _) = Create(ok: true);
        check.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var cancelled = monitor.CheckAsync(cts.Token);
        await Wait.UntilAsync(() => check.Calls == 1, "the check to start");
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.CheckAsync(new CancellationToken(true)));

        var other = monitor.CheckAsync(CancellationToken.None);
        check.Hold.SetResult(true);
        Assert.True((await other).IsAvailable);
        monitor.Dispose();
    }

    [Fact]
    public async Task EventsRunOnTheMonitorsThreadAndMayCallBackIntoTheMonitor()
    {
        var (monitor, clock, _, _) = Create();
        var callers = Environment.CurrentManagedThreadId;
        var raisedOn = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stateInHandler = SpoAvailabilityState.Unavailable;
        monitor.Changed += (_, _) =>
        {
            // Reading the state and the clock from the handler would deadlock if the monitor held its lock.
            stateInHandler = monitor.State;
            _ = monitor.LastSuccess;
            _ = monitor.IsStarted;
            raisedOn.TrySetResult(Environment.CurrentManagedThreadId);
        };
        monitor.Start();
        var thread = await raisedOn.Task.WaitAsync(Wait.Limit);
        Assert.NotEqual(callers, thread);
        Assert.Equal(SpoAvailabilityState.Retrying, stateInHandler);
        monitor.Dispose();
        Assert.NotNull(clock);
    }

    [Fact]
    public async Task AHandlerThatThrowsDoesNotStopTheMonitorOrTheOtherHandlers()
    {
        var (monitor, _, _, events) = Create();
        monitor.Changed += (_, _) => throw new InvalidOperationException("handler");
        var later = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, _) => later.TrySetResult();
        monitor.Start();
        await later.Task.WaitAsync(Wait.Limit);
        Assert.Single(events);
        monitor.Dispose();
    }

    [Fact]
    public async Task StartAndWaitAsyncCompletesWithTheStateTheFirstCycleEndsIn()
    {
        var (monitor, clock, check, _) = Create();
        var start = monitor.StartAndWaitAsync();
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(10));
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(20));
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(SpoAvailabilityState.Unavailable, await start.WaitAsync(Wait.Limit));
        Assert.Equal(4, check.Calls);
        monitor.Dispose();

        var (healthy, _, _, events) = Create(ok: true);
        Assert.Equal(SpoAvailabilityState.Available, await healthy.StartAndWaitAsync().WaitAsync(Wait.Limit));
        Assert.Empty(events);
        healthy.Dispose();
    }

    [Fact]
    public async Task CancellingStartAndWaitAsyncStopsTheWaitAndTheMonitor()
    {
        var (monitor, clock, _, _) = Create();
        using var cts = new CancellationTokenSource();
        var start = monitor.StartAndWaitAsync(cts.Token);
        await Wait.UntilAsync(() => clock.HasTimerIn(TimeSpan.FromSeconds(10)), "the first retry wait");
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        await monitor.Completion.WaitAsync(Wait.Limit);
        Assert.False(monitor.IsStarted);
        await Wait.UntilAsync(() => clock.TimerCount == 0, "every timer gone");
        monitor.Dispose();
    }

    [Fact]
    public async Task ACheckThatTakesLongerThanTheTimeoutHasFailedEvenIfItIgnoresItsToken()
    {
        var clock = new FakeClock();
        var options = new SpoAvailabilityOptions { TimeProvider = clock, CheckTimeout = TimeSpan.FromSeconds(5) };
        var never = new TaskCompletionSource<SpoAvailabilityResult>();
        var monitor = new SpoAvailabilityMonitor(_ => new ValueTask<SpoAvailabilityResult>(never.Task), options, Code);
        var pending = monitor.CheckAsync(CancellationToken.None);
        await Wait.UntilAsync(() => clock.HasTimerIn(TimeSpan.FromSeconds(5)), "the check timeout");
        clock.Advance(TimeSpan.FromSeconds(5));
        var result = await pending.WaitAsync(Wait.Limit);
        Assert.False(result.IsAvailable);
        Assert.Equal(Code, result.ErrorCode);
        monitor.Dispose();
    }

    [Fact]
    public async Task ATextInAnExceptionOfTheCheckNeverReachesAResultOrAnEvent()
    {
        const string Marker = "MARKER7C21";
        var clock = new FakeClock();
        var options = new SpoAvailabilityOptions { TimeProvider = clock, RetryDelays = [] };
        var monitor = new SpoAvailabilityMonitor(_ => throw new InvalidOperationException($"Host=db.internal;Password={Marker}"), options, Code);
        var events = new ConcurrentQueue<SpoAvailabilityChangedEventArgs>();
        monitor.Changed += (_, e) => events.Enqueue(e);

        var result = await monitor.CheckAsync(CancellationToken.None);
        monitor.Start();
        await Wait.UntilAsync(() => !events.IsEmpty, "an event");

        Assert.False(result.IsAvailable);
        Assert.Equal(Code, result.ErrorCode);
        Assert.DoesNotContain(Marker, result.ToString(), StringComparison.Ordinal);
        Assert.All(events, e =>
        {
            Assert.Equal(Code, e.ErrorCode);
            Assert.DoesNotContain(Marker, $"{e.State} {e.ErrorCode} {e.NextTry}", StringComparison.Ordinal);
        });
        monitor.Dispose();
    }

    [Fact]
    public async Task AMonitorWithoutACheckIsAlwaysAvailableAndStartsNothing()
    {
        var clock = new FakeClock();
        var monitor = new SpoAvailabilityMonitor(null, new SpoAvailabilityOptions { TimeProvider = clock }, Code);
        monitor.Start();
        Assert.False(monitor.IsStarted);
        Assert.Equal(SpoAvailabilityState.Available, await monitor.StartAndWaitAsync());
        Assert.True((await monitor.CheckAsync(CancellationToken.None)).IsAvailable);
        Assert.Equal(0, clock.TimerCount);
        monitor.Dispose();
    }

    [Fact]
    public void ADisabledMonitorDoesNotStart()
    {
        var (monitor, clock, check, _) = Create(o => o.Enabled = false);
        monitor.Start();
        Assert.False(monitor.IsStarted);
        Assert.Equal(0, clock.TimerCount);
        Assert.Equal(0, check.Calls);
        monitor.Dispose();
    }

    [Fact]
    public void OptionsRefuseValuesThatAreNotPositive()
    {
        var options = new SpoAvailabilityOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.CheckInterval = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.CheckTimeout = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.Zero]);
        Assert.Equal([10d, 20d, 30d], options.RetryDelays.Select(d => d.TotalSeconds));
        Assert.Equal(120d, options.CheckInterval.TotalSeconds);
    }

    [Fact]
    public void ATimeTooLongForATimerIsRefusedWithTheLimit()
    {
        var options = new SpoAvailabilityOptions();
        var tooLong = TimeSpan.FromDays(100);

        foreach (var set in new Action[] { () => options.CheckInterval = tooLong, () => options.CheckTimeout = tooLong, () => options.RetryDelays = [tooLong] })
            Assert.Contains("49.00:00:00", Assert.Throws<ArgumentOutOfRangeException>(set).Message, StringComparison.Ordinal);

        Assert.Equal(TimeSpan.FromSeconds(120), options.CheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), options.CheckTimeout);
        Assert.Equal(3, options.RetryDelays.Count);
    }

    [Fact]
    public async Task TheLongestAllowedTimesRunOnARealTimer()
    {
        var longest = TimeSpan.FromDays(49);
        var options = new SpoAvailabilityOptions { CheckInterval = longest, CheckTimeout = longest, RetryDelays = [longest] };
        using var monitor = new SpoAvailabilityMonitor(new FakeCheck { Ok = true }.RunAsync, options, Code);

        Assert.Equal(SpoAvailabilityState.Available, await monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
        monitor.Stop();
        await monitor.Completion.WaitAsync(Wait.Limit);
        Assert.Equal(SpoAvailabilityState.Available, await monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
    }

    /// <summary>The system clock, except that a timer of the chosen lengths cannot be made while it is broken.</summary>
    private sealed class BreakingClock(TimeSpan from, TimeSpan to) : TimeProvider
    {
        public volatile bool Broken = true;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            Broken && dueTime > from && dueTime <= to
                ? throw new InvalidOperationException("The clock is broken.")
                : base.CreateTimer(callback, state, dueTime, period);
    }

    [Fact]
    public async Task AFailedLoopStopsTheMonitorAndALaterStartCompletes()
    {
        // The wait for the next check cannot be made: the loop fails after the first check.
        var clock = new BreakingClock(Interval - TimeSpan.FromSeconds(30), Interval);
        var options = new SpoAvailabilityOptions { TimeProvider = clock, CheckInterval = Interval, CheckTimeout = TimeSpan.FromHours(1) };
        using var monitor = new SpoAvailabilityMonitor(new FakeCheck { Ok = true }.RunAsync, options, Code);

        Assert.Equal(SpoAvailabilityState.Available, await monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
        await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.Completion.WaitAsync(Wait.Limit));
        Assert.False(monitor.IsStarted);

        clock.Broken = false;
        monitor.Stop();
        Assert.Equal(SpoAvailabilityState.Available, await monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
        Assert.True(monitor.IsStarted);
    }

    [Fact]
    public async Task AFailureBeforeTheFirstCheckEndsStartWithTheError()
    {
        // The timer of the check timeout cannot be made, so the first check cycle never settles by itself.
        var timeout = TimeSpan.FromHours(1);
        var clock = new BreakingClock(timeout - TimeSpan.FromSeconds(1), timeout);
        var options = new SpoAvailabilityOptions { TimeProvider = clock, CheckInterval = Interval, CheckTimeout = timeout };
        using var monitor = new SpoAvailabilityMonitor(new FakeCheck { Ok = true }.RunAsync, options, Code);

        await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.StartAndWaitAsync().WaitAsync(Wait.Limit));
        await Assert.ThrowsAsync<InvalidOperationException>(() => monitor.Completion.WaitAsync(Wait.Limit));
        Assert.False(monitor.IsStarted);
    }
}
