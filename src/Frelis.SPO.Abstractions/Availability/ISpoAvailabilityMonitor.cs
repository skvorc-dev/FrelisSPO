namespace Frelis.SPO.Abstractions.Availability;

/// <summary>Watches whether the database of one data layer answers, and tells the application when that changes (D-185).</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). Get it from <c>ISpoObjectSpaceFactory.Availability</c>. While available it checks every
/// <see cref="SpoAvailabilityOptions.CheckInterval"/>. On a failure it raises <see cref="Changed"/> at once (attempt 1 of 3, next try in
/// 10 seconds), retries after each delay of <see cref="SpoAvailabilityOptions.RetryDelays"/> and raises the event before each try. After the
/// last failed try the state is <see cref="SpoAvailabilityState.Unavailable"/> and it keeps checking at the interval. The first success
/// raises one <see cref="SpoAvailabilityState.Available"/> change.
/// </para>
/// <para>
/// Real calls count too, once the monitor is started: an ObjectSpace that cannot open its connection because the server is unreachable
/// starts the retries at once, and a successful open while retrying or unavailable makes the state available. A pooled connection that
/// is handed out proves little, so the next check corrects a wrong success. A layer that is not watched (SQLite) is always available and
/// never raises <see cref="Changed"/>. No timer or task exists while the monitor is not started.
/// </para>
/// </remarks>
public interface ISpoAvailabilityMonitor
{
    /// <summary>The current state.</summary>
    SpoAvailabilityState State { get; }

    /// <summary>When a check or a real call last succeeded; null if never.</summary>
    DateTimeOffset? LastSuccess { get; }

    /// <summary>Whether the monitor is running.</summary>
    bool IsStarted { get; }

    /// <summary>Raised when the state changes and before each retry.</summary>
    /// <remarks>
    /// Raised on a thread of the monitor, never on the thread of a database call and never while the monitor holds a lock; events come one at a time, in order.
    /// Keep the handler short, since the next check waits for it. An exception of a handler is ignored.
    /// </remarks>
    event EventHandler<SpoAvailabilityChangedEventArgs>? Changed;

    /// <summary>Starts watching and returns at once; the first check runs in the background. Does nothing when already started, disabled or not watched.</summary>
    void Start();

    /// <summary>Starts watching, runs the first check and its retries, and completes with the state they end in.</summary>
    /// <param name="cancellationToken">Cancels the wait and stops the monitor, if this call started it.</param>
    /// <returns><see cref="SpoAvailabilityState.Available"/>, or <see cref="SpoAvailabilityState.Unavailable"/> after the last retry failed. The monitor keeps watching.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    /// <remarks>If the monitor itself fails (its clock throws, say), the wait ends with that exception and the monitor is no longer started.</remarks>
    Task<SpoAvailabilityState> StartAndWaitAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops watching; the state stays as it is. It can be started again.</summary>
    void Stop();
}
