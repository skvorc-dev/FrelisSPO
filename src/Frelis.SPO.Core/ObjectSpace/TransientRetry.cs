using System.Diagnostics.CodeAnalysis;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The retry settings of a data layer for transient errors (card P1.F23.6): how often a whole read or a whole commit may be tried again and the
/// first back-off. Off when the layer did not ask for it.
/// </summary>
/// <remarks>The back-off is exponential with jitter and never longer than <see cref="MaxDelay"/>.</remarks>
internal sealed record TransientRetryPolicy(int MaxRetries, TimeSpan BaseDelay)
{
    /// <summary>The longest single pause between two attempts.</summary>
    internal static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

    /// <summary>The default first back-off.</summary>
    internal static readonly TimeSpan DefaultBaseDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>The pause before retry number <paramref name="retry"/> (1 for the first retry): half of the capped exponential value plus a random half.</summary>
    internal TimeSpan DelayFor(int retry)
    {
        var exponent = Math.Min(Math.Max(retry - 1, 0), 20);
        var ticks = Math.Min(BaseDelay.Ticks * (1L << exponent), MaxDelay.Ticks);
        var half = ticks / 2;
        return TimeSpan.FromTicks(half + (long)(Random.Shared.NextDouble() * (ticks - half)));
    }

    /// <summary>Waits for <paramref name="delay"/> on the clock of the model, so a test can move time itself.</summary>
    internal static Task PauseAsync(TimeProvider clock, TimeSpan delay, CancellationToken cancellationToken) =>
        delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, clock, cancellationToken);

    /// <summary>The synchronous wait, for the blocking entry points.</summary>
    internal static void Pause(TimeProvider clock, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
            return;
        using var done = new ManualResetEventSlim(false);
        using var timer = clock.CreateTimer(static state => ((ManualResetEventSlim)state!).Set(), done, delay, Timeout.InfiniteTimeSpan);
        done.Wait(cancellationToken);
    }

    /// <summary>Whether another attempt fits: the retries are not used up and the pause fits into what is left of the per-call timeout.</summary>
    internal bool CanRetry(int retriesDone, TimeSpan delay, TimeSpan? remaining) =>
        retriesDone < MaxRetries && (remaining is not { } left || delay < left);
}
