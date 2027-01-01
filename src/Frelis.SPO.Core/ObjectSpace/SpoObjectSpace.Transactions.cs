using System.Runtime.ExceptionServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Transaction blocks (D-86, step F7): ExecuteInTransaction runs a block in one database transaction. The calls inside it are
// ordinary calls of this ObjectSpace; they find the block's transaction here.
internal sealed partial class SpoObjectSpace
{
    // The block that is running: one database transaction, with the savepoints of the blocks and commits inside it.
    private sealed class TransactionBlock(ISpoTransaction transaction, object flow, TransactionScope scope)
    {
        public ISpoTransaction Transaction { get; } = transaction;

        /// <summary>The token of the flow that runs the block; a call from a flow without it is concurrent use (SPO1010).</summary>
        public object Flow { get; } = flow;

        /// <summary>The lock wait the transaction was started with: what a locked read waits when it names no wait of its own.</summary>
        public TimeSpan LockWait { get; init; }

        /// <summary>What every block of this transaction passes to its code.</summary>
        public TransactionScope Scope { get; } = scope;

        /// <summary>Failures of read-back handlers and in-memory hooks of the commits inside the block; reported after the block's own commit.</summary>
        public List<Exception>? AfterCommitFailures;

        /// <summary>The positions in <see cref="AfterCommitFailures"/> of failures that come from in-memory hooks: the objects they ran for stay accepted when a savepoint is undone.</summary>
        /// <remarks>Positions, not the exceptions: one instance may be thrown by a hook and by a notification of a write that is taken back.</remarks>
        public HashSet<int>? InMemoryFailures;

        /// <summary>The keys the commits of the block made (card P1.F16.4); they reach the shared cache only when the block commits.</summary>
        public KeyScope? Keys { get; set; }

        /// <summary>File content of rows that commits inside the block removed for good (card P1.F5d.8): deleted behind the block's commit.</summary>
        public List<(Frelis.SPO.Core.Files.FileStoreEntry Store, Guid Id, string Class)>? RemovedContent { get; set; }

        /// <summary>The shared audit correlation id across commits inside this transaction block (card P1.F15.3).</summary>
        public Guid? AuditCorrelationId { get; set; }

        /// <summary>Security audit events (denied attempts, lock timeouts) deferred until this transaction block ends (card P1.F15.5).</summary>
        public List<Frelis.SPO.Core.Audit.AuditWriter.SecurityEvent>? SecurityAudits { get; set; }

        /// <summary>The savepoints that are open right now.</summary>
        public int Depth { get; set; }

        /// <summary>The savepoints created so far; with <see cref="Depth"/> it makes every name of the transaction distinct.</summary>
        public int Sequence { get; set; }
        // A debt paid inside the block may have been taken back by an inner savepoint rollback.
        public int ReadAuditRollbackVersion { get; set; }

        /// <summary>
        /// What the commits inside the block wrote: one layer for the block and one more for each running block inside it. A layer
        /// goes away with its block: undone when that block fails, joined to the layer below when it ends normally.
        /// </summary>
        public List<WrittenLayer> Layers { get; } = [new WrittenLayer()];

        /// <summary>The layer of the innermost running block.</summary>
        public WrittenLayer Top => Layers[^1];

        /// <summary>Whether a commit inside the block wrote anything that is not undone.</summary>
        public bool HasWritten
        {
            get
            {
                for (var i = 0; i < Layers.Count; i++)
                    if (Layers[i].Order.Count > 0 || Layers[i].Links is { Count: > 0 })
                        return true;
                return false;
            }
        }

        /// <summary>The failure a commit inside the block already reported with CommitFailed or CommitCancelled; it is not reported again for the block.</summary>
        public Exception? Reported { get; set; }

        /// <summary>
        /// Set when a rollback to a savepoint failed: what the database holds for this transaction is no longer known, so the block
        /// must not commit, whatever its code does with the exception it saw.
        /// </summary>
        public ExceptionDispatchInfo? Failure { get; set; }
    }

    // The written-in-block record of one object (D-86): what a block has to remember to accept the object when it commits, or to
    // put it back as it was when it rolls back. Allocated when a commit inside a block first writes the object, never before.
    private sealed class WrittenRecord(Tracked tracked)
    {
        public Tracked Tracked { get; } = tracked;

        /// <summary>The system fields before the first write of this layer; null for an object without system fields.</summary>
        public SystemFieldRestore? Before { get; set; }

        /// <summary>The version before the first write of this layer; null for an object without a version.</summary>
        public long? VersionBefore { get; init; }

        /// <summary>The change bits and old values the writes of this layer took off the object: "changed since load" for the application.</summary>
        public SpoChangeSnapshot? Changes { get; set; }

        /// <summary>The sequential numbers the commits of this layer assigned to the object (D-87); they leave it when the layer is undone.</summary>
        public List<AssignedNumber>? Numbers { get; set; }

        /// <summary>Inserted in this layer: a row exists, and the object is still a new one for the application.</summary>
        public bool Inserted { get; set; }

        /// <summary>Whether the Id was fixed already before the insert of this layer fixed it.</summary>
        public bool WasLinked { get; set; }

        /// <summary>For an insert of this layer that read a key back (D-135): what the object had before, so an undone layer makes it pending again.</summary>
        public (SpoKeyValue Pending, object Zero)? Generated { get; set; }

        /// <summary>A restore of a soft-deleted object was written in this layer.</summary>
        public bool Restored { get; set; }

        /// <summary>A delete was written in this layer, and which kind; the object stays tracked and marked until the block ends.</summary>
        public SpoChangeOperation? Deleted { get; set; }
    }

    private sealed class WrittenLayer
    {
        /// <summary>How many keys the block had made when this layer began (card P1.F16.4): those after it go with the layer when it is undone.</summary>
        public int KeyMark { get; init; }

        /// <summary>The records by object.</summary>
        public Dictionary<SPOLiteObject, WrittenRecord> Records { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>The records in the order of their first write.</summary>
        public List<WrittenRecord> Order { get; } = [];

        /// <summary>The link changes of many-to-many associations the commits of this layer wrote.</summary>
        public List<LinkChangeSet.Change>? Links { get; set; }

        /// <summary>The values the commits of this layer read back from columns the database fills (D-135).</summary>
        public List<DatabaseRead>? DatabaseReads { get; set; }

        /// <summary>The security-relevant types the bulk calls of this layer changed: the sinks hear of them when the block's transaction commits, and of none of them when it does not.</summary>
        public List<EntityMetadata>? SecurityTypes { get; set; }

        /// <summary>Revert audit markers taken off after a savepoint. A rollback puts them back with the changes they describe.</summary>
        public List<(SPOLiteObject Entity, Audit.AuditReconstructor.PendingRevert Revert)>? WrittenReverts { get; set; }

        /// <summary>The former locators of the files the commits of this layer moved to another person.</summary>
        public List<Guid>? MovedLocators { get; set; }
    }

    private sealed class TransactionScope(int attempt, SpoIsolationLevel? isolation) : ISpoTransactionScope
    {
        public int Attempt { get; } = attempt;

        public SpoIsolationLevel? Isolation { get; } = isolation;
    }

    private TransactionBlock? block;

    // Flows to the code of a running block and to what it calls or awaits, never back to the caller of ExecuteInTransaction.
    // Created with the first block, so an ObjectSpace that never runs one pays nothing.
    private AsyncLocal<object?>? blockFlow;

    public void ExecuteInTransaction(Action<ISpoTransactionScope> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        RunBlockAsync(false, scope =>
        {
            block(scope);
            return new ValueTask<bool>(true);
        }, options, cancellationToken).GetAwaiter().GetResult();
    }

    public TResult ExecuteInTransaction<TResult>(Func<ISpoTransactionScope, TResult> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return RunBlockAsync(false, scope => new ValueTask<TResult>(block(scope)), options, cancellationToken).GetAwaiter().GetResult();
    }

    public Task ExecuteInTransactionAsync(Func<ISpoTransactionScope, Task> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return RunBlockAsync(true, async scope =>
        {
            await block(scope);
            return true;
        }, options, cancellationToken);
    }

    public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<ISpoTransactionScope, Task<TResult>> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return RunBlockAsync(true, async scope => await block(scope), options, cancellationToken);
    }

    // One code path for the four forms: a sync block completes its ValueTask at once, so the sync forms never wait on a pending task.
    private async Task<TResult> RunBlockAsync<TResult>(bool async, Func<ISpoTransactionScope, ValueTask<TResult>> body, SpoTransactionOptions? options, CancellationToken ct)
    {
        RefuseRemote("ExecuteInTransaction");
        RefuseNested("ExecuteInTransaction");
        // The block is not one call that keeps the ObjectSpace busy: the calls inside it must run. Entering and leaving once applies
        // the rules of any call: disposed, discarded, another call in flight or another flow's block (SPO1010), a hook or an event
        // handler (SPO1085, D-123).
        Leave(Enter(CallKind.Commit, async ? "ExecuteInTransactionAsync" : "ExecuteInTransaction"));
        if (!async && IsBrowserHost)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser, CoreMessages.ObjectSpaceSyncCallInBrowser("ExecuteInTransactionAsync"));
        // Fail closed before a transaction opens: a commit inside the block and a block inside the block are savepoints.
        if (!model.Provider.Capabilities.Contains(SpoCapability.Savepoints))
            throw new SpoCapabilityMissingException(SpoCapability.Savepoints, model.Provider.Name);

        var retries = options?.Retries ?? 0;
        if (block is { } outer)
        {
            // The transaction is running: its isolation level is what it is, and only the whole of it can be run again.
            if (options?.Isolation is not null)
                throw OptionRefused(nameof(SpoTransactionOptions.Isolation));
            if (retries > 0)
                throw OptionRefused(nameof(SpoTransactionOptions.Retries));
            return await RunNestedBlockAsync(async, outer, body, ct);
        }

        // In the application's own transaction the block is a savepoint; FrankenSPO did not start that transaction (D-59), so it
        // can neither choose its level nor run it again.
        // Not opened yet means a connection of a data layer, which is never the application's (it opens at the block's first statement).
        var inApplicationTransaction = opened is IApplicationTransactionConnection { InApplicationTransaction: true };
        if (options?.Isolation is not null)
        {
            if (inApplicationTransaction)
                throw OptionRefused(nameof(SpoTransactionOptions.Isolation));
            if (!model.Provider.Capabilities.Contains(SpoCapability.TransactionIsolation))
                throw new SpoCapabilityMissingException(SpoCapability.TransactionIsolation, model.Provider.Name);
        }
        if (retries > 0)
        {
            if (inApplicationTransaction)
                throw OptionRefused(nameof(SpoTransactionOptions.Retries));
            // A retry discards the unsaved changes of the ObjectSpace; with none at the start, nothing of the caller's is lost.
            if (IsModifiedCore())
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RetriesNeedCleanObjectSpace, CoreMessages.ObjectSpaceRetriesNeedCleanObjectSpace);
        }
        ct.ThrowIfCancellationRequested();

        // D-86: the block runs again after a lock error that goes away by itself, and after nothing else: not after a cancellation,
        // not after a commit whose outcome is unknown, not after any other error. The failed run is rolled back in the database
        // (by its own end) and in memory, then a short pause lets the other transaction finish.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RunBlockOnceAsync(async, body, options, attempt, ct);
            }
            catch (Exception ex) when (ex is SpoTransientLockException or SpoTransientException && attempt <= retries && !disposed && !discarded)
            {
                Rollback();
                await PauseBeforeRetryAsync(async, attempt, ct);
            }
        }
    }

    // About 50, 150 and 400 milliseconds, each a little different every time so that two blocks that collided do not collide again
    // in step; a later retry waits like the third. The caller's token ends the pause.
    private static async Task PauseBeforeRetryAsync(bool async, int attempt, CancellationToken ct)
    {
        var milliseconds = attempt switch { 1 => 50, 2 => 150, _ => 400 };
        var pause = TimeSpan.FromMilliseconds(milliseconds * (0.75 + (Random.Shared.NextDouble() * 0.5)));
        if (async)
            await Task.Delay(pause, ct);
        else
        {
            ct.WaitHandle.WaitOne(pause);
            ct.ThrowIfCancellationRequested();
        }
    }

    private async Task<TResult> RunBlockOnceAsync<TResult>(bool async, Func<ISpoTransactionScope, ValueTask<TResult>> body, SpoTransactionOptions? options, int attempt, CancellationToken ct)
    {
        var start = new SpoTransactionStart(options?.LockWait ?? model.LockWait, options?.Isolation) { Block = true };
        var cancellation = BeginBlockScope(ct);
        ISpoTransaction? transaction = null;
        var failed = true;
        var uncertain = false;
        Exception? ended = null;
        List<(SPOLiteObject Entity, string Property)>? restoredReads = null; // read-back values the rollback put back, announced once the block is over
        TResult result;
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> accepted;
        List<LinkChangeSet.Change>? acceptedLinks = null;
        List<(Frelis.SPO.Core.Files.FileStoreEntry Store, Guid Id, string Class)>? removedContent = null;
        List<Exception>? afterCommitFailures = null;
        List<EntityMetadata>? securityTypes = null;
        try
        {
            var token = cancellation.Source.Token;
            await EnsureOpenAsync(async, token);
            await PayBlockReadAuditAsync(async, token).ConfigureAwait(false);
            transaction = await BeginOwnAsync(async, start, token);
            var flow = new object();
            (blockFlow ??= new AsyncLocal<object?>()).Value = flow;
            var running = block = new TransactionBlock(transaction, flow, new TransactionScope(attempt, options?.Isolation ?? transaction.Isolation)) { LockWait = start.LockWait };

            result = await body(running.Scope);
            ObjectDisposedException.ThrowIf(disposed, this);
            running.Failure?.Throw();
            await PayBlockReadAuditAsync(async, token).ConfigureAwait(false);
            // The last point where cancellation is observed; once the commit has started it runs to its end (D-29). A block that
            // swallowed the cancellation of one of its calls is still a cancelled block.
            ThrowIfBlockCancelled(ct, token);
            try
            {
                if (async) await transaction.CommitAsync(CancellationToken.None);
                else transaction.Commit();
            }
            catch (Exception ex)
            {
                // A constraint checked at the commit is a definite failure: the database rolled the transaction back (D-62).
                if (MapViolation(ex, null) is { } violation)
                    throw violation;
                // The commit may or may not have reached the database: nothing in memory can be trusted any more (D-29).
                uncertain = true;
                // The block may stand: a cache of security data must not outlive an unknown outcome, so the sinks are told (a refresh that finds nothing new costs little).
                TellDeferredSecurityChanges(running.Top.SecurityTypes);
                throw new SpoCommitUncertainException(WrittenSummary(running.Top), BuildWrittenResult(running.Top), ex);
            }
            failed = false;
            ClearAuditTexts(); // card P1.F26.47: the block's commit is the one its values were for
            // The keys the block made are real now: other ObjectSpaces of the layer may use them from the cache (card P1.F16.4).
            if (running.Keys is { } madeKeys && TenantKeyChain is { } keyChain)
                madeKeys.Publish(keyChain);
            // The block is committed: what it wrote is accepted.
            removedContent = running.RemovedContent;
            acceptedLinks = running.Top.Links is { Count: > 0 } linked ? [.. linked] : null;
            securityTypes = running.Top.SecurityTypes;
            afterCommitFailures = running.AfterCommitFailures;
            accepted = AcceptWritten(running.Top); // runs no application code (card P1.COLLCHG)
        }
        catch (Exception ex)
        {
            // D-86: whatever lock error leaves the block, also from the start of its transaction, leaves it as the typed one.
            if (LockError(ex) is { } locked)
            {
                ended = locked;
                throw locked;
            }
            ended = ex;
            throw;
        }
        finally
        {
            var running = block;
            // The cancellation of this block, by its caller's token or by Cancel(); any other OperationCanceledException is a failure (D-81).
            var cancelled = ended is OperationCanceledException && cancellation.Source.IsCancellationRequested;
            // A block that did not commit puts its objects back as they were before it; after an unknown outcome nothing in memory
            // can be trusted, so nothing is touched.
            if (failed && !uncertain && running is not null)
                for (var i = running.Layers.Count - 1; i >= 0; i--)
                    UndoWritten(running.Layers[i], ref restoredReads);
            FinishReadAuditTransaction(transaction, !failed && !uncertain);
            block = null;
            running?.Keys?.Dispose();
            if (failed || uncertain)
                EndServerCapture(); // the block hands nothing over (D-80)
            EndBlockScope(cancellation);
            // Without a commit, disposing rolls the transaction back. The block's own exception is the one that passes on: a
            // rollback that fails as well must not replace it.
            if (transaction is not null)
                try
                {
                    if (async) await transaction.DisposeAsync();
                    else transaction.Dispose();
                }
                catch when (failed)
                {
                }
            // Before the deferred audit events and before another run of the block: both need a connection that works.
            if (!disposed)
                await RootSpace.ReleaseLostConnectionAsync(async);
            RaiseRestoredReadBackEvents(restoredReads); // card P1.CR.2: the block is over, so a handler finds a free ObjectSpace
            // D-92, card P1.F15.5: write deferred security audit events on the same connection now that the block's transaction has ended.
            if (running?.SecurityAudits is { Count: > 0 } deferredAudits && connection is not null && !disposed)
                await Audit.AuditWriter.WriteSecurityEventsAsync(async, model, connection, context, SystemReason, deferredAudits).ConfigureAwait(false);
            // One outcome event for the block (D-79), unless a commit inside it already reported this very failure.
            if (ended is not null && !disposed && !ReferenceEquals(ended, running?.Reported))
                RaiseBlockOutcome(ended, cancelled);
            // Behind CommitFailed, which may still read the ObjectSpace, as with an uncertain plain commit (D-29).
            if (uncertain)
                discarded = true;
        }

        // The hooks and events behind the commit, once for the whole block and only now that it stands (D-124): a failure among
        // them is one SPO1087, and the block stays committed.
        await RunBlockAfterCommitAsync(async, accepted, acceptedLinks, removedContent, afterCommitFailures, securityTypes);
        return result;
    }

    // CommitCancelled or CommitFailed for a block that did not commit, then the state events of what the rollback put back. The
    // handlers run as inside a call (they may read state only), and nothing they throw replaces the block's own exception.
    private void RaiseBlockOutcome(Exception failure, bool cancelled)
    {
        bool nested;
        try
        {
            nested = Enter(CallKind.Commit, "ExecuteInTransaction", allowDiscarded: true);
        }
        catch (SpoObjectSpaceException)
        {
            return; // another call holds the ObjectSpace: the caller still gets the block's exception
        }
        try
        {
            RaiseCommitOutcome(failure, cancelled, SpoCommitPhase.Writing);
            RaiseStateChanges();
        }
#pragma warning disable CA1031 // a handler's exception must not replace the block's own, which the caller is about to get
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            Leave(nested);
        }
    }

    // The sinks hear of the classes a committed block changed when the hooks behind it cannot run; their own failures do not replace the one being thrown.
    private void TellDeferredSecurityChanges(List<EntityMetadata>? types)
    {
        if (types is null || model.SecurityChangeSinks.Count == 0)
            return;
        List<Exception>? ignored = null;
        foreach (var type in types)
            TellSecurityChanged(type, ref ignored);
    }

    // OnSaved and OnDeleted once per object the block wrote, ObjectSaved and ObjectDeleted, one Committed with everything, then the
    // state events. Run as the last phase of a commit call, so the hooks may call the ObjectSpace as they may behind a plain commit.
    private async ValueTask RunBlockAfterCommitAsync(bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> accepted,
        List<LinkChangeSet.Change>? links, List<(Frelis.SPO.Core.Files.FileStoreEntry Store, Guid Id, string Class)>? removedContent,
        List<Exception>? earlier, List<EntityMetadata>? securityTypes = null)
    {
        var nested = Enter(CallKind.Commit, async ? "ExecuteInTransactionAsync" : "ExecuteInTransaction");
        try
        {
            if (removedContent is not null)
                await DeleteContentRemovedByBlockAsync(async, KeepForApplication(removedContent));
            await RunAfterCommitHooksAsync(async, accepted, links, BuildResult(accepted, links, false), earlier: earlier, bulkSecurityTypes: securityTypes);
        }
        finally
        {
            Leave(nested);
        }
    }

    // A block inside a block is a savepoint: its exception undoes its own writes and passes on; the outer block decides what happens next.
    private async Task<TResult> RunNestedBlockAsync<TResult>(bool async, TransactionBlock outer, Func<ISpoTransactionScope, ValueTask<TResult>> body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Its own token cancels the inner block only; the outer block's cancellation reaches it too.
        var cancellation = ct.CanBeCanceled ? BeginBlockScope(ct) : default;
        try
        {
            var token = ct.CanBeCanceled ? cancellation.Source.Token : blockToken;
            var savepoint = await OpenSavepointAsync(async, outer, token);
            var layer = new WrittenLayer { KeyMark = outer.Keys?.Count ?? 0 };
            var failureMark = outer.AfterCommitFailures?.Count ?? 0;
            outer.Layers.Add(layer);
            TResult result;
            try
            {
                result = await body(outer.Scope);
                await PayBlockReadAuditAsync(async, token).ConfigureAwait(false);
                ThrowIfBlockCancelled(ct, token);
            }
            catch (Exception failure)
            {
                await UndoSavepointAsync(async, outer, savepoint, failure);
                // The objects the inner block wrote are again what they were when it started; what the outer block wrote before stays.
                outer.Layers.Remove(layer);
                // Before the restored values are announced: a handler may commit on the outer layer, and what it writes there stays.
                outer.Keys?.Truncate(layer.KeyMark); // the savepoint took their rows back
                if (outer.AfterCommitFailures is { } failures)
                {
                    // Of writes the savepoint took back; an in-memory hook's failure stays, its object was accepted for good.
                    var kept = outer.InMemoryFailures;
                    var to = failureMark;
                    HashSet<int>? keptAfter = null;
                    for (var i = failureMark; i < failures.Count; i++)
                    {
                        if (kept is null || !kept.Contains(i))
                            continue;
                        failures[to] = failures[i];
                        (keptAfter ??= []).Add(to++);
                    }
                    failures.RemoveRange(to, failures.Count - to);
                    if (kept is not null)
                    {
                        kept.RemoveWhere(i => i >= failureMark);
                        if (keptAfter is not null)
                            kept.UnionWith(keptAfter);
                    }
                    if (failures.Count == 0)
                        outer.AfterCommitFailures = null; // an empty list would still be reported as an error
                }
                List<(SPOLiteObject Entity, string Property)>? nestedRestored = null;
                UndoWritten(layer, ref nestedRestored);
                RaiseRestoredReadBackEvents(nestedRestored);
                throw;
            }
            // Its writes belong to the outer block now, also when the release fails: the outer block's end then undoes them.
            outer.Layers.Remove(layer);
            JoinWritten(outer.Top, layer);
            await ReleaseSavepointAsync(async, outer, savepoint);
            return result;
        }
        finally
        {
            if (ct.CanBeCanceled)
                EndBlockScope(cancellation);
        }
    }

    // The caller's own token when it is the one that was cancelled, so the caller recognises its cancellation.
    private static void ThrowIfBlockCancelled(CancellationToken caller, CancellationToken blockToken)
    {
        caller.ThrowIfCancellationRequested();
        blockToken.ThrowIfCancellationRequested();
    }

    private static SpoObjectSpaceException OptionRefused(string option) =>
        new(SpoObjectSpaceException.TransactionOptionRefused, CoreMessages.ObjectSpaceTransactionOptionRefused(option));

    // Names are spo_<depth>_<n>: generated from two counters, never from input (D-86).
    private static async Task<SpoSavepoint> OpenSavepointAsync(bool async, TransactionBlock running, CancellationToken ct)
    {
        var savepoint = new SpoSavepoint(running.Depth + 1, running.Sequence + 1);
        if (async) await running.Transaction.CreateSavepointAsync(savepoint, ct);
        else running.Transaction.CreateSavepoint(savepoint);
        running.Depth++;
        running.Sequence++;
        return savepoint;
    }

    // Not cancelled: the work behind the savepoint is done, and a half-ended savepoint would leave the counters wrong.
    private static async Task ReleaseSavepointAsync(bool async, TransactionBlock running, SpoSavepoint savepoint)
    {
        running.Depth--;
        try
        {
            if (async) await running.Transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            else running.Transaction.ReleaseSavepoint(savepoint);
        }
        catch (Exception ex)
        {
            running.Failure ??= ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    // Called while <paramref name="cause"/> is on its way out. When the rollback fails too (a broken connection, a transaction the
    // database has doomed and will only roll back as a whole), the transaction can no longer be used: the block must not commit,
    // whatever its code does with the error it saw. The cause is kept for the end of the block, since it says why.
    private static async Task UndoSavepointAsync(bool async, TransactionBlock running, SpoSavepoint savepoint, Exception cause)
    {
        running.Depth--;
        running.ReadAuditRollbackVersion++;
        try
        {
            if (async) await running.Transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            else running.Transaction.RollbackToSavepoint(savepoint);
        }
        catch (Exception)
        {
            running.Failure ??= ExceptionDispatchInfo.Capture(cause);
        }
    }

    // ---- the written-in-block record (D-86): a commit inside a block writes, the block's end accepts or undoes

    private WrittenRecord? FindWritten(SPOLiteObject entity)
    {
        if (block is not { } running)
            return null;
        for (var i = running.Layers.Count - 1; i >= 0; i--)
            if (running.Layers[i].Records.TryGetValue(entity, out var record))
                return record;
        return null;
    }

    /// <summary>Whether a commit of the running block wrote the object, so it waits for the block's end.</summary>
    private bool IsWrittenInBlock(SPOLiteObject entity) => block is not null && FindWritten(entity) is not null;

    /// <summary>Whether the running block inserted the object: its row exists, and it is a new object until the block commits.</summary>
    private bool IsInsertedInBlock(SPOLiteObject entity)
    {
        if (block is not { } running)
            return false;
        for (var i = 0; i < running.Layers.Count; i++)
            if (running.Layers[i].Records.TryGetValue(entity, out var record) && record.Inserted)
                return true;
        return false;
    }

    /// <summary>
    /// What had changed on the object since load when the running block wrote it: the oldest value of every slot the block's commits
    /// took off the object. Null outside a block and for an object the block did not write.
    /// </summary>
    private SpoChangeSnapshot? ChangedBeforeBlock(SPOLiteObject entity)
    {
        if (block is not { } running)
            return null;
        SpoChangeSnapshot? oldest = null;
        var shared = true;
        // From the outermost layer in: the first one that knows a slot has its oldest value.
        for (var i = 0; i < running.Layers.Count; i++)
        {
            if (!running.Layers[i].Records.TryGetValue(entity, out var record) || record.Changes is not { } changes)
                continue;
            if (oldest is null)
            {
                oldest = changes;
                continue;
            }
            if (shared)
            {
                // Two layers know the object (a block inside a block wrote it again): a copy, so no layer's own snapshot grows.
                var copy = new SpoChangeSnapshot();
                copy.Absorb(oldest);
                oldest = copy;
                shared = false;
            }
            oldest.Absorb(changes);
        }
        return oldest;
    }

    // Behind the statements of a commit inside a block. The values the save set (stamps, version) are on the objects; nothing is
    // accepted. The objects are made to look, to the next commit of the block, like what their rows now are: an inserted object
    // is a stored one, the change bits start again, a written delete is settled. What the application is told comes from the record.
    private void NoteWritten(
        TransactionBlock running, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending,
        List<SystemFieldRestore>? stamped, List<LinkChangeSet.Change>? links, List<AssignedNumber>? numbers, List<DatabaseRead>? databaseReads)
    {
        var layer = running.Top;
        for (var i = 0; i < pending.Count; i++)
        {
            var (tracked, version, operation) = pending[i];
            var entity = tracked.Entity;
            if (!layer.Records.TryGetValue(entity, out var record))
            {
                record = new WrittenRecord(tracked) { VersionBefore = tracked.Info.HasVersion ? entity.SystemVersion : null };
                layer.Records.Add(entity, record);
                layer.Order.Add(record);
            }
            if (version is { } saved)
                entity.SystemVersion = saved; // a system write: the commit never dirties its own object (D-106)
            if (entity.SpoTakeChanges() is { } taken)
            {
                if (record.Changes is null)
                    record.Changes = taken;
                else
                    record.Changes.Absorb(taken);
            }

            switch (operation)
            {
                case SpoChangeOperation.Added:
                    record.Inserted = true;
                    record.WasLinked = entity.SpoIsLinked;
                    entity.SpoFreezeId(); // the row has this Id (D-110)
                    tracked.IsNew = false;
                    break;
                case SpoChangeOperation.Restored:
                    record.Restored = true;
                    tracked.PendingRestore = false;
                    break;
                case SpoChangeOperation.Deleted or SpoChangeOperation.Purged:
                    record.Deleted = operation;
                    tracked.Settled = true;
                    break;
            }
        }

        // D-135: the keys this commit read back stand or fall with the layer, and are announced when the block commits.
        if (generatedKeys is not null)
        {
            foreach (var (tracked, pendingKey, zero) in generatedKeys)
                layer.Records[tracked.Entity].Generated = (pendingKey, zero); // Safe: every inserted object has its record above
            generatedKeys = null;
        }

        // The system fields as they were before this commit stamped them, for the objects this layer writes for the first time.
        if (stamped is not null)
            for (var i = 0; i < stamped.Count; i++)
                if (layer.Records.TryGetValue(stamped[i].Entity, out var record) && record.Before is null)
                    record.Before = stamped[i];

        if (numbers is not null)
            for (var i = 0; i < numbers.Count; i++)
                if (layer.Records.TryGetValue(numbers[i].Tracked.Entity, out var record))
                    (record.Numbers ??= []).Add(numbers[i]);

        // D-135: what this commit read back from the database, to take off again if the layer fails.
        if (databaseReads is { Count: > 0 })
            (layer.DatabaseReads ??= []).AddRange(databaseReads);

        // The written link changes are no longer pending for the next commit of the block; the layer keeps them for a rollback.
        if (links is { Count: > 0 })
        {
            (layer.Links ??= []).AddRange(links);
            if (linkChanges is not null)
            {
                linkChanges.RemoveWhere(links.Contains);
                if (linkChanges.Count == 0)
                    linkChanges = null;
            }
        }
    }

    // The block of this layer failed: its rows are gone, so its objects are again what they were when it started. System fields
    // and the version go back through the system path; the user's values stay, and are changed again in every slot the layer wrote.
    private void UndoWritten(WrittenLayer layer, ref List<(SPOLiteObject Entity, string Property)>? restoredReads)
    {
        if (layer.DatabaseReads is { } read)
            RestoreDatabaseReads(read, ref restoredReads);
        if (layer.WrittenReverts is { } reverts)
            Audit.AuditReconstructor.RestoreWrittenReverts(reverts);
        foreach (var locator in layer.MovedLocators ?? [])
            fileWork?.MovedLocators?.Remove(locator); // the rows name the former content again
        List<Tracked>? inserted = null;
        for (var i = layer.Order.Count - 1; i >= 0; i--)
        {
            var record = layer.Order[i];
            var (tracked, entity) = (record.Tracked, record.Tracked.Entity);
            // D-135: the rows are gone, so the key goes too; what refers to the object holds it and reads 0 again.
            if (record.Generated is { } generated)
                RestoreKey(tracked, generated.Pending, generated.Zero);
            record.Before?.Restore();
            if (record.VersionBefore is { } version)
                entity.SystemVersion = version;
            if (record.Changes is { } changes)
            {
                entity.SpoPutBackChanges(changes);
                // Its row no longer says what it refers to; a superset is safe, and the next commit prunes it.
                (movedReferences ??= new HashSet<SPOLiteObject>(ReferenceEqualityComparer.Instance)).Add(entity);
            }
            // Behind the change bits: a number this layer assigned is not a change of the application.
            if (record.Numbers is { } numbers)
                RestoreNumbers(numbers);
            if (record.Restored)
                tracked.PendingRestore = true;
            if (record.Deleted is not null)
                tracked.Settled = false; // still marked for delete: the next commit writes it
            AddCandidate(tracked); // whatever this layer wrote is pending again
            if (record.Inserted)
            {
                tracked.IsNew = true;
                if (!record.WasLinked)
                    entity.SpoUnfreezeId();
                // A new object that was also deleted inside the block was never stored: it leaves, as Delete of a new object does.
                if (tracked.PendingDelete)
                {
                    Forget(tracked);
                    Note(SpoObjectsChangeKind.Removed, entity);
                }
                else
                    (inserted ??= []).Add(tracked);
            }
        }

        // New again, in front of the objects created since, in the order they were first written.
        if (inserted is not null)
        {
            inserted.Reverse();
            AddedW.InsertRange(0, inserted);
        }
        if (layer.Links is { } links)
            for (var i = 0; i < links.Count; i++)
                (linkChanges ??= new()).Record(links[i].Link, links[i].First, links[i].Second, links[i].Added);
    }

    // An inner block ended normally: what it wrote now stands or falls with the block around it.
    private static void JoinWritten(WrittenLayer outer, WrittenLayer inner)
    {
        for (var i = 0; i < inner.Order.Count; i++)
        {
            var record = inner.Order[i];
            if (!outer.Records.TryGetValue(record.Tracked.Entity, out var earlier))
            {
                outer.Records.Add(record.Tracked.Entity, record);
                outer.Order.Add(record);
                continue;
            }
            // The outer layer's values are the older ones: its "before" stays, and so does the older value of every slot.
            earlier.Before ??= record.Before;
            if (earlier.Changes is null)
                earlier.Changes = record.Changes;
            else if (record.Changes is { } later)
                earlier.Changes.Absorb(later);
            if (record.Inserted)
                (earlier.Inserted, earlier.WasLinked) = (true, record.WasLinked);
            earlier.Generated ??= record.Generated;
            if (record.Numbers is { } numbers)
                (earlier.Numbers ??= []).AddRange(numbers);
            earlier.Restored |= record.Restored;
            earlier.Deleted ??= record.Deleted;
        }
        if (inner.Links is { } links)
            (outer.Links ??= []).AddRange(links);
        if (inner.DatabaseReads is { } read)
            (outer.DatabaseReads ??= []).AddRange(read);
        if (inner.SecurityTypes is { } security)
            foreach (var type in security)
                if (!(outer.SecurityTypes ??= []).Contains(type))
                    outer.SecurityTypes.Add(type);
        if (inner.WrittenReverts is { } reverts)
            (outer.WrittenReverts ??= []).AddRange(reverts);
        if (inner.MovedLocators is { } locators)
            (outer.MovedLocators ??= []).AddRange(locators);
    }

    // The block committed: its rows stand. An inserted object is a saved one, a deleted object leaves the ObjectSpace, and what a
    // setter changed since the block last wrote an object stays changed.
    // Returns what the block committed, one entry per object in the order of its first write, for the hooks and events behind the
    // commit: the last word counts, so an object the block deleted is a deleted one, whatever the block did to it before.
    private List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> AcceptWritten(WrittenLayer layer)
    {
        var accepted = new List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>(layer.Order.Count);
        List<Tracked>? left = null;
        for (var i = 0; i < layer.Order.Count; i++)
        {
            var record = layer.Order[i];
            var tracked = record.Tracked;
            accepted.Add((tracked, null, record.Deleted
                ?? (record.Inserted ? SpoChangeOperation.Added : record.Restored ? SpoChangeOperation.Restored : SpoChangeOperation.Updated)));
            if (record.Inserted)
                tracked.Entity.SpoMarkCommitted();
            if (record.Generated is { } generated)
                (generatedKeys ??= []).Add((tracked, generated.Pending, generated.Zero));
            if (record.Deleted is null || tracked.Forgotten)
                continue;
            tracked.Settled = false;
            if (model.Links.Count > 0)
                (left ??= []).Add(tracked);
            Queue(CollectionNote.Left, tracked); // a committed delete takes the child out of its owner's loaded collection (D-83)
            Ungroup(tracked);
            map.Remove((tracked.Info.Identity, tracked.Key)); // a later GetObjectByKey reads the row and finds it hidden or gone
            tracked.Entity.SpoDetach();
        }
        if (left is not null)
            AfterLinksCommitted(null, left);
        return accepted;
    }

    // For an unknown outcome (D-29): one entry per object the block wrote, in the order of the first write. An object that was
    // inserted and then removed for good inside the block has no row either way and is left out.
    private static SpoChangeSummary[] WrittenSummary(WrittenLayer layer)
    {
        var summary = new List<SpoChangeSummary>(layer.Order.Count);
        for (var i = 0; i < layer.Order.Count; i++)
        {
            var record = layer.Order[i];
            var tracked = record.Tracked;
            var hardDelete = record.Deleted is SpoChangeOperation.Purged || (record.Deleted is not null && !tracked.Info.HasSoftDelete);
            if (record.Inserted && hardDelete)
                continue;
            var operation = record.Inserted ? SpoChangeOperation.Added
                : record.Deleted ?? (record.Restored ? SpoChangeOperation.Restored : SpoChangeOperation.Updated);
            summary.Add(new SpoChangeSummary(tracked.Info.Metadata.ClrName, tracked.Key, operation));
        }
        return [.. summary];
    }
}
