namespace Frelis.SPO.Abstractions.Providers;

/// <summary>What FrankenSPO asks of a provider transaction when it starts one (D-86).</summary>
/// <remarks>Experimental (D-64). Later steps add members; a provider reads the ones it knows.</remarks>
public readonly record struct SpoTransactionStart
{
    /// <summary>Creates the value.</summary>
    /// <param name="lockWait">The longest wait for a lock; zero means no wait.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lockWait"/> is negative (an infinite wait is not offered) or longer than <see cref="int.MaxValue"/> milliseconds.</exception>
    public SpoTransactionStart(TimeSpan lockWait)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lockWait, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lockWait, TimeSpan.FromMilliseconds(int.MaxValue));
        LockWait = lockWait;
    }

    /// <summary>Creates the value with an isolation level.</summary>
    /// <param name="lockWait">The longest wait for a lock; zero means no wait.</param>
    /// <param name="isolation">The isolation level to run at; null for the database's default.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lockWait"/> is negative or longer than <see cref="int.MaxValue"/> milliseconds, or <paramref name="isolation"/> is not a defined level.</exception>
    public SpoTransactionStart(TimeSpan lockWait, ObjectSpace.SpoIsolationLevel? isolation)
        : this(lockWait)
    {
        if (isolation is { } level && !Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(isolation));
        Isolation = isolation;
    }

    /// <summary>The isolation level the transaction must run at (or a stronger one); null for the database's default.</summary>
    /// <remarks>A provider that cannot set a level must refuse the transaction, never start it at another level.</remarks>
    public ObjectSpace.SpoIsolationLevel? Isolation { get; }

    /// <summary>
    /// True for the transaction of a transaction block: every statement in it waits at most <see cref="LockWait"/> for a lock.
    /// False for the transaction of one commit, where the wait applies only to what the database must lock to start it (SQLite's
    /// write lock); a provider then sends no statement for it.
    /// </summary>
    public bool Block { get; init; }

    /// <summary>The longest time the transaction waits for a lock another connection holds; zero means no wait.</summary>
    public TimeSpan LockWait { get; }
}
