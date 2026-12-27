using Xunit;

namespace Frelis.SPO.Tests;

internal sealed class DeadlineClock : TimeProvider
{
    private long ticks;
    private DeadlineTimer? latestTimer;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, period);
        var timer = new DeadlineTimer(callback, state, Interlocked.Read(ref ticks) + dueTime.Ticks);
        Volatile.Write(ref latestTimer, timer);
        return timer;
    }

    public void Advance(TimeSpan span)
    {
        var now = Interlocked.Add(ref ticks, span.Ticks);
        Volatile.Read(ref latestTimer)?.Fire(now);
    }

    private sealed class DeadlineTimer(TimerCallback callback, object? state, long due) : ITimer
    {
        private int finished;

        internal void Fire(long now)
        {
            if (now >= due && Interlocked.Exchange(ref finished, 1) == 0)
                callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => Interlocked.Exchange(ref finished, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
