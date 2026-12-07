using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Cancellation per call (P1.F5.3, D-81, D-29): every database call has its own token, and Cancel() reaches the call in flight.
internal sealed partial class SpoObjectSpace
{
    // Guards the fields below: Cancel() and the CancellationToken getter may come from another thread, or from a hook, while a call runs.
    private readonly Lock cancelGate = new();
    private readonly TimeSpan? callTimeout = options?.Timeout;
    private readonly CancellationToken requestAborted = options?.RequestAborted ?? default;
    private CancellationTokenSource? callSource; // only when the caller's token, the request-aborted token or the timeout can cancel
    private CancellationToken callToken;
    private ITimer? callTimeoutTimer;
    private bool inCall;
    private bool cancelNext; // Cancel() with no call in flight: the next database call is cancelled, once
    private int cancelRequested; // Cancel() during the call in flight; read without the lock at every statement boundary
    private int liveSources;
    private CancellationTokenSource? blockSource; // the source of the running block (D-86): Cancel() cancels the whole block through it
    private CancellationToken blockToken; // what the calls inside the innermost running block link to; default when no block runs

    /// <summary>True in a browser host, where a sync database call cannot run; a test sets it to cover the refusal.</summary>
    internal bool IsBrowserHost { get; set; } = OperatingSystem.IsBrowser();

    /// <summary>The clock that schedules a call deadline. Tests supply a clock they can advance without waiting.</summary>
    internal TimeProvider CallTimeoutClock { get; set; } = TimeProvider.System;

    /// <summary>The linked sources that exist right now: one while a cancellable call runs, none otherwise and none after dispose.</summary>
    internal int LiveCancellationSources => Volatile.Read(ref liveSources);

    /// <summary>Whether the last commit attempt ended in a cancellation of this ObjectSpace's own call, as opposed to a failure.</summary>
    internal bool LastCommitWasCancelled { get; private set; }

    public CancellationToken CancellationToken
    {
        get
        {
            lock (cancelGate)
                return inCall ? callToken : default;
        }
    }

    public void Cancel()
    {
        // A call in flight in a nested ObjectSpace is this one's to cancel too (D-82, card P1.F5b.3).
        var reached = false;
        foreach (var child in ChildrenNow())
            reached |= child.CancelRunning();

        CancellationTokenSource? source = null;
        CancellationTokenSource? running;
        lock (cancelGate)
        {
            if (disposed)
                return;
            running = blockSource;
            if (inCall)
            {
                Volatile.Write(ref cancelRequested, 1);
                source = callSource;
            }
            else if (running is null)
            {
                if (!reached)
                    cancelNext = true;
                return;
            }
        }

        // Outside the lock: cancelling runs the provider's registrations. The call or the block may end meanwhile and dispose its source.
        CancelQuietly(source);
        // The whole block (D-86): the call in flight, every later call inside it, and the block's own end.
        CancelQuietly(running);
    }

    // Cancels the calls in flight here and below, never a next one; true when there was one.
    private bool CancelRunning()
    {
        var reached = false;
        foreach (var child in ChildrenNow())
            reached |= child.CancelRunning();
        CancellationTokenSource? source;
        lock (cancelGate)
        {
            if (disposed || !inCall)
                return reached;
            Volatile.Write(ref cancelRequested, 1);
            source = callSource;
        }
        CancelQuietly(source);
        return true;
    }

    // What a call of a nested ObjectSpace links to from above: the token of the nearest ancestor's call or block that can cancel (which
    // links its own ancestors').
    private CancellationToken InheritedToken()
    {
        for (var above = parent; above is not null; above = above.parent)
            lock (above.cancelGate)
            {
                if (above.inCall && above.callToken.CanBeCanceled)
                    return above.callToken;
                if (above.blockSource is not null)
                    return above.blockToken;
            }
        return default;
    }

    // Whether an ancestor's call in flight was asked to cancel: a call below it is cancelled with it.
    private bool IsCancelRequestedAbove()
    {
        for (var above = parent; above is not null; above = above.parent)
            if (Volatile.Read(ref above.cancelRequested) != 0)
                return true;
        return false;
    }

    private static void CancelQuietly(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Starts the cancellation scope of a transaction block: one source linked to the caller's token and the request-aborted token,
    /// which <see cref="Cancel"/> cancels too. The calls inside the block link to it instead of the request-aborted token.
    /// </summary>
    /// <returns>The source and what was in force before, for <see cref="EndBlockScope"/>.</returns>
    private (CancellationTokenSource Source, CancellationTokenSource? OuterSource, CancellationToken OuterToken) BeginBlockScope(CancellationToken caller)
    {
        lock (cancelGate)
        {
            var outer = (blockSource, blockToken);
            // A block inside a block is cancelled with the outer one, and by its own token.
            var source = CancellationTokenSource.CreateLinkedTokenSource(caller, blockSource is null ? requestAborted : blockToken);
            Interlocked.Increment(ref liveSources);
            blockSource ??= source;
            blockToken = source.Token;
            return (source, outer.blockSource, outer.blockToken);
        }
    }

    private void EndBlockScope((CancellationTokenSource Source, CancellationTokenSource? OuterSource, CancellationToken OuterToken) scope)
    {
        lock (cancelGate)
        {
            blockSource = scope.OuterSource;
            blockToken = scope.OuterToken;
        }
        scope.Source.Dispose();
        Interlocked.Decrement(ref liveSources);
    }

    /// <summary>
    /// Starts the cancellation scope of a database call and returns the token the call runs with: the caller's token, the
    /// request-aborted token and the per-call timeout linked into one source, which exists only when one of them can cancel.
    /// </summary>
    /// <remarks>
    /// A call made by a hook of the running call shares that call's scope. A sync call in a browser host is refused here, before
    /// anything is read or written, naming the async form. A pending <see cref="Cancel"/> cancels this call and is used up.
    /// </remarks>
    private CancellationToken BeginCall(bool nested, CancellationToken caller, bool async, string asyncName)
    {
        if (!async && IsBrowserHost)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser,
                remote is not null && !OperatingSystem.IsBrowser() ? CoreMessages.RemoteSyncCallOnMobile(asyncName) : CoreMessages.ObjectSpaceSyncCallInBrowser(asyncName));
        if (nested)
            return caller.CanBeCanceled ? caller : callToken;
        openedTrace?.ForgetCache(); // card P1.F6.11: a lookup of an earlier call that sent nothing is not this call's

        var inherited = parent is null ? default : InheritedToken();
        var cancelledAbove = parent is not null && IsCancelRequestedAbove();
        lock (cancelGate)
        {
            Volatile.Write(ref cancelRequested, cancelledAbove ? 1 : 0);
            inCall = true;
            if (blockSource is not null && !caller.CanBeCanceled && callTimeout is null)
            {
                // Inside a block with nothing of its own to add, the call runs with the block's token; no source is created.
                callToken = blockToken;
            }
            else if (caller.CanBeCanceled || requestAborted.CanBeCanceled || callTimeout is not null || blockSource is not null || inherited.CanBeCanceled)
            {
                var linked = blockSource is null ? requestAborted : blockToken;
                callSource = inherited.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(caller, linked, inherited)
                    : CancellationTokenSource.CreateLinkedTokenSource(caller, linked);
                Interlocked.Increment(ref liveSources);
                if ((timeoutLeftTicks >= 0 ? TimeSpan.FromTicks(timeoutLeftTicks) : callTimeout) is { } timeout)
                {
                    var dueTime = timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout;
                    if (ReferenceEquals(CallTimeoutClock, TimeProvider.System))
                        callSource.CancelAfter(dueTime);
                    else
                        callTimeoutTimer = CallTimeoutClock.CreateTimer(static state => CancelQuietly((CancellationTokenSource)state!),
                            callSource, dueTime, Timeout.InfiniteTimeSpan);
                }
                callToken = callSource.Token;
            }
            else
            {
                callToken = default;
            }

            if (cancelNext)
            {
                cancelNext = false;
                Volatile.Write(ref cancelRequested, 1);
            }
        }

        Checkpoint(callToken);
        return callToken;
    }

    /// <summary>Ends the scope: the source, its timer and its registrations on the linked tokens are disposed.</summary>
    private void EndCall()
    {
        if (!inCall)
            return;
        lock (cancelGate)
        {
            inCall = false;
            callTimeoutTimer?.Dispose();
            callTimeoutTimer = null;
            if (callSource is { } source)
            {
                callSource = null;
                source.Dispose();
                Interlocked.Decrement(ref liveSources);
            }
            callToken = default;
            Volatile.Write(ref cancelRequested, 0);
        }
    }

    /// <summary>
    /// The token of a remote call's request (card P1.F26.24b): the call's own token where it can cancel; else, for the call in flight, a source made
    /// at the send, so that <see cref="Cancel"/> reaches the request as it reaches a local call at its next statement. The hooks of a call that
    /// nothing else can cancel still see no source; <see cref="EndCall"/> disposes it.
    /// </summary>
    private CancellationToken RemoteSendToken(CancellationToken ct)
    {
        CheckLink(); // every remote read of a non-persistent ObjectSpace goes through its link (card P1.F5b.5)
        if (ct.CanBeCanceled)
            return ct;
        lock (cancelGate)
        {
            if (!inCall || callSource is not null)
                return ct;
            callSource = new CancellationTokenSource();
            Interlocked.Increment(ref liveSources);
            callToken = callSource.Token;
            if (Volatile.Read(ref cancelRequested) != 0)
                callSource.Cancel(); // asked for since the last checkpoint; nothing is registered on the new source yet
            return callToken;
        }
    }

    /// <summary>A statement boundary: the one place where a call observes its cancellation (D-81). A statement that runs is not interrupted here.</summary>
    private void Checkpoint(CancellationToken ct)
    {
        if (Volatile.Read(ref cancelRequested) != 0)
            throw new OperationCanceledException(ct);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Whether an exception is the cancellation of the call in flight: an <see cref="OperationCanceledException"/> that carries the
    /// call's token while the call is cancelled. Any other one (a hook's own, one with a foreign token) is a failure.
    /// </summary>
    private bool IsCancellation(Exception exception) =>
        exception is OperationCanceledException cancelled
        && cancelled.CancellationToken == callToken
        && (Volatile.Read(ref cancelRequested) != 0 || callToken.IsCancellationRequested);
}
