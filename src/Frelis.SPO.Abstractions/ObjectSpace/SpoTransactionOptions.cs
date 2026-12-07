namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The options of one transaction block, passed to <c>ExecuteInTransaction</c> (D-86).</summary>
/// <remarks>
/// Immutable: set the properties when the object is created. A property left unset means the default of the model.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoTransactionOptions
{
    private readonly TimeSpan? lockWait;

    /// <summary>
    /// The longest time a statement of the block waits for a lock another connection holds; null means the model's lock wait
    /// (10 seconds unless the model was built with <c>UseLockWait</c>). Zero means no wait.
    /// </summary>
    /// <remarks>
    /// PostgreSQL and SQL Server set it for the block's transaction (<c>lock_timeout</c>, <c>LOCK_TIMEOUT</c>) and put the
    /// session's own value back when the block ends; PostgreSQL, where 0 would mean "for ever", waits one millisecond for a wait
    /// of zero. SQLite waits here for the database write lock, which a block takes when it starts; its shortest wait is one second.
    /// On a block inside a block the value has no effect: the outer block's transaction is already running.
    /// </remarks>
    /// <exception cref="ArgumentException">The value is <see cref="Timeout.InfiniteTimeSpan"/> or another negative time, or longer than <see cref="int.MaxValue"/> milliseconds: a wait is always bounded.</exception>
    public TimeSpan? LockWait
    {
        get => lockWait;
        init
        {
            if (value is { } wait)
                ThrowIfUnbounded(wait, nameof(value));
            lockWait = value;
        }
    }

    private readonly int retries;

    /// <summary>
    /// How many more times the block is run when it ends with a transient lock error
    /// (<c>SpoTransientLockException</c>: a lock wait that ran out, a deadlock, a serialization failure) or a transient cloud or
    /// connection error (<c>SpoTransientException</c>) before the commit; 0, the default, is never.
    /// </summary>
    /// <remarks>
    /// <para>Before a new run the transaction is rolled back, the ObjectSpace's unsaved changes are discarded (as by
    /// <c>Rollback()</c>), and a short pause follows (about 50, 150 and 400 milliseconds, a little different each time). The block
    /// sees which run it is in <see cref="ISpoTransactionScope.Attempt"/>. After the last run the last error is thrown.</para>
    /// <para>The block must be safe to run again: whatever it does outside the database (a message it sends, a counter it keeps)
    /// happens once per run. An object that was loaded before the block keeps the values it was loaded with; a block that depends
    /// on its row reads it inside the block (<c>GetForUpdate</c> refreshes an unchanged object). Because unsaved changes are discarded, the ObjectSpace must have none when the block starts (SPO1117).
    /// Only the outermost block of a transaction FrankenSPO opens may set it (SPO1111 otherwise). A cancellation, a commit whose
    /// outcome is unknown (SPO1014) and every other error are never retried.</para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int Retries
    {
        get => retries;
        init
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), Resources.AbstractionsMessages.RetriesNegative);
            retries = value;
        }
    }

    /// <summary>The isolation level of the block's transaction; null means the database's default (D-61).</summary>
    /// <remarks>
    /// Only the outermost block of a transaction FrankenSPO opens may set it: on a block inside a block, and on an ObjectSpace that
    /// runs in the application's own transaction, a level is refused (SPO1111), because that transaction is already running.
    /// A provider that cannot set a level refuses the block (SPO1001). No transaction opens in either case.
    /// </remarks>
    public SpoIsolationLevel? Isolation { get; init; }

    // Refuses a lock wait that is not a bounded time: negative (the infinite wait among them) or longer than <see cref="int.MaxValue"/> milliseconds.
    internal static void ThrowIfUnbounded(TimeSpan lockWait, string? parameterName)
    {
        if (lockWait < TimeSpan.Zero || lockWait > TimeSpan.FromMilliseconds(int.MaxValue))
            throw new ArgumentException(Resources.AbstractionsMessages.LockWaitUnbounded, parameterName);
    }
}
