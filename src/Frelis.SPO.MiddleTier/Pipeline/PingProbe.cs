using Frelis.SPO.Abstractions.Availability;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// The database check behind the anonymous ping route (D-185, card P1.F26.44): one check in flight, and its answer reused for
/// <see cref="MaxAge"/>, so any number of pings costs the database one trivial statement every few seconds.
/// </summary>
/// <remarks>It holds a boolean only: nothing of the check's result, error code or exception reaches the answer.</remarks>
internal sealed class PingProbe(Func<CancellationToken, Task<SpoAvailabilityResult>> check, TimeProvider time)
{
    /// <summary>How long an answer is reused.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private Task<bool>? current;
    private long completedAt;

    /// <summary>Whether the database answered, from a check at most <see cref="MaxAge"/> old.</summary>
    /// <param name="cancellationToken">Cancels the wait of this caller; the shared check goes on for the others.</param>
    public async ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        Task<bool> task;
        TaskCompletionSource<bool>? started = null;
        lock (gate)
        {
            if (current is { } existing && (!existing.IsCompleted || time.GetElapsedTime(Volatile.Read(ref completedAt)) < MaxAge))
            {
                task = existing;
            }
            else
            {
                started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                current = task = started.Task;
            }
        }
        if (started is not null)
            _ = RunAsync(started); // outside the lock: the check is provider code
        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunAsync(TaskCompletionSource<bool> source)
    {
        bool available;
        try
        {
            // The caller's token is not passed: the check is shared, and the layer's own check timeout ends it.
            available = (await check(CancellationToken.None).ConfigureAwait(false)).IsAvailable;
        }
#pragma warning disable CA1031 // Whatever the check throws is a database that does not answer; its text may quote a connection string and is dropped.
        catch (Exception)
#pragma warning restore CA1031
        {
            available = false;
        }
        Volatile.Write(ref completedAt, time.GetTimestamp());
        source.SetResult(available);
    }
}
