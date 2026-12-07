namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>How long one <c>GetForUpdate</c> waits for a row another transaction has locked (D-86).</summary>
/// <remarks>
/// A wait is always bounded. Without one, the call waits the lock wait of its transaction block (or of the model). A
/// <see cref="TimeSpan"/> converts to it. SQLite has no row locks, so the value has no effect there. Experimental (D-64).
/// </remarks>
public readonly record struct SpoLockWait
{
    /// <summary>Creates a wait.</summary>
    /// <param name="time">The longest wait; zero means no wait: the call fails at once when the row is locked.</param>
    /// <exception cref="ArgumentException"><paramref name="time"/> is <see cref="Timeout.InfiniteTimeSpan"/> or another negative time, or longer than <see cref="int.MaxValue"/> milliseconds.</exception>
    public SpoLockWait(TimeSpan time)
    {
        SpoTransactionOptions.ThrowIfUnbounded(time, nameof(time));
        Time = time;
    }

    /// <summary>The longest wait; zero for <see cref="NoWait"/>.</summary>
    public TimeSpan Time { get; }

    /// <summary>No wait at all: the call fails at once when the row is locked.</summary>
    public static SpoLockWait NoWait => default;

    /// <summary>Whether this is <see cref="NoWait"/>.</summary>
    public bool IsNoWait => Time == TimeSpan.Zero;

    /// <summary>
    /// The wait in whole milliseconds, at least 1 and at most <see cref="int.MaxValue"/>: what a database is told. A wait shorter
    /// than a millisecond is one millisecond; <see cref="NoWait"/> has no milliseconds and is asked for by its own clause.
    /// </summary>
    /// <exception cref="InvalidOperationException">This is <see cref="NoWait"/>.</exception>
    public long Milliseconds => IsNoWait
        ? throw new InvalidOperationException()
        : Math.Clamp((long)Math.Ceiling(Time.TotalMilliseconds), 1L, int.MaxValue);

    /// <summary>A time as a wait; zero is <see cref="NoWait"/>.</summary>
    /// <param name="time">The longest wait.</param>
    public static implicit operator SpoLockWait(TimeSpan time) => new(time);
}
