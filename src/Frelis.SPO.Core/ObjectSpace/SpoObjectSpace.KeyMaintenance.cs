using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Maintenance of the keys of protected values (D-93, card P1.F16.3b): rotation of a tenant's root and of the data keys, and the key check. Run on the system
// ObjectSpace of one tenant (SpoKeyMaintenance creates it), so the tenant scope and the company scope of every statement come from the ObjectSpace, and
// no query filter, write gate or field access applies. The rows are read and written past the objects: the values are opened, sealed again and written
// with a compare-and-swap on the stored bytes, so no tracked object, version or modified stamp takes part.
internal sealed partial class SpoObjectSpace
{
    private const int DefaultRotationBatch = 200;
    private const int MaxContentionRounds = 5;

    // The audit step (F15) fills this in: one entry per batch that moved values, naming the table and counts only. A partial method, so nothing runs until then.
    partial void KeyRotationBatchWritten(string table, int moved, int erased);

    /// <summary>Replaces the tenant's root key (see <see cref="ISpoKeyMaintenance.RotateTenantRootAsync"/>).</summary>
    internal async Task RotateRootAsync(ReadOnlyMemory<byte> newRoot, CancellationToken ct)
    {
        var chain = model.TenantKeys ?? throw new InvalidOperationException("Key maintenance needs a tenant key provider.");
        var nested = Enter(CallKind.Change, "RotateTenantRoot");
        try
        {
            ct = BeginCall(nested, ct, true, "RotateTenantRootAsync");
            await EnsureOpenAsync(true, ct);
            Checkpoint(ct); // a statement boundary (D-81)
            trace?.Set(SpoTraceOperation.Update, model.KeyTable!.Name);
            try
            {
                await RunWriteAsync(true, async transaction =>
                {
                    await chain.RotateRootAsync(true, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), KeyTenant, newRoot, ct);
                    return 0;
                }, ct);
            }
            finally
            {
                // Whatever happened, the next use asks the provider and the table again; the cache never keeps keys of an uncertain state.
                chain.Evict(KeyTenant);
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

    /// <summary>Rotates the data keys of one kind (see <see cref="ISpoKeyMaintenance.RotateDataKeysAsync"/>).</summary>
    internal async Task<SpoKeyRotationResult> RotateDataKeysAsync(KeyKind kind, SpoKeyRotationOptions options, CancellationToken ct)
    {
        var chain = model.TenantKeys ?? throw new InvalidOperationException("Key maintenance needs a tenant key provider.");
        var nested = Enter(CallKind.Change, "RotateDataKeys");
        try
        {
            ct = BeginCall(nested, ct, true, "RotateDataKeysAsync");
            await EnsureOpenAsync(true, ct);
            var replaced = 0;
            if (!options.ResumeOnly)
            {
                Checkpoint(ct);
                trace?.Set(SpoTraceOperation.Update, model.KeyTable!.Name);
                try
                {
                    await RunWriteAsync(true, async transaction =>
                    {
                        replaced = await chain.ReplaceActiveKeysAsync(true, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints),
                            KeyTenant, kind, ct);
                        return replaced;
                    }, ct);
                }
                finally
                {
                    // After the commit: another thread may have cached the old active key between the statement and the commit.
                    chain.Evict(KeyTenant);
                }
            }

            var state = new RotationState(kind);
            try
            {
                foreach (var key in await chain.ListKeysAsync(true, connection, KeyTenant, kind, ct))
                {
                    if (key.State == KeyState.Retired)
                        state.Retired[key.Id] = key;
                    else if (key.State == KeyState.Destroyed)
                        state.Destroyed.Add(key.Id);
                }
                var batches = 0;
                var finished = state.Retired.Count == 0 && state.Destroyed.Count == 0
                    || await ScanProtectedAsync(true, options.BatchSize, async (info, rows, token) =>
                    {
                        if (options.MaxBatches is { } limit && batches >= limit)
                            return true;
                        batches++;
                        await RotateBatchAsync(chain, info, rows, state, token);
                        return false;
                    }, ct) == ScanEnd.Finished;
                // Card P1.F5d.11: files are not re-encrypted by a rotation, so those on a retired key stay, and the rotation is not finished.
                var left = state.NotMoved;
                if (model.HasProtectedContent && state.Retired.Count > 0)
                    await foreach (var keyId in EncryptedFileKeyIdsAsync(ct))
                        if (state.Retired.ContainsKey(keyId))
                            left++;
                return new SpoKeyRotationResult(replaced, state.Moved, state.Erased, state.Contended, left, finished && left == 0);
            }
            finally
            {
                state.Dispose();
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

    /// <summary>Reports which keys the tenant's stored values use (see <see cref="ISpoKeyMaintenance.CheckKeysAsync"/>).</summary>
    internal async Task<SpoKeyCheckReport> CheckKeysAsync(CancellationToken ct)
    {
        var chain = model.TenantKeys ?? throw new InvalidOperationException("Key maintenance needs a tenant key provider.");
        var nested = Enter(CallKind.Read, "CheckKeys");
        try
        {
            ct = BeginCall(nested, ct, true, "CheckKeysAsync");
            await EnsureOpenAsync(true, ct);
            Checkpoint(ct);
            trace?.Set(SpoTraceOperation.Query, model.KeyTable!.Name);
            var kinds = new Dictionary<SpoDataKeyKind, Counts>();
            foreach (var kind in Enum.GetValues<SpoDataKeyKind>())
                kinds[kind] = new Counts();
            var known = new Dictionary<Guid, (SpoDataKeyKind? Kind, KeyState State)>();
            foreach (var key in await chain.ListKeysAsync(true, connection, KeyTenant, null, ct))
            {
                var kind = DataKindOf(key.Kind);
                known[key.Id] = (kind, key.State);
                if (kind is not { } counted)
                    continue;
                var counts = kinds[counted];
                if (key.State == KeyState.Active)
                    counts.ActiveKeys++;
                else if (key.State == KeyState.Retired)
                    counts.RetiredKeys++;
                else
                    counts.DestroyedKeys++;
            }

            var unknown = new List<Guid>();
            var unknownSeen = new HashSet<Guid>();
            var truncated = false;
            long checkedValues = 0;
            await ScanProtectedAsync(true, DefaultRotationBatch, (info, rows, token) =>
            {
                foreach (var row in rows)
                {
                    HashSet<SpoDataKeyKind>? retiredHere = null;
                    foreach (var column in info.Protected)
                    {
                        if (row[CellOf(info, column)] is not byte[] stored)
                            continue;
                        checkedValues++;
                        Guid id;
                        try
                        {
                            id = ProtectionRuntime.KeyIdOf(column, stored);
                        }
                        catch (SpoCiphertextInvalidException)
                        {
                            // A header that is not one: reported as the all-zero key id, which no key has.
                            id = Guid.Empty;
                        }
                        if (!known.TryGetValue(id, out var entry) || entry.Kind is not { } kind)
                        {
                            if (unknownSeen.Add(id))
                            {
                                if (unknown.Count < SpoKeyCheckReport.MaxUnknownKeyIds)
                                    unknown.Add(id);
                                else
                                    truncated = true;
                            }
                            continue;
                        }
                        var counts = kinds[kind];
                        switch (entry.State)
                        {
                            case KeyState.Active:
                                counts.ValuesOnActiveKeys++;
                                break;
                            case KeyState.Retired:
                                counts.ValuesOnRetiredKeys++;
                                (retiredHere ??= []).Add(kind);
                                break;
                            default:
                                counts.ValuesOnDestroyedKeys++;
                                break;
                        }
                    }
                    if (retiredHere is not null)
                        foreach (var kind in retiredHere)
                            kinds[kind].RowsOnRetiredKeys++;
                }
                return ValueTask.FromResult(false);
            }, ct);
            // Card P1.F5d.11: encrypted file content is stored outside the rows, with the key id in its header; each such file is one value of that key.
            if (model.HasProtectedContent)
                checkedValues += await CountFileKeysAsync(known, kinds, unknown, unknownSeen, ct, () => truncated = true);
            return new SpoKeyCheckReport(
                [.. kinds.OrderBy(static pair => pair.Key).Select(static pair => new SpoKeyKindCheck(pair.Key, pair.Value.ActiveKeys, pair.Value.RetiredKeys,
                    pair.Value.DestroyedKeys, pair.Value.ValuesOnActiveKeys, pair.Value.ValuesOnRetiredKeys, pair.Value.RowsOnRetiredKeys, pair.Value.ValuesOnDestroyedKeys))],
                unknown, truncated, checkedValues);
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

    // The key id the header of each encrypted file names. A file whose header is not one, whose store the model does not know or whose content cannot be
    // read is given as the all-zero key id, which no key has, so it is never taken for unused.
    private async IAsyncEnumerable<Guid> EncryptedFileKeyIdsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (model.FileStorage?.Stores is not { } stores)
            yield break;
        foreach (var info in FileRoots())
        {
            int[] columns = [info.KeyColumns[0], info.FindColumnByNumber(FileSizeNumber), info.FindColumnByNumber(FileStoreNumber),
                info.FindColumnByNumber(FilesModule.OwnerTypeNumber), info.FindColumnByNumber(FilesModule.OwnerFieldNumber)];
            await foreach (var row in PagedRowsAsync(true, info, null, columns, ct))
            {
                if (row[3] is not Guid ownerType || ProtectedFileOf(ownerType, Convert.ToInt32(row[4], System.Globalization.CultureInfo.InvariantCulture)) is null)
                    continue;
                var (id, size) = ((Guid)row[0]!, Convert.ToInt64(row[1], System.Globalization.CultureInfo.InvariantCulture));
                var keyId = Guid.Empty;
                if (stores.TryNamed((string?)row[2] ?? string.Empty) is { } store)
                {
                    try
                    {
                        await using var stored = store.IsDatabase
                            ? new DatabaseContentStream((async, seq, token) => PullPieceAsync(async, info, id, seq, token), ContentFormat.StoredLength(size),
                                () => FileErrors.Store(SpoFileStoreException.ContentMismatch, store.Name))
                            : await VerifyingStream.OpenAsync(true, store, id, ct).ConfigureAwait(false);
                        var header = new byte[ContentFormat.HeaderLength];
                        if (await stored.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false) == header.Length
                            && ContentFormat.TryReadKeyId(header, out var read))
                            keyId = read;
                    }
                    catch (Exception ex) when (ex is SpoFileStoreException or IOException or UnauthorizedAccessException)
                    {
                        // Counted under the key id no key has, as a header that is not one.
                    }
                }
                yield return keyId;
            }
        }
    }

    // Card P1.F5d.11: encrypted file content is stored outside the rows, with the key id in its header; each such file is one value of that key.
    private async ValueTask<long> CountFileKeysAsync(Dictionary<Guid, (SpoDataKeyKind? Kind, KeyState State)> known, Dictionary<SpoDataKeyKind, Counts> kinds,
        List<Guid> unknown, HashSet<Guid> unknownSeen, CancellationToken ct, Action markTruncated)
    {
        long counted = 0;
        await foreach (var keyId in EncryptedFileKeyIdsAsync(ct))
        {
            counted++;
            if (!known.TryGetValue(keyId, out var entry) || entry.Kind is not { } kind)
            {
                if (unknownSeen.Add(keyId))
                {
                    if (unknown.Count < SpoKeyCheckReport.MaxUnknownKeyIds)
                        unknown.Add(keyId);
                    else
                        markTruncated();
                }
                continue;
            }
            var counts = kinds[kind];
            switch (entry.State)
            {
                case KeyState.Active:
                    counts.ValuesOnActiveKeys++;
                    break;
                case KeyState.Retired:
                    counts.ValuesOnRetiredKeys++;
                    counts.RowsOnRetiredKeys++;
                    break;
                default:
                    counts.ValuesOnDestroyedKeys++;
                    break;
            }
        }
        return counted;
    }

    private sealed class Counts
    {
        public long ActiveKeys;
        public long RetiredKeys;
        public long DestroyedKeys;
        public long ValuesOnActiveKeys;
        public long ValuesOnRetiredKeys;
        public long RowsOnRetiredKeys;
        public long ValuesOnDestroyedKeys;
    }

    internal static SpoDataKeyKind? DataKindOf(KeyKind kind) => kind switch
    {
        KeyKind.Privacy => SpoDataKeyKind.Privacy,
        KeyKind.Retention => SpoDataKeyKind.Retention,
        KeyKind.Unattributed => SpoDataKeyKind.Unattributed,
        KeyKind.Person => SpoDataKeyKind.Person,
        _ => null,
    };

    private sealed class RotationState(KeyKind kind) : IDisposable
    {
        public KeyKind Kind { get; } = kind;

        public Dictionary<Guid, KeyRecord> Retired { get; } = [];

        public HashSet<Guid> Destroyed { get; } = [];

        // The unwrapped key that replaced a retired one; null when nothing did.
        public Dictionary<Guid, UnwrappedKey?> Replacements { get; } = [];

        public long Moved;
        public long Erased;
        public long Contended;
        public long NotMoved;

        public void Dispose()
        {
            foreach (var key in Replacements.Values)
                key?.Dispose();
            Replacements.Clear();
        }
    }

    private enum ScanEnd
    {
        Finished,
        Stopped,
    }

    // The columns a scan selects: the key, the company when the class has one, then the protected columns. CellOf finds a protected column in them.
    private static int CellOf(EntityInfo info, ProtectedColumn column)
    {
        var at = info.Table.CompanyColumn is null ? 1 : 2;
        for (var i = 0; i < info.Protected.Length; i++)
            if (ReferenceEquals(info.Protected[i], column))
                return at + i;
        throw new InvalidOperationException("Not a protected column of the class.");
    }

    private static string[] ScanColumns(EntityInfo info)
    {
        var columns = new List<string> { info.Table.Columns[info.KeyColumns[0]].Name };
        if (info.Table.CompanyColumn is { } company)
            columns.Add(company);
        foreach (var column in info.Protected)
            columns.Add(info.Table.Columns[column.Column].Name);
        return [.. columns];
    }

    // Reads every row of every table that has protected columns, in batches by key, and hands each batch to onBatch; true from it stops the scan.
    // Soft-deleted rows are rows too: no filter is applied (this ObjectSpace is a system one).
    private async ValueTask<ScanEnd> ScanProtectedAsync(bool async, int batchSize, Func<EntityInfo, List<IReadOnlyList<object?>>, CancellationToken, ValueTask<bool>> onBatch,
        CancellationToken ct)
    {
        foreach (var info in model.ProtectedEntities)
        {
            var key = info.Table.Columns[info.KeyColumns[0]].Name;
            var columns = ScanColumns(info);
            object? last = null;
            while (true)
            {
                Checkpoint(ct); // a statement boundary (D-81)
                TraceAs(SpoTraceOperation.Query, info);
                SpoPredicate? after = last is null ? null : new SpoComparisonPredicate(key, SpoComparisonOperator.GreaterThan, last);
                var query = new SpoQuery(info.Table, after, [new SpoOrdering(key, false)], null, batchSize, columns);
                var scoped = rowScope.Query(query);
                var rows = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
                if (rows.Count == 0)
                    break;
                if (await onBatch(info, [.. rows], ct))
                    return ScanEnd.Stopped;
                last = rows[^1][0];
                if (rows.Count < batchSize)
                    break;
            }
        }
        return ScanEnd.Finished;
    }

    // One value to move: where it is, what it holds now and what key replaces its own.
    private readonly record struct Move(object RowKey, Guid Company, ProtectedColumn Column, byte[] Stored, KeyRecord Retired);

    private async ValueTask RotateBatchAsync(KeyChain chain, EntityInfo info, List<IReadOnlyList<object?>> rows, RotationState state, CancellationToken ct)
    {
        var moves = Collect(info, rows, state);
        if (moves.Count == 0)
            return;
        long movedHere = 0;
        for (var round = 0; round < MaxContentionRounds && moves.Count > 0; round++)
        {
            var conflicts = new List<Move>();
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Update, info);
            var applied = 0;
            await RunWriteAsync(true, async transaction =>
            {
                foreach (var move in moves)
                {
                    if (await MoveAsync(chain, info, move, state, transaction, ct) is { } outcome)
                    {
                        if (outcome)
                            applied++;
                        else
                            conflicts.Add(move);
                    }
                }
                return applied;
            }, ct);
            movedHere += applied;
            state.Moved += applied;
            if (conflicts.Count == 0)
            {
                moves.Clear();
                break;
            }

            // A save changed these values meanwhile: its value wins; what is still on a retired key is read again and moved.
            state.Contended += conflicts.Count;
            moves = await ReReadAsync(info, conflicts, state, ct);
        }
        state.NotMoved += moves.Count;
        KeyRotationBatchWritten(info.Table.Name, (int)movedHere, 0);
    }

    // The values of the batch that sit on a retired key; a value on a destroyed key is counted as erased.
    private static List<Move> Collect(EntityInfo info, List<IReadOnlyList<object?>> rows, RotationState state)
    {
        var moves = new List<Move>();
        foreach (var row in rows)
        {
            var company = info.Table.CompanyColumn is null ? Guid.Empty : (Guid)row[1]!; // safe: the company column of a stored row is never null
            foreach (var column in info.Protected)
            {
                if (row[CellOf(info, column)] is not byte[] stored)
                    continue;
                Guid id;
                try
                {
                    id = ProtectionRuntime.KeyIdOf(column, stored);
                }
                catch (SpoCiphertextInvalidException)
                {
                    state.NotMoved++;
                    continue;
                }
                if (state.Retired.TryGetValue(id, out var retired))
                    moves.Add(new Move(row[0]!, company, column, stored, retired));
                else if (state.Destroyed.Contains(id))
                    state.Erased++;
            }
        }
        return moves;
    }

    // Opens a value under its retired key, seals it under the replacement and swaps it in if it is still what it was. Null: nothing to do (no replacement);
    // true: swapped; false: the stored bytes changed since they were read.
    private async ValueTask<bool?> MoveAsync(KeyChain chain, EntityInfo info, Move move, RotationState state, ISpoTransaction transaction, CancellationToken ct)
    {
        if (!state.Replacements.TryGetValue(move.Retired.Id, out var replacement))
            state.Replacements[move.Retired.Id] = replacement = await chain.GetReplacementAsync(true, connection, KeyTenant, move.Retired, ct);
        if (replacement is null)
        {
            state.NotMoved++;
            return null;
        }
        using var old = await chain.GetKeyAsync(true, connection, KeyTenant, move.Retired.Id, ct);
        if (old.IsDestroyed)
        {
            state.Erased++;
            return null;
        }
        var bound = BoundData.Create(KeyTenant, move.Company, info.Metadata.Id, move.Column.Property.Number, move.RowKey);
        object plain;
        try
        {
            plain = model.Protection.Open(move.Column, move.Stored, old, bound);
        }
        catch (SpoCiphertextInvalidException)
        {
            // A value that does not authenticate stays as it is and is counted; it must not stop the rotation of every other value.
            state.NotMoved++;
            return null;
        }
        var sealedValue = model.Protection.Seal(move.Column, plain, replacement, bound);

        var table = info.Table;
        var key = table.Columns[info.KeyColumns[0]].Name;
        var column = table.Columns[move.Column.Column].Name;
        // The compare-and-swap: the row by its key and the column by the bytes that were read. Nothing else is written: no version, no modified stamp.
        SpoPredicate where = new SpoAndPredicate(new SpoComparisonPredicate(key, SpoComparisonOperator.Equal, move.RowKey),
            new SpoComparisonPredicate(column, SpoComparisonOperator.Equal, move.Stored));
        var scoped = rowScope.Where(table, where, filtered: false);
        if (connection is not IBulkConnection bulk)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, Resources.CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "provider"));
        var command = new BulkCommand(table.StoredTable ?? table, scoped, [new BulkAssignment(column, new BulkConstant(sealedValue))], []);
        var affected = await bulk.ExecuteBulkAsync(transaction, command, ct);
        return affected == 1;
    }

    // The conflicting values again, from the rows as they are now: only what is still on a retired key.
    private async ValueTask<List<Move>> ReReadAsync(EntityInfo info, List<Move> conflicts, RotationState state, CancellationToken ct)
    {
        var key = info.Table.Columns[info.KeyColumns[0]].Name;
        var columns = ScanColumns(info);
        var keys = conflicts.Select(static m => m.RowKey).Distinct().ToList();
        var fresh = new List<IReadOnlyList<object?>>();
        // In small groups: a provider limits the parameters of a statement.
        foreach (var chunk in keys.Chunk(100))
        {
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Query, info);
            var query = new SpoQuery(info.Table, new SpoKeyInPredicate([key], [.. chunk.Select(static k => new object[] { k })]), [], null, null, columns);
            fresh.AddRange(await connection.QueryAsync(rowScope.Query(query), ct));
        }
        // Counted as erased or moved already by the first look; a value that was read again is not counted twice.
        var before = state.Erased;
        var again = Collect(info, fresh, state);
        state.Erased = before;
        return again;
    }
}
