namespace Frelis.SPO.Tests.Unit.Availability;

/// <summary>A clock a test moves by hand: timers fire only in <see cref="Advance"/>, so a test has no real wait (card P1.F9.6).</summary>
internal sealed class FakeClock : TimeProvider
{
    private sealed class FakeTimer(FakeClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; private set; }

        public bool Active { get; private set; } = true;

        public string Created { get; } = Environment.StackTrace;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.gate)
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime;
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock.gate)
            {
                Active = false;
                Due = null;
                clock.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private readonly Lock gate = new();
    private readonly List<FakeTimer> timers = [];
    private DateTimeOffset now = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (gate)
            return now;
    }

    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        lock (gate)
            timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>The number of timers that exist: zero when nothing waits on this clock.</summary>
    public int TimerCount
    {
        get
        {
            lock (gate)
                return timers.Count;
        }
    }

    public string Describe()
    {
        lock (gate)
            return string.Join("\n--\n", timers.Select(t => t.Due + " " + t.Created));
    }

    /// <summary>Whether a timer is due exactly <paramref name="span"/> from now.</summary>
    public bool HasTimerIn(TimeSpan span) => CountTimersIn(span) > 0;

    /// <summary>The number of timers due exactly <paramref name="span"/> from now.</summary>
    public int CountTimersIn(TimeSpan span)
    {
        lock (gate)
            return timers.Count(t => t.Due == now + span);
    }

    /// <summary>Moves the clock by <paramref name="span"/> and fires, in order, every timer that falls due.</summary>
    public void Advance(TimeSpan span)
    {
        DateTimeOffset target;
        lock (gate)
            target = now + span;
        while (true)
        {
            FakeTimer? next;
            lock (gate)
            {
                next = timers.Where(t => t.Due is { } due && due <= target).OrderBy(t => t.Due).FirstOrDefault();
                if (next is null)
                {
                    now = target;
                    return;
                }
                now = next.Due!.Value; // Safe: the query kept timers with a due time.
                next.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            next.Fire();
        }
    }

    /// <summary>Waits (in real time, briefly) until the code under test has armed a timer for <paramref name="span"/>, then moves the clock by it.</summary>
    public async Task AdvanceWhenArmedAsync(TimeSpan span)
    {
        await Wait.UntilAsync(() => HasTimerIn(span), $"a timer in {span}");
        Advance(span);
    }
}

internal static class Wait
{
    /// <summary>
    /// How long a test waits for the code under test before it counts as hung. It is no expected duration: the monitor's loop is a
    /// thread-pool work item, and on a busy pool it can start many seconds late. Kept below the blame-hang timeout.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Polls until <paramref name="condition"/> holds; <see cref="Limit"/> only guards against a hung test.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + Limit;
        while (!condition())
        {
            if (DateTime.UtcNow > limit)
                throw new TimeoutException($"Waited for {what}.");
            await Task.Delay(2);
        }
    }
}
