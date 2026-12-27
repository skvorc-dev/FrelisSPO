using Frelis.SPO.Core.Schema;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Batched inserts (card P1.F6.9, D-96): a run of new rows of one entity is sent as multi-row INSERT statements.
internal sealed partial class SpoObjectSpace
{
    // The statement sizes: a run is split greedily into the largest sizes that fit, so the number of statement texts stays small (one cached
    // command per size and table). Never above BatchSize or what the provider's parameter limit allows for the table's columns.
    private static readonly int[] BatchSizes = [100, 64, 32, 16, 8, 4, 2, 1];

    private Action<ISpoRowWriter, int>? batchWriter;
    private List<Tracked>? batchRun;
    private int batchOffset;


    /// <summary>What the commit needs to probe after a failed insert of a soft-delete entity: the keys that may be held by a deleted row (D-110).</summary>
    private sealed class InsertProbe
    {
        public EntityInfo? Info { get; private set; }

        public IReadOnlyList<SpoKeyValue>? Keys { get; private set; }

        public SpoUniqueViolationException? Violation { get; private set; }

        public void Set(EntityInfo info, IReadOnlyList<SpoKeyValue> keys, SpoUniqueViolationException violation) =>
            (Info, Keys, Violation) = (info, keys, violation);
    }

    // The most rows one statement may carry for a table: BatchSize, and what the parameter limit leaves for its columns.
    private int BatchCap(SpoRowTable rows) => Math.Max(1, Math.Min(BatchSize, model.MaxParameters / Math.Max(1, rows.Table.Columns.Count)));

    // The layer's setting, or the provider's default (card P1.F6.9).
    private int BatchSize => rowConnection?.RowBindingIdentity is ExistingColumnMap { NeedsCustomStatements: true } ? 1 : model.BatchSize ?? Dialect?.DefaultBatchSize ?? 1;

    private static int BatchSizeFor(int rows, int cap)
    {
        var limit = Math.Min(rows, cap);
        foreach (var size in BatchSizes)
            if (size <= limit)
                return size;
        return 1;
    }

    // Writes the rows of the run: statements of the bucket sizes, one after the other. The rows of one statement are written or none is.
    // A failed statement cannot say which of its rows failed: the run's rows are written again one by one behind a savepoint (RunBatchAsync), and
    // the row that fails then names itself. For the one error that depends on the row (a key held by a deleted row, D-110) the keys of the
    // statement's rows are kept for the probe that runs after the rollback.
    private async ValueTask InsertRunAsync(bool async, ISpoTransaction transaction, EntityInfo info, List<Tracked> run,
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, InsertProbe probe, CancellationToken ct)
    {
        // A hierarchy class has no typed rows of its own (card P1.F6.9b): its levels are written through boxed rows, level by level.
        var levels = info.Levels;
        var rows = levels is null ? TypedRowsOf(info)! : null; // Safe: the run was started for an entity that has typed rows or levels that can be batched.
        var cap = rows is not null ? BatchCap(rows) : LevelsCap(levels!);
        var done = 0;
        while (done < run.Count)
        {
            var size = BatchSizeFor(run.Count - done, cap);
            var first = done;
            Checkpoint(ct); // a statement boundary (D-81)
            if (size == 1)
                await InsertOneAsync(async, transaction, info, run[first], probe, ct);
            else
            {
                try
                {
                    await RunBatchAsync(async, transaction, SpoTraceOperation.Insert, info, info.Table.Name, info.Metadata.ClrName, size,
                        () => rows is not null
                            ? InsertManyAsync(async, transaction, info, rows, run, first, size, ct)
                            : InsertLevelsManyAsync(async, transaction, info, levels!, run, first, size, ct),
                        i => InsertOneAsync(async, transaction, info, run[first + i], probe, ct),
                        i => run[first + i].Key, ct);
                }
                catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                {
                    // No savepoint to go back to, or the error is not one the rows can tell apart: the statement's keys are probed as before.
                    if (info.HasSoftDelete && violation is SpoUniqueViolationException unique && IsKeyViolation(info, unique))
                        probe.Set(info, [.. run.GetRange(first, size).Select(static t => t.Key)], unique);
                    throw violation;
                }
            }
            for (var i = 0; i < size; i++)
                pending.Add((run[first + i], info.HasVersion ? FirstVersion : null, SpoChangeOperation.Added));
            done += size;
        }
    }

    private async ValueTask InsertOneAsync(bool async, ISpoTransaction transaction, EntityInfo info, Tracked tracked, InsertProbe probe, CancellationToken ct)
    {
        try
        {
            TraceAs(SpoTraceOperation.Insert, info);
            await InsertRowAsync(async, transaction, info, tracked.Entity, ct);
        }
        catch (Exception ex) when (MapViolation(ex, info) is { } violation)
        {
            if (info.HasSoftDelete && violation is SpoUniqueViolationException unique && IsKeyViolation(info, unique))
                probe.Set(info, [tracked.Key], unique);
            throw violation;
        }
    }

    private async ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, EntityInfo info, SpoRowTable rows, List<Tracked> run, int first, int size, CancellationToken ct)
    {
        TraceAs(SpoTraceOperation.Insert, info);
        writeInfo = null;
        // Card P1.F6.3: the company of each company-owned row is found before the statement, as the single-row insert finds it.
        if (info.CompanySlot >= 0)
        {
            var stamps = CompanyStampsW;
            var companies = stamps.Batch.Length >= size ? stamps.Batch : stamps.Batch = new Guid?[size];
            for (var i = 0; i < size; i++)
                companies[i] = await StampedCompanyAsync(async, info, run[first + i].Entity, ct);
        }
        batchRun = run;
        batchOffset = first;
        try
        {
            await rowConnection!.InsertManyAsync(async, transaction, rows, size, batchWriter ??= WriteBatchRow, ct);
        }
        finally
        {
            batchRun = null;
            writeInfo = null;
            writeEntity = null;
            if (companyStamps is { } stamps)
                stamps.Row = null;
        }
    }

    private const int RunSavepointDepth = 1000;
    private int runSavepoints;

    // Runs one multi-row statement or one batch of single-row statements (card P1.F6.10) behind a savepoint of its own. When it fails with an
    // error about a row (a constraint, or a value the database cannot store), the savepoint is rolled back and the rows are written one by
    // one: the row that fails then raises the usual typed error with its key. If every row succeeds the failure cannot be explained, so the
    // statements are rolled back again and the commit fails closed. Any other error (a lost connection, a deadlock, a serialization failure, a
    // lock timeout) is raised at once and never re-run. A provider without savepoints raises the error of the batch as it is.
    // info is null for the rows of a link table (card P1.F6.9b), which belong to no class: then the table's and the association's names stand for it.
    private async ValueTask RunBatchAsync(bool async, ISpoTransaction transaction, SpoTraceOperation operation, EntityInfo? info, string tableName, string entityName, int size, Func<ValueTask> batch,
        Func<int, ValueTask> single, Func<int, SpoKeyValue?> keyOf, CancellationToken ct)
    {
        SpoMetrics.NoteBatch(model.Provider.Name, model.DataLayerName, entityName, operation, size); // card P1.F6.11
        if (!model.Provider.Capabilities.Contains(SpoCapability.Savepoints))
        {
            await batch();
            return;
        }
        var savepoint = await OpenRunSavepointAsync(async, transaction, ct);
        try
        {
            await batch();
        }
        catch (Exception ex) when (IsRowError(ex, info))
        {
            try
            {
                await RollbackRunAsync(async, transaction, savepoint);
            }
            catch (Exception)
            {
                if (MapViolation(ex, info) is { } violation)
                    throw violation;
                if (OpenedDialect?.MapValueError(ex, tableName) is { } valueError)
                    throw valueError;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
            }
            SpoMetrics.NoteBatchRerun(model.Provider.Name, model.DataLayerName, entityName, operation, passed: false);
            // The rows again, one by one, behind a savepoint of their own: all of them passing is the case that is undone.
            var again = await OpenRunSavepointAsync(async, transaction, ct);
            for (var i = 0; i < size; i++)
            {
                Checkpoint(ct); // a statement boundary (D-81)
                try
                {
                    await single(i);
                }
                catch (SpoConstraintViolationException violation)
                {
                    violation.Key = keyOf(i);
                    throw;
                }
            }
            await RollbackRunAsync(async, transaction, again);
            SpoMetrics.NoteBatchRerun(model.Provider.Name, model.DataLayerName, entityName, operation, passed: true);
            throw new SpoBatchInconsistentException(entityName, size, ex);
        }
        // Any other error propagates as it is; nothing is undone here, the commit's own rollback does that.
        await ReleaseRunAsync(async, transaction, savepoint);
    }

    private bool IsRowError(Exception ex, EntityInfo? info) =>
        ex is not (OperationCanceledException or SpoObjectSpaceException or SpoConcurrencyException)
        && LockError(ex) is null
        && (MapViolation(ex, info) is not null || Dialect?.IsRowDataError(ex) == true);

    private async ValueTask<SpoSavepoint> OpenRunSavepointAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        // A depth no block reaches (D-86 starts at 1) and not the provider's own (depth 0), so the names cannot meet.
        var savepoint = new SpoSavepoint(RunSavepointDepth, ++runSavepoints);
        if (async) await transaction.CreateSavepointAsync(savepoint, ct);
        else transaction.CreateSavepoint(savepoint);
        return savepoint;
    }

    // Not cancelled: a half-ended savepoint would leave the transaction in a state the commit cannot reason about.
    private static async ValueTask ReleaseRunAsync(bool async, ISpoTransaction transaction, SpoSavepoint savepoint)
    {
        if (async) await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        else transaction.ReleaseSavepoint(savepoint);
    }

    private static async ValueTask RollbackRunAsync(bool async, ISpoTransaction transaction, SpoSavepoint savepoint)
    {
        if (async) await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
        else transaction.RollbackToSavepoint(savepoint);
    }

    // ---- Updates and deletes (card P1.F6.10)

    /// <summary>Consecutive rows of one entity written by one statement shape: the same columns and version column, and the same kind (update, soft delete, restore, purge).</summary>
    private sealed class WriteRun(EntityInfo info, SpoRowTable rows, string? versionColumn, List<int>? columns, int kind)
    {
        public EntityInfo Info { get; } = info;

        public SpoRowTable Rows { get; } = rows;

        public string? VersionColumn { get; } = versionColumn;

        /// <summary>The columns an update sets, copied; null for a delete.</summary>
        public List<int>? Columns { get; } = columns;

        public int Kind { get; } = kind;

        public List<(Tracked Tracked, long? Expected, StampedColumns Moved)> Items { get; } = [];

        public bool Takes(EntityInfo other, List<int>? otherColumns, int otherKind) =>
            ReferenceEquals(Info, other) && Kind == otherKind
            && (Columns is null ? otherColumns is null : otherColumns is not null && Columns.SequenceEqual(otherColumns));
    }

    private static int KindOf(Tracked tracked) => tracked.PendingDelete ? (tracked.Purge ? 3 : 1) : tracked.PendingRestore ? 2 : 0;

    private bool BatchesWrites => BatchSize > 1 && rowConnection is { BatchesWrites: true };

    private int WriteCap(WriteRun run)
    {
        var stride = (run.Columns?.Count ?? 0) + run.Info.Table.PrimaryKey.Count + (run.VersionColumn is null ? 0 : 1);
        return Math.Max(1, Math.Min(BatchSize, model.MaxParameters / Math.Max(1, stride)));
    }

    private Action<ISpoRowWriter, int>? updateBatchWriter;
    private WriteRun? updateBatch;
    private int updateBatchOffset;

    private void WriteUpdateBatchRow(ISpoRowWriter writer, int index)
    {
        var (tracked, expected, moved) = updateBatch!.Items[updateBatchOffset + index];
        writeInfo = tracked.Info;
        writeEntity = tracked.Entity;
        writeMoved = moved;
        writeExpectedVersion = expected;
        WriteUpdateRow(writer);
    }

    // Writes the rows of an update run: statements of the bucket sizes, each a batch of single-row statements with a row count of its own.
    private async ValueTask FlushUpdateRunAsync(bool async, ISpoTransaction transaction, WriteRun run,
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, CancellationToken ct)
    {
        var info = run.Info;
        var items = run.Items;
        var cap = WriteCap(run);
        var done = 0;
        while (done < items.Count)
        {
            var size = BatchSizeFor(items.Count - done, cap);
            var first = done;
            Checkpoint(ct); // a statement boundary (D-81)
            if (size == 1)
            {
                var (tracked, expected, moved) = items[first];
                int affected;
                try
                {
                    TraceAs(tracked.PendingDelete ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
                    affected = await UpdateRowAsync(async, transaction, info, tracked, run.Columns!, moved, run.VersionColumn, expected, ct);
                }
                catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                {
                    throw violation;
                }
                CheckAffected(info, tracked, affected);
            }
            else
            {
                await RunBatchAsync(async, transaction, items[first].Tracked.PendingDelete ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info, info.Table.Name, info.Metadata.ClrName, size,
                    () => UpdateManyAsync(async, transaction, run, first, size, ct),
                    async i =>
                    {
                        var (tracked, expected, moved) = items[first + i];
                        int affected;
                        try
                        {
                            TraceAs(tracked.PendingDelete ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
                            affected = await UpdateRowAsync(async, transaction, info, tracked, run.Columns!, moved, run.VersionColumn, expected, ct);
                        }
                        catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                        {
                            throw violation;
                        }
                        CheckAffected(info, tracked, affected);
                    },
                    i => items[first + i].Tracked.Key, ct);
            }
            for (var i = 0; i < size; i++)
            {
                var (tracked, expected, _) = items[first + i];
                pending.Add((tracked, info.HasVersion ? expected + 1 : null,
                    tracked.PendingDelete ? SpoChangeOperation.Deleted : tracked.PendingRestore ? SpoChangeOperation.Restored : SpoChangeOperation.Updated));
            }
            done += size;
        }
    }

    // The row counts of the statements say which row was not found or had another version: the first such row is named, with no re-run.
    private async ValueTask UpdateManyAsync(bool async, ISpoTransaction transaction, WriteRun run, int first, int size, CancellationToken ct)
    {
        var info = run.Info;
        var items = run.Items;
        var keys = new SpoKeyValue[size];
        long[]? versions = run.VersionColumn is null ? null : new long[size];
        for (var i = 0; i < size; i++)
        {
            keys[i] = rowScope.Key(info.Table, items[first + i].Tracked.Key);
            if (versions is not null)
                versions[i] = items[first + i].Expected!.Value; // Safe: a version column was given, so the entity has a version.
        }
        var affected = new int[size];
        TraceAs(items[first].Tracked.PendingDelete ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
        updateBatch = run;
        updateBatchOffset = first;
        try
        {
            await rowConnection!.UpdateManyAsync(async, transaction, run.Rows, keys, RowScope.StoredColumns(info.Table, run.Columns!), size,
                updateBatchWriter ??= WriteUpdateBatchRow, run.VersionColumn, versions, affected, ct);
        }
        finally
        {
            updateBatch = null;
            writeInfo = null;
            writeEntity = null;
        }
        for (var i = 0; i < size; i++)
            CheckAffected(info, items[first + i].Tracked, affected[i]);
    }

    private static void CheckAffected(EntityInfo info, Tracked tracked, int affected)
    {
        if (affected != 0)
            return;
        throw info.HasVersion
            ? new SpoConcurrencyException(info.Metadata.ClrName, tracked.Key, tracked.Entity)
            : new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
    }

    // Hard deletes of one entity: the same bucket sizes, one batch of single-row statements each.
    private async ValueTask FlushDeleteRunAsync(bool async, ISpoTransaction transaction, WriteRun run,
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, CancellationToken ct)
    {
        var info = run.Info;
        var items = run.Items;
        var cap = WriteCap(run);
        var done = 0;
        while (done < items.Count)
        {
            var size = BatchSizeFor(items.Count - done, cap);
            var first = done;
            Checkpoint(ct); // a statement boundary (D-81)
            if (size == 1)
                await DeleteOneAsync(async, transaction, info, items[first].Tracked, run.VersionColumn, items[first].Expected, ct);
            else
                await RunBatchAsync(async, transaction, SpoTraceOperation.Delete, info, info.Table.Name, info.Metadata.ClrName, size,
                    () => DeleteManyAsync(async, transaction, run, first, size, ct),
                    i => DeleteOneAsync(async, transaction, info, items[first + i].Tracked, run.VersionColumn, items[first + i].Expected, ct),
                    i => items[first + i].Tracked.Key, ct);
            for (var i = 0; i < size; i++)
                pending.Add((items[first + i].Tracked, null, items[first + i].Tracked.Purge ? SpoChangeOperation.Purged : SpoChangeOperation.Deleted));
            done += size;
        }
    }

    // Without soft delete (an SPOLiteObject<TKey>, or soft delete switched off, D-77, D-110) a pending delete is a real DELETE by key.
    // A row whose version moved on is not deleted; the version is checked when the entity has one (D-52). A hard delete that finds no row is
    // "row missing" (D-110): nothing is saved and the object stays tracked.
    private async ValueTask DeleteOneAsync(bool async, ISpoTransaction transaction, EntityInfo info, Tracked tracked, string? versionColumn, long? expectedVersion, CancellationToken ct)
    {
        int deleted;
        try
        {
            // Resolve the audited company's scope while the row still exists, using the running transaction and active companies.
            if (info.Table.CompanyColumn is not null && model.AuditTable is not null && model.ResolveAuditLevel(info.Metadata) >= SpoAuditLevel.Changes)
                _ = await AuditCompanyOfAsync(async, info, tracked.Entity, ct);
            TraceAs(SpoTraceOperation.Delete, info);
            var exactWrite = tracked.Purge ? SpoWriteOperation.Purge : (SpoWriteOperation?)null;
            deleted = info.Levels is { } levels
                ? await DeleteLevelsAsync(async, transaction, info, levels, tracked.Key, versionColumn, expectedVersion, exactWrite, ct)
                : async
                    ? await rowScope.DeleteAsync(connection, transaction, info.Table, tracked.Key, versionColumn, expectedVersion, ct, exactWrite: exactWrite)
                    : rowScope.Delete(connection, transaction, info.Table, tracked.Key, versionColumn, expectedVersion, exactWrite: exactWrite);
        }
        catch (Exception ex) when (MapViolation(ex, info) is { } violation)
        {
            throw violation;
        }
        CheckAffected(info, tracked, deleted);
    }

    private async ValueTask DeleteManyAsync(bool async, ISpoTransaction transaction, WriteRun run, int first, int size, CancellationToken ct)
    {
        var info = run.Info;
        var items = run.Items;
        var keys = new SpoKeyValue[size];
        long[]? versions = run.VersionColumn is null ? null : new long[size];
        for (var i = 0; i < size; i++)
        {
            keys[i] = rowScope.Key(info.Table, items[first + i].Tracked.Key);
            if (versions is not null)
                versions[i] = items[first + i].Expected!.Value; // Safe: a version column was given, so the entity has a version.
        }
        var affected = new int[size];
        TraceAs(SpoTraceOperation.Delete, info);
        await rowConnection!.DeleteManyAsync(async, transaction, run.Rows, keys, size, run.VersionColumn, versions, affected, ct);
        for (var i = 0; i < size; i++)
            CheckAffected(info, items[first + i].Tracked, affected[i]);
    }

    private void WriteBatchRow(ISpoRowWriter writer, int index)
    {
        writeInfo = batchRun![batchOffset + index].Info;
        writeEntity = batchRun[batchOffset + index].Entity;
        if (writeInfo.CompanySlot >= 0)
            companyStamps!.Row = companyStamps.Batch[index]; // Safe: filled for a company-owned run before the statement
        WriteInsertRow(writer);
    }
}
