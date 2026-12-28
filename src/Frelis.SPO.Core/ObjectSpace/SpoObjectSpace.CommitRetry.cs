using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Card P1.F23.6: a whole CommitChanges outside a transaction block is tried again after a transient error, but only when nothing can
// have been committed. The retry starts where the commit's transaction starts, on a new connection, with the same pending set; the saving
// passes ran once and are not run again, and the hooks behind the commit run once, after the attempt that succeeded.
internal sealed partial class SpoObjectSpace
{
    /// <summary>
    /// The transient error of a failed commit attempt that may be tried again, or null. Called from an exception filter, so it changes
    /// nothing. Never inside a transaction block, on a connection this ObjectSpace cannot replace (the application's, or one it was
    /// handed), for a server apply, after an uncertain commit or once the call was cancelled. A changed subject path can require another attempt before it has written any values.
    /// </summary>
    private Exception? RetryableCommitFailure(Exception failure, bool uncertain, CancellationToken ct)
    {
        if (model.TransientRetry is null || uncertain || block is not null || serverApply is not null || !CanReplaceConnection
            || opened is IApplicationTransactionConnection { InApplicationTransaction: true }
            || ct.IsCancellationRequested || Volatile.Read(ref cancelRequested) != 0)
            return null;
        if (failure is SpoTransientException || ReferenceEquals(failure, rare?.SubjectPathRetryFailure))
            return failure;
        if (failure is SpoTransientLockException or SpoLockConflictException || OpenedDialect is not { } dialect || dialect.MapLockError(failure) is not null)
            return null;
        return dialect.MapTransientError(failure) as SpoTransientException;
    }

    // The connection is this ObjectSpace's own and it can open another: the same rule as GiveBackAsync.
    private bool CanReplaceConnection => opener is not null && parent is null && !inMemorySpace && !LeaveConnectionOpen;

    /// <summary>
    /// Returns a definite COMMIT failure. A reported constraint violation rolled the transaction back.
    /// A before-send error means the database never saw the commit.
    /// </summary>
    private Exception? KnownCommitFailure(Exception failure, bool checkBeforeSend)
    {
        if (MapViolation(failure, null) is { } violation)
            return violation;
        if (!checkBeforeSend)
            return null;
        var typed = failure as SpoTransientException ?? LockError(failure) as SpoTransientException;
        return typed is { Phase: SpoTransientPhase.BeforeSend } ? typed : null;
    }

    /// <summary>The time left of the per-call timeout on the model's clock, or null without a timeout.</summary>
    private TimeSpan? RetryTimeLeft(long started) =>
        callTimeout is { } timeout ? timeout - model.TimeProvider.GetElapsedTime(started) : null;

    /// <summary>
    /// Puts the objects back into the state of a failed commit before the next attempt (step 3a of the card): the stamps and versions the
    /// attempt set, the keys the database generated (the objects are key-pending again and references hold the object) and the sequential
    /// numbers (the counter went back with the transaction). Database-filled fields also return to their prior in-memory values.
    /// </summary>
    private void UndoCommitAttempt(List<SystemFieldRestore>? restore, List<AssignedNumber>? numbers, List<DatabaseRead>? databaseReads,
        ref List<(Frelis.SPO.Abstractions.Entities.SPOLiteObject Entity, string Property)>? restoredReads)
    {
        if (restore is not null)
            for (var i = restore.Count - 1; i >= 0; i--)
                restore[i].Restore();
        RestoreGeneratedKeys();
        if (databaseReads is not null)
            RestoreDatabaseReads(databaseReads, ref restoredReads);
        if (numbers is { Count: > 0 })
            RestoreNumbers(numbers);
    }

    /// <summary>
    /// Reports the retry (counter, warning event, span event; code and type only, never driver text), discards the failed connection and
    /// waits for the back-off on the model's clock. The cancellation of the call ends the wait. The next attempt opens a new connection.
    /// </summary>
    private async ValueTask BeginNextCommitAttemptAsync(bool async, Exception transient, int retry, TimeSpan delay, SpoTraceSink? traceSink,
        CancellationToken ct)
    {
        var policy = model.TransientRetry!; // Safe: RetryableCommitFailure let the failure through only with a policy.
        var code = SpoErrorCode.Of(transient);
        SpoMetrics.NoteRetry(model.Provider.Name, model.DataLayerName);
        traceSink?.Message(SpoTraceEvent.RetryAttempt, CoreMessages.TraceRetryAttempt(retry, policy.MaxRetries, delay.TotalMilliseconds, "commit", code));
        SpoActivities.NoteRetry(operationSpan, retry, code);
        if (opened is { } failed)
            await GiveBackAsync(async, failed);
        if (async)
            await TransientRetryPolicy.PauseAsync(model.TimeProvider, delay, ct);
        else
            TransientRetryPolicy.Pause(model.TimeProvider, delay, ct);
        Checkpoint(ct);
    }
}
