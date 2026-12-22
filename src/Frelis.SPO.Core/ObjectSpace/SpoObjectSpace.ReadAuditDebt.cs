using System.Runtime.ExceptionServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    // A single optional state on the root keeps ObjectSpaces without Reads the same size. Only an audited commit
    // or a failed read creates the state; only a failed read creates the owed-record list.
    private sealed class ReadAuditState
    {
        public ISpoTransaction? CommitTransaction { get; set; }
        public List<ReadAuditRecord>? Owed { get; set; }
        public ISpoTransaction? PaidInTransaction { get; set; }
        public int PaidAtRollbackVersion { get; set; }
        public int FailedReadsInTransaction { get; set; }
        public ExceptionDispatchInfo? LimitFailure { get; set; }
        public ExceptionDispatchInfo? CommitFailure { get; set; }
    }

    private ReadAuditState? readAuditState;
    private const int FailedReadLimit = 100;

    private bool HasUnpaidReadAudit => readAuditState is { Owed: not null } state &&
        (state.PaidInTransaction is null || !ReferenceEquals(state.PaidInTransaction, ReadAuditTransaction)
         || state.PaidAtRollbackVersion != (block?.ReadAuditRollbackVersion ?? 0));

    private void EndCommitReadAuditTransaction()
    {
        if (readAuditState is not { } state)
            return;
        state.CommitTransaction = null;
        if (state.Owed is null)
            readAuditState = null;
    }

    internal async ValueTask WriteReadAuditAsync(
        bool async, ISpoConnection conn, ISpoTransaction? transaction, ReadAuditRecord record, CancellationToken ct)
    {
        var root = RootSpace;
        try
        {
            await root.WritePreparedReadAuditAsync(async, conn, transaction, record, ct, retry: false).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            root.OweReadAudit(record, failure);
            throw;
        }
    }

    private static ReadAuditRecord KeepReadAudit(ReadAuditRecord record) => record.Keys is { } keys
        ? record with { Keys = keys.Select(key => key.Length <= AuditTables.EntityKeyLength ? key : key[..AuditTables.EntityKeyLength]).ToArray() }
        : record;

    private async ValueTask RecordReadAuditBatchAsync(bool async, ISpoConnection conn, ISpoTransaction? transaction,
        ReadAuditChannel? channel, IReadOnlyList<ReadAuditRecord> records, CancellationToken ct)
    {
        for (var i = 0; i < records.Count; i++)
        {
            try
            {
                await ReadAuditRecorder.RecordPreparedAsync(async, model, conn, transaction, channel, records[i], ct, this).ConfigureAwait(false);
            }
            catch
            {
                // The failing record itself is already owed. The remaining records describe the same read and share its limit count.
                if (model.AuditOptions.FailureMode == Frelis.SPO.Abstractions.Audit.SpoAuditFailure.Block)
                    for (var remaining = i + 1; remaining < records.Count; remaining++)
                        RootSpace.readAuditState!.Owed!.Add(KeepReadAudit(records[remaining]));
                throw;
            }
        }
    }

    private void OweReadAudit(ReadAuditRecord record, Exception failure)
    {
        var state = readAuditState ??= new ReadAuditState();
        (state.Owed ??= []).Add(KeepReadAudit(record));
        state.PaidInTransaction = null;
        if (ReadAuditTransaction is not null && ++state.FailedReadsInTransaction >= FailedReadLimit)
            state.LimitFailure ??= ExceptionDispatchInfo.Capture(failure);
    }

    // In a transaction controlled by the ObjectSpace, a savepoint keeps the header and its keys atomic and lets PostgreSQL continue
    // after a failed statement. Operations owning their own transaction are responsible for its rollback.
    private async ValueTask WritePreparedReadAuditAsync(
        bool async, ISpoConnection conn, ISpoTransaction? transaction, ReadAuditRecord record, CancellationToken ct, bool retry)
    {
        if (transaction is null || !ReferenceEquals(transaction, ReadAuditTransaction))
        {
            await ReadAuditRecorder.WriteOneAsync(async, model, conn, transaction, record, ct, retry).ConfigureAwait(false);
            return;
        }

        block?.Failure?.Throw();
        readAuditState?.CommitFailure?.Throw();
        if (!model.Provider.Capabilities.Contains(SpoCapability.Savepoints))
        {
            try
            {
                await ReadAuditRecorder.WriteOneAsync(async, model, conn, transaction, record, ct, retry).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                // A failed header/key pair cannot be allowed to commit, even if a hook swallows the error.
                DoomReadAuditTransaction(failure);
                throw;
            }
            return;
        }

        SpoSavepoint savepoint;
        try
        {
            savepoint = await OpenRunSavepointAsync(async, transaction, ct).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            DoomReadAuditTransaction(failure);
            throw;
        }
        try
        {
            await ReadAuditRecorder.WriteOneAsync(async, model, conn, transaction, record, ct, retry).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            try
            {
                await RollbackRunAsync(async, transaction, savepoint).ConfigureAwait(false);
            }
            catch (Exception)
            {
                DoomReadAuditTransaction(failure);
            }
            throw;
        }
        try
        {
            await ReleaseRunAsync(async, transaction, savepoint).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            DoomReadAuditTransaction(failure);
            throw;
        }
    }

    private void DoomReadAuditTransaction(Exception failure)
    {
        if (block is { } running)
            running.Failure ??= ExceptionDispatchInfo.Capture(failure);
        else
            (readAuditState ??= new ReadAuditState()).CommitFailure ??= ExceptionDispatchInfo.Capture(failure);
    }

    private async ValueTask PayOwedReadAuditAsync(bool async, CancellationToken ct)
    {
        // Called on the root while its ObjectSpace tree is held by the current call.
        if (readAuditState is not { } state)
            return;
        state.CommitFailure?.Throw();
        if (!HasUnpaidReadAudit)
            return;

        await EnsureOpenAsync(async, ct).ConfigureAwait(false);
        var owed = state.Owed!;
        if (ReadAuditTransaction is { } transaction)
        {
            // Stable IDs detect an entry already written in this transaction. Keep the failed records until it actually commits.
            foreach (var record in owed)
                await WritePreparedReadAuditAsync(async, connection, transaction, record, ct, retry: true).ConfigureAwait(false);
            state.PaidInTransaction = transaction;
            state.PaidAtRollbackVersion = block?.ReadAuditRollbackVersion ?? 0;
            return;
        }

        while (owed.Count > 0)
        {
            await WritePreparedReadAuditAsync(async, connection, null, owed[0], ct, retry: true).ConfigureAwait(false);
            owed.RemoveAt(0);
        }
        state.Owed = null;
        state.PaidInTransaction = null;
        if (state.CommitTransaction is null)
            readAuditState = null;
    }

    private async ValueTask PayBlockReadAuditAsync(bool async, CancellationToken ct)
    {
        if (readAuditState?.Owed is null)
            return;

        // A block permits separate calls. Hold the tree during the debt write at its boundaries.
        var nested = Enter(CallKind.Commit, async ? "ExecuteInTransactionAsync" : "ExecuteInTransaction");
        try
        {
            await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private void FinishReadAuditTransaction(ISpoTransaction? transaction, bool committed)
    {
        if (readAuditState is not { } state)
            return;
        if (transaction is not null && ReferenceEquals(state.PaidInTransaction, transaction))
        {
            if (committed)
                state.Owed = null;
            state.PaidInTransaction = null;
        }
        state.FailedReadsInTransaction = 0;
        state.LimitFailure = null;
        state.CommitFailure = null;
        if (state.CommitTransaction is null && state.Owed is null)
            readAuditState = null;
    }

    private void DiscardReadAuditDebt()
    {
        // Objects may outlive their Space. Release the record contents, but retain the barrier so an already-loaded
        // generated navigation cannot expose a withheld row after the ObjectSpace has been disposed.
        if (readAuditState is not { } state)
            return;
        state.Owed?.Clear();
        state.PaidInTransaction = null;
        state.LimitFailure = null;
        state.CommitFailure = null;
    }

    private ValueTask<CancellationToken> BeginReadCallAsync(bool nested, CancellationToken caller, bool async, string asyncName)
    {
        var token = BeginCall(nested, caller, async, asyncName);
        var root = RootSpace;
        return root.readAuditState?.Owed is not null ? root.GuardReadAndReturnTokenAsync(async, token) : ValueTask.FromResult(token);
    }

    private ValueTask<CancellationToken> GuardReadAndReturnTokenAsync(bool async, CancellationToken ct)
    {
        readAuditState?.LimitFailure?.Throw();
        return PayAndReturnTokenAsync(async, ct);
    }

    private ValueTask<CancellationToken> BeginCommitCallAsync(bool nested, CancellationToken caller, bool async, string asyncName)
    {
        var token = BeginCall(nested, caller, async, asyncName);
        var root = RootSpace;
        return root.readAuditState?.Owed is not null ? root.PayAndReturnTokenAsync(async, token) : ValueTask.FromResult(token);
    }

    private ValueTask PayMemoryCommitReadAuditAsync(bool async, CancellationToken ct)
    {
        var root = RootSpace;
        if (!async && IsBrowserHost && root.HasUnpaidReadAudit)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser,
                CoreMessages.ObjectSpaceSyncCallInBrowser("CommitChangesAsync"));
        return root.PayOwedReadAuditAsync(async, ct);
    }

    private async ValueTask<CancellationToken> PayAndReturnTokenAsync(bool async, CancellationToken ct)
    {
        await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
        return ct;
    }

    // State and already-loaded navigation reads have no cancellation scope unless they need to pay a debt.
    private bool EnterMemoryRead(string call)
    {
        var nested = Enter(CallKind.Read, call);
        try
        {
            var root = RootSpace;
            if (root.readAuditState is { Owed: not null } state)
            {
                state.LimitFailure?.Throw();
                if (root.HasUnpaidReadAudit)
                {
                    var token = BeginCall(nested, default, false, "GetObjectByKeyAsync");
                    root.PayOwedReadAuditAsync(false, token).GetAwaiter().GetResult();
                }
            }
            return nested;
        }
        catch
        {
            Leave(nested);
            throw;
        }
    }

    void ISpoObjectOwner.CheckReadAudit()
    {
        var root = RootSpace;
        if (root.readAuditState is not { Owed: not null } state)
            return;
        state.LimitFailure?.Throw();
        if (root.HasUnpaidReadAudit)
            Leave(EnterMemoryRead("Navigation"));
    }

    Task ISpoObjectOwner.CheckReadAuditAsync(CancellationToken ct)
    {
        var root = RootSpace;
        if (root.readAuditState is not { Owed: not null } state)
            return Task.CompletedTask;
        return root.HasUnpaidReadAudit || state.LimitFailure is not null ? PayNavigationReadAuditAsync(ct) : Task.CompletedTask;
    }

    private async Task PayNavigationReadAuditAsync(CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "Navigation");
        try
        {
            await BeginReadCallAsync(nested, ct, true, "LoadAsync").ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }
}
