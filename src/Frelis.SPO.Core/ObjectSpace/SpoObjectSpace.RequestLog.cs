using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

// The request log of a middle-tier server (card P1.F26.9, D-164 (4)): the marker reads and writes that run outside a change-set apply (the replay
// check, the void marker of outcome, the purge) need the ObjectSpace's connection. They get it only through this entry, for the opted-in system table
// spo_requests, and never through the row scope: a marker is addressed by its full key (tenant, user, request id), not by the caller's filters.
internal sealed partial class SpoObjectSpace
{
    /// <summary>The request log of the model, or null when the model did not opt in (<c>UseRemoteRequestLog</c>).</summary>
    internal SchemaTable? RequestLogTable => model.RequestTable;

    /// <summary>
    /// Tells the trace that the next statements are the request log's (card P1.F26.24b): its table name as the entity, so a marker read or write is
    /// not traced as a statement of the class the ObjectSpace touched last.
    /// </summary>
    internal void TraceRequestLog(SpoTraceOperation operation) => trace?.Set(operation, model.RequestTable?.Name);

    /// <summary>The time of a new marker, from the model's clock (so a test controls it), in whole microseconds.</summary>
    // Card P1.F26.12a: cut to what the database stores; a PostgreSQL or SQL Server marker with the clock's finer ticks failed every commit, void and
    // action with SPO1022. Card P1.F26.24: always whole microseconds, which every provider stores, not only where the model knows the provider's
    // precision (SpoModel.UtcNow): a wrapped provider hides it, and the marker is the server's own row, never one an application compares exactly.
    internal DateTime RequestLogNow => WholeMicroseconds(model.UtcNow());

    internal static DateTime WholeMicroseconds(DateTime utc) => new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

    /// <summary>Whether a deleted row of the class stays as a soft-deleted row (a replay answers it with its row) or is gone (a hard delete).</summary>
    internal bool ServerKeepsDeletedRows(Guid entity) => ServerEntity(entity).HasSoftDelete;

    /// <summary>
    /// Runs <paramref name="work"/> with the ObjectSpace's connection, inside a transaction of its own when <paramref name="transactional"/>: committed
    /// when the work returns, rolled back when it throws. For the request log only; refused on a model without one and on a remote ObjectSpace.
    /// </summary>
    /// <remarks>A lock timeout or deadlock arrives as its typed exception, as from any other call. The trace sees the statements as
    /// <paramref name="traceAs"/> of the request log table, never as those of the class the ObjectSpace last touched.</remarks>
    internal async Task<T> RunOnRequestLogAsync<T>(bool async, bool transactional, Func<ISpoConnection, ISpoTransaction?, CancellationToken, Task<T>> work,
        CancellationToken ct, SpoTraceOperation traceAs = SpoTraceOperation.Get)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (remote is not null || model.RequestTable is null)
            throw new InvalidOperationException("The request log runs on a server ObjectSpace of a model that has it.");
        var nested = Enter(CallKind.Read, "RequestLog");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "RequestLogAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            TraceRequestLog(traceAs);
            if (!transactional)
                return await work(connection, null, ct);
            var transaction = await BeginOwnAsync(async, new SpoTransactionStart(model.LockWait), ct);
            try
            {
                var result = await work(connection, transaction, ct);
                if (async)
                    await transaction.CommitAsync(CancellationToken.None);
                else
                    transaction.Commit();
                return result;
            }
            finally
            {
                if (async)
                    await transaction.DisposeAsync();
                else
                    transaction.Dispose();
            }
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> with the ObjectSpace's connection and the transaction of the running <c>ExecuteInTransaction</c> block, so that
    /// what it writes commits or rolls back with the block (card P1.F26.11: the marker of a named server action). For the request log only; refused
    /// outside a block, on a model without the log and on a remote ObjectSpace.
    /// </summary>
    /// <remarks>Called from the block's own code, so it runs on the block's flow like any other call inside it.</remarks>
    internal async Task RunInBlockOnRequestLogAsync(Func<ISpoConnection, ISpoTransaction, CancellationToken, Task> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (remote is not null || model.RequestTable is null)
            throw new InvalidOperationException("The request log runs on a server ObjectSpace of a model that has it.");
        if (block is not { } running)
            throw new InvalidOperationException("The request log entry of a block runs only inside ExecuteInTransaction.");
        var nested = Enter(CallKind.Read, "RequestLog");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, true, "RequestLogAsync").ConfigureAwait(false);
            TraceRequestLog(SpoTraceOperation.Insert);
            await work(connection, running.Transaction, ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }
}
