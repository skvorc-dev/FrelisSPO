using Frelis.SPO.Abstractions.Availability;

namespace Frelis.SPO.Core.Availability;

/// <summary>
/// The availability monitor of one data layer (D-185, card P1.F9.6). It is the same for every kind of layer: it is given the check as a
/// delegate, so a remote (middle-tier) factory plugs in its own check (card P1.F26.44).
/// </summary>
/// <remarks>
/// <para>
/// One loop task runs while the monitor is started, and none otherwise. Only the loop changes the state and raises events, one at a time and
/// without a lock, on a thread-pool thread; real calls and manual checks only leave a signal for the loop (<see cref="ReportFailure"/>,
/// <see cref="ReportSuccess"/>). So the state machine has one writer and the events keep their order. The one lock guards the start and
/// stop bookkeeping and the in-flight check, and no check or event runs under it.
/// </para>
/// <para>
/// One check is in flight at a time: the loop and <see cref="CheckAsync"/> share it. A check that takes longer than the timeout has failed.
/// Whatever the check throws is dropped: the result and the events hold the error code only.
/// </para>
/// </remarks>
internal sealed class SpoAvailabilityMonitor : ISpoAvailabilityMonitor, IDisposable
{
    private sealed record Signal(bool Succeeded, string? ErrorCode);

    private sealed class Run
    {
        public CancellationTokenSource Cts { get; } = new();

        // Completed with the state of the first check cycle: available, or unavailable after the last retry.
        public TaskCompletionSource<SpoAvailabilityState> Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completion { get; set; } = Task.CompletedTask;
    }

    private readonly Func<CancellationToken, ValueTask<SpoAvailabilityResult>>? check;
    private readonly string failureCode;
    private readonly TimeProvider time;
    private readonly TimeSpan interval;
    private readonly TimeSpan timeout;
    private readonly IReadOnlyList<TimeSpan> delays;
    private readonly bool enabled;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock gate = new();
    private readonly SemaphoreSlim wake = new(0);
    private Run? run;
    private Task lastCompletion = Task.CompletedTask;
    private Task<SpoAvailabilityResult>? inFlight;
    private volatile bool started;
    private bool disposed;
    private Signal? pending;
    private int state;
    private long lastSuccessTicks;

    /// <summary>Creates a monitor.</summary>
    /// <param name="check">The check; null for a layer that is not watched, which is always available. It returns a result and throws only <see cref="OperationCanceledException"/>.</param>
    /// <param name="options">The interval, retry delays and clock; read once.</param>
    /// <param name="failureCode">The error code of a failed check that gave none, and of a timeout.</param>
    public SpoAvailabilityMonitor(Func<CancellationToken, ValueTask<SpoAvailabilityResult>>? check, SpoAvailabilityOptions options, string failureCode)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.check = check;
        this.failureCode = failureCode;
        time = options.TimeProvider ?? TimeProvider.System;
        interval = options.CheckInterval;
        timeout = options.CheckTimeout;
        delays = options.RetryDelays;
        enabled = options.Enabled;
    }

    public event EventHandler<SpoAvailabilityChangedEventArgs>? Changed;

    public SpoAvailabilityState State => (SpoAvailabilityState)Volatile.Read(ref state);

    public DateTimeOffset? LastSuccess => Volatile.Read(ref lastSuccessTicks) is var ticks and not 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public bool IsStarted => started;

    /// <summary>The loop of the latest run; it completes after <see cref="Stop"/> or <see cref="Dispose"/>. For the tests.</summary>
    internal Task Completion => Volatile.Read(ref lastCompletion);

    public void Start() => Begin(out _);

    public async Task<SpoAvailabilityState> StartAndWaitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var current = Begin(out var created);
        if (current is null)
            return State;
        try
        {
            await current.Settled.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return State;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller gave up waiting; a monitor this call started is not left running.
            if (created)
                Stop();
            throw;
        }
        catch (OperationCanceledException)
        {
            // Another caller stopped the monitor: the state it stopped in is the answer.
            return State;
        }
    }

    private Run? Begin(out bool created)
    {
        created = false;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (check is null || !enabled)
                return null;
            if (run is not null)
                return run;
            var next = new Run();
            run = next;
            started = true;
            created = true;
            // Task.Run: the first check and its events never run on the caller's thread.
            // A restart waits for the loop of the run before, so two loops never write the state or raise events together.
            var previous = Volatile.Read(ref lastCompletion);
            Interlocked.Exchange(ref pending, null);
            next.Completion = Task.Run(async () =>
            {
                // A loop that failed has ended too; it must not keep this one from running.
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await LoopAsync(next).ConfigureAwait(false);
            });
            Volatile.Write(ref lastCompletion, next.Completion);
            return next;
        }
    }

    public void Stop()
    {
        Run? stopping;
        lock (gate)
        {
            stopping = run;
            run = null;
            started = false;
        }
        if (stopping is null)
            return;
        Cancel(stopping);
    }

    private static void Cancel(Run stopping)
    {
        try
        {
            stopping.Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The loop already ended and released its token source.
        }
        stopping.Settled.TrySetCanceled();
    }

    public void Dispose()
    {
        Run? stopping;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            stopping = run;
            run = null;
            started = false;
        }
        lifetime.Cancel();
        if (stopping is not null)
            Cancel(stopping);
        lifetime.Dispose();
        // `wake` is not disposed: it holds no handle, and disposing a semaphore under a pending cancelled wait can leave that wait unfinished.
    }

    /// <summary>Checks the database now, sharing a check that is already running; a started monitor takes the result as a real call.</summary>
    /// <param name="cancellationToken">Cancels the wait; the shared check goes on for the others and ends at its timeout.</param>
    public async Task<SpoAvailabilityResult> CheckAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (check is null)
            return new SpoAvailabilityResult(true, null, TimeSpan.Zero);
        var result = await StartCheck().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsAvailable)
            ReportSuccess();
        else
            ReportFailure(result.ErrorCode ?? failureCode);
        return result;
    }

    /// <summary>A real call failed as unreachable: starts the retries at once. Ignored while retrying, while unavailable and while not started.</summary>
    internal void ReportFailure(string errorCode)
    {
        if (!started || State != SpoAvailabilityState.Available)
            return;
        Interlocked.Exchange(ref pending, new Signal(false, errorCode));
        Wake();
    }

    /// <summary>A real call succeeded: ends the retries. While available it only notes the time. Ignored while not started.</summary>
    internal void ReportSuccess()
    {
        if (!started)
            return;
        if (State == SpoAvailabilityState.Available)
        {
            Interlocked.Exchange(ref lastSuccessTicks, time.GetUtcNow().UtcTicks);
            return;
        }
        Interlocked.Exchange(ref pending, new Signal(true, null));
        Wake();
    }

    // The signal is in `pending` first, so a wake that is lost or doubled does no harm: the loop reads `pending`, not the semaphore.
    private void Wake()
    {
        try
        {
            if (wake.CurrentCount == 0)
                wake.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed: nothing is waiting any more.
        }
    }

    private Task<SpoAvailabilityResult> StartCheck()
    {
        TaskCompletionSource<SpoAvailabilityResult> source;
        lock (gate)
        {
            if (inFlight is { IsCompleted: false } running)
                return running;
            source = new TaskCompletionSource<SpoAvailabilityResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            inFlight = source.Task;
        }
        // Outside the lock: the check is provider code.
        _ = ExecuteAsync(source);
        return source.Task;
    }

    private async Task ExecuteAsync(TaskCompletionSource<SpoAvailabilityResult> source)
    {
        var begun = time.GetTimestamp();
        try
        {
            using var deadline = new CancellationTokenSource(timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, lifetime.Token);
            SpoAvailabilityResult result;
            try
            {
                // WaitAsync with the timeout too: a probe that ignores its token still ends the check at the timeout.
                result = await check!(linked.Token).AsTask().WaitAsync(timeout, time, lifetime.Token).ConfigureAwait(false); // Safe: a check runs only for a monitor that has one.
            }
            catch (TimeoutException)
            {
                result = new SpoAvailabilityResult(false, failureCode, TimeSpan.Zero);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !lifetime.IsCancellationRequested)
            {
                result = new SpoAvailabilityResult(false, failureCode, TimeSpan.Zero);
            }
            catch (OperationCanceledException)
            {
                source.TrySetCanceled();
                return;
            }
#pragma warning disable CA1031 // The text of a driver exception may quote the connection string: it is dropped, only the code stays.
            catch (Exception)
#pragma warning restore CA1031
            {
                result = new SpoAvailabilityResult(false, failureCode, TimeSpan.Zero);
            }
            source.TrySetResult(new SpoAvailabilityResult(result.IsAvailable, result.IsAvailable ? null : result.ErrorCode ?? failureCode, time.GetElapsedTime(begun)));
        }
        catch (ObjectDisposedException)
        {
            source.TrySetCanceled();
        }
#pragma warning disable CA1031 // Not swallowed: whoever waits for the check gets it; a source left open would hang them all.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            source.TrySetException(exception);
        }
    }

    private async Task LoopAsync(Run self)
    {
        var token = self.Cts.Token;
        var attempt = 0;
        var due = time.GetTimestamp(); // the first check is at once
        try
        {
            while (true)
            {
                var signal = await WaitUntilAsync(due, token).ConfigureAwait(false);
                SpoAvailabilityResult result;
                if (signal is null)
                {
                    result = await StartCheck().WaitAsync(token).ConfigureAwait(false);
                }
                else if (signal.Succeeded)
                {
                    if (State == SpoAvailabilityState.Available)
                        continue;
                    result = new SpoAvailabilityResult(true, null, TimeSpan.Zero);
                }
                else
                {
                    // A failure report starts the retries only from available; later ones are already being handled.
                    if (State != SpoAvailabilityState.Available)
                        continue;
                    result = new SpoAvailabilityResult(false, signal.ErrorCode, TimeSpan.Zero);
                }
                due = Apply(result, ref attempt, self);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped or disposed.
        }
        catch (ObjectDisposedException)
        {
            // Disposed while waiting.
        }
        catch (Exception exception)
        {
            Abandon(self, exception);
            throw;
        }
        finally
        {
            self.Settled.TrySetCanceled();
            self.Cts.Dispose();
        }
    }

    // The loop of this run failed (a fault of the clock, say): the waiters learn why, and the monitor is no longer started.
    private void Abandon(Run self, Exception exception)
    {
        lock (gate)
        {
            if (ReferenceEquals(run, self))
            {
                run = null;
                started = false;
            }
        }
        self.Settled.TrySetException(exception);
    }

    // Waits for the due time or a signal; null means the due time. The linked token ends the two waits, and both are awaited
    // to the end so that a cancelled wait cannot take a later release of the semaphore.
    private async Task<Signal?> WaitUntilAsync(long due, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref pending, null) is { } signal)
                return signal;
            var remaining = due - time.GetTimestamp();
            if (remaining <= 0)
                return null;
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            // The timer first: if the clock fails here, no wait on the semaphore is left behind to take a later release.
            var elapsed = Task.Delay(time.GetElapsedTime(0, remaining), time, waiting.Token);
            var woken = wake.WaitAsync(waiting.Token);
            await Task.WhenAny(woken, elapsed).ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(woken, elapsed).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The wait that lost the race was cancelled; the loop re-reads the signal and the clock.
            }
        }
    }

    private long After(TimeSpan delay) => time.GetTimestamp() + (long)(delay.TotalSeconds * time.TimestampFrequency);

    // The state machine, run by the loop only. Returns when the next check or retry is due.
    private long Apply(SpoAvailabilityResult result, ref int attempt, Run self)
    {
        // Stopped while the check ran: no state change and no event after Stop or Dispose.
        if (self.Cts.IsCancellationRequested)
            throw new OperationCanceledException(self.Cts.Token);
        if (result.IsAvailable)
        {
            Interlocked.Exchange(ref lastSuccessTicks, time.GetUtcNow().UtcTicks);
            attempt = 0;
            if (State != SpoAvailabilityState.Available)
            {
                Volatile.Write(ref state, (int)SpoAvailabilityState.Available);
                Raise(SpoAvailabilityState.Available, 0, null, null);
            }
            self.Settled.TrySetResult(SpoAvailabilityState.Available);
            return After(interval);
        }

        // Unavailable: no more retries and no event; the next check is at the interval.
        if (State == SpoAvailabilityState.Unavailable)
        {
            self.Settled.TrySetResult(SpoAvailabilityState.Unavailable);
            return After(interval);
        }
        if (State == SpoAvailabilityState.Available)
            attempt = 0;
        if (attempt < delays.Count)
        {
            var delay = delays[attempt];
            attempt++;
            Volatile.Write(ref state, (int)SpoAvailabilityState.Retrying);
            Raise(SpoAvailabilityState.Retrying, attempt, time.GetUtcNow() + delay, result.ErrorCode);
            return After(delay);
        }
        Volatile.Write(ref state, (int)SpoAvailabilityState.Unavailable);
        Raise(SpoAvailabilityState.Unavailable, 0, time.GetUtcNow() + interval, result.ErrorCode);
        self.Settled.TrySetResult(SpoAvailabilityState.Unavailable);
        return After(interval);
    }

    // On the loop, with no lock held. A handler that throws is ignored, and the others still run.
    private void Raise(SpoAvailabilityState newState, int attempt, DateTimeOffset? nextTry, string? errorCode)
    {
        var handlers = Changed;
        if (handlers is null)
            return;
        var args = new SpoAvailabilityChangedEventArgs(newState, attempt, delays.Count, nextTry, errorCode, LastSuccess);
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<SpoAvailabilityChangedEventArgs>)handler)(this, args);
            }
#pragma warning disable CA1031 // The application's handler must not stop the monitor.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Ignored, as documented on ISpoAvailabilityMonitor.Changed.
            }
        }
    }
}
