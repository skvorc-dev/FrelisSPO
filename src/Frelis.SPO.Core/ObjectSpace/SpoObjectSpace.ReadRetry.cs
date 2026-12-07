using System.Diagnostics;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Retry of whole reads after a transient error (card P1.F23.6, D-120 (2)). Every read of this ObjectSpace buffers its rows before the caller sees one,
// so an error always came before the first row reached the caller and the whole call can run again on a new connection.
internal sealed partial class SpoObjectSpace
{
    // The time of the per-call timeout that is left for the attempt that starts now; null outside a retry, so the full timeout applies.
    private long timeoutLeftTicks = -1;

    // Retry is on, and this call is a top-level call of an ObjectSpace that opened its own connection: not inside a block, not inside another call
    // (a hook reads on the connection and transaction of the commit), not on a connection of the application, not remote, not a nested ObjectSpace.
    private bool CanRetryRead
    {
        get
        {
            if (model.TransientRetry is null || block is not null || remote is not null || parent is not null || opener is null)
                return false;
            lock (cancelGate)
                return !inCall;
        }
    }

    private async Task<TResult> RetryReadAsync<TResult>(bool async, string operation, CancellationToken ct, Func<Task<TResult>> attempt)
    {
        var policy = model.TransientRetry!;
        var clock = model.TimeProvider;
        var started = clock.GetTimestamp();
        var retries = 0;
        try
        {
            while (true)
            {
                try
                {
                    return await attempt();
                }
                catch (SpoTransientException failure) when (!ct.IsCancellationRequested && !requestAborted.IsCancellationRequested)
                {
                    var delay = policy.DelayFor(retries + 1);
                    var left = callTimeout is { } limit ? limit - clock.GetElapsedTime(started) : (TimeSpan?)null;
                    if (!policy.CanRetry(retries, delay, left))
                        throw;
                    retries++;
                    await DiscardConnectionAsync(async);
                    ReportRetry(operation, retries, delay, failure);
                    if (async)
                        await TransientRetryPolicy.PauseAsync(clock, delay, ct);
                    else
                        TransientRetryPolicy.Pause(clock, delay, ct);
                    timeoutLeftTicks = callTimeout is { } all ? Math.Max(0, (all - clock.GetElapsedTime(started)).Ticks) : -1;
                }
            }
        }
        finally
        {
            timeoutLeftTicks = -1;
        }
    }

    // The failed connection is not used again: the next attempt opens a new one (a pooled provider connection that broke must not go back to the pool as good).
    private async ValueTask DiscardConnectionAsync(bool async)
    {
        var failed = opened;
        opened = null;
        openedRows = null;
        openedTrace = null;
        if (failed is null)
            return;
        try
        {
            if (async)
                await failed.DisposeAsync();
            else
                failed.Dispose();
        }
        catch (Exception)
        {
            // The connection was broken already; closing it again may fail, and that must not hide the error that is being retried.
        }
    }

    // One warning event, one count and one span event per retry; the error's code and type only, never its text.
    private void ReportRetry(string operation, int attempt, TimeSpan delay, SpoTransientException failure)
    {
        var code = SpoErrorCode.Of(failure);
        SpoMetrics.NoteRetry(model.Provider.Name, model.DataLayerName);
        if (model.Trace is { IsActive: true } sink)
            sink.Message(SpoTraceEvent.RetryAttempt, CoreMessages.TraceRetryAttempt(attempt, model.TransientRetry!.MaxRetries, delay.TotalMilliseconds, operation, code));
        SpoActivities.NoteRetry(Activity.Current, attempt, code);
    }
}
