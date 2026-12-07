namespace Frelis.SPO.Abstractions.Availability;

/// <summary>What <see cref="ISpoAvailabilityMonitor.Changed"/> tells the application (D-185).</summary>
/// <remarks>
/// Experimental (D-64). It holds the error code only: never a connection string, a host name or the driver's message.
/// </remarks>
public sealed class SpoAvailabilityChangedEventArgs : EventArgs
{
    /// <summary>Creates the arguments of one change.</summary>
    /// <param name="state">The new state.</param>
    /// <param name="attempt">The retry that comes next (1 to <paramref name="tries"/>) while <see cref="SpoAvailabilityState.Retrying"/>; otherwise 0.</param>
    /// <param name="tries">The number of retries before the state is <see cref="SpoAvailabilityState.Unavailable"/>.</param>
    /// <param name="nextTry">When the next retry (while retrying) or the next check (while unavailable) is due; null when available.</param>
    /// <param name="errorCode">The error code of the failure that caused the change; null when available.</param>
    /// <param name="lastSuccess">When a check or a real call last succeeded; null if never.</param>
    public SpoAvailabilityChangedEventArgs(SpoAvailabilityState state, int attempt, int tries, DateTimeOffset? nextTry, string? errorCode, DateTimeOffset? lastSuccess)
    {
        State = state;
        Attempt = attempt;
        Tries = tries;
        NextTry = nextTry;
        ErrorCode = errorCode;
        LastSuccess = lastSuccess;
    }

    /// <summary>The new state.</summary>
    public SpoAvailabilityState State { get; }

    /// <summary>The retry that comes next, counted from 1, while <see cref="SpoAvailabilityState.Retrying"/>; otherwise 0.</summary>
    public int Attempt { get; }

    /// <summary>The number of retries before the state is <see cref="SpoAvailabilityState.Unavailable"/>.</summary>
    public int Tries { get; }

    /// <summary>When the next retry (retrying) or the next check (unavailable) is due; null when available.</summary>
    public DateTimeOffset? NextTry { get; }

    /// <summary>The error code of the failure that caused the change; null when available.</summary>
    public string? ErrorCode { get; }

    /// <summary>When a check or a real call last succeeded; null if never.</summary>
    public DateTimeOffset? LastSuccess { get; }
}
