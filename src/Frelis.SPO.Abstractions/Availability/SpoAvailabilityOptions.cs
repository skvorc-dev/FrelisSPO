using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Availability;

/// <summary>How a data layer is checked and watched (D-185). Everything is set in code.</summary>
/// <remarks>
/// Experimental (D-64). Only a layer on PostgreSQL or SQL Server is watched; SQLite is a local file and always reports available.
/// </remarks>
public sealed class SpoAvailabilityOptions
{
    // A timer takes at most about 49.7 days; a round limit below it leaves no rounding at the edge.
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(49);

    private sealed class RetryDelaySnapshot(TimeSpan[] delays) : ReadOnlyCollection<TimeSpan>(delays);

    private static readonly RetryDelaySnapshot DefaultDelays = new([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)]);

    private TimeSpan checkInterval = TimeSpan.FromSeconds(120);
    private TimeSpan checkTimeout = TimeSpan.FromSeconds(5);
    private RetryDelaySnapshot retryDelays = DefaultDelays;

    /// <summary>The time between two checks while the layer is available, and while it is unavailable. 120 seconds by default; at most 49 days.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive, or longer than 49 days.</exception>
    public TimeSpan CheckInterval
    {
        get => checkInterval;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, LongestWait);
            checkInterval = value;
        }
    }

    /// <summary>The longest one check may take; a check that takes longer has failed. 5 seconds by default; at most 49 days.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive, or longer than 49 days.</exception>
    public TimeSpan CheckTimeout
    {
        get => checkTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, LongestWait);
            checkTimeout = value;
        }
    }

    /// <summary>
    /// The waits before the retries after a failure: one retry per entry, so the count is the number of tries. 10, 20 and 30 seconds by
    /// default; each delay is at most 49 days; an empty list makes the first failure <see cref="SpoAvailabilityState.Unavailable"/> at once.
    /// Assigning a list takes a read-only snapshot of its entries.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A delay is not positive, or longer than 49 days.</exception>
    public IReadOnlyList<TimeSpan> RetryDelays
    {
        get => retryDelays;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            // A snapshot created here already owns and validates its buffer. Options copies can share it safely.
            if (value is RetryDelaySnapshot snapshot)
            {
                retryDelays = snapshot;
                return;
            }
            var copy = value.ToArray();
            foreach (var delay in copy)
            {
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, LongestWait);
            }
            retryDelays = new RetryDelaySnapshot(copy);
        }
    }

    /// <summary>False turns the monitor of the layer off: <see cref="ISpoAvailabilityMonitor.Start"/> does nothing and a host does not check at start. True by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The clock of the monitor, for tests; null takes <see cref="System.TimeProvider.System"/>.</summary>
    public TimeProvider? TimeProvider { get; set; }
}
