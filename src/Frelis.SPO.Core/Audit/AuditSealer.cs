using System.Buffers.Binary;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Assigns monotonic <c>seq</c> numbers to unsealed audit entries past <c>SealLag</c> and appends keyed HMAC-SHA256 seal rows
/// to <c>spo_audit_seal</c> (D-92, D-93, card P1.F15.13).
/// </summary>
internal static class AuditSealer
{
    internal const int SealKindNormal = 1;
    internal const int SealKindPurge = 2;

    /// <summary>Computes SHA-256 over the ordered concatenation of <c>entry_hash</c> values in ascending <c>seq</c> order.</summary>
    internal static byte[] ComputeEntriesHash(IReadOnlyList<byte[]> entryHashes)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var i = 0; i < entryHashes.Count; i++)
            hasher.AppendData(entryHashes[i]);
        return hasher.GetHashAndReset();
    }

    /// <summary>
    /// Computes <c>seal_hash = HMAC-SHA256(sealingKey, seal_number || kind || from_seq || to_seq || previous_seal_hash || entries_hash)</c>.
    /// </summary>
    internal static byte[] ComputeSealHash(
        ReadOnlySpan<byte> sealingKey,
        long sealNumber,
        int kind,
        long fromSeq,
        long toSeq,
        ReadOnlySpan<byte> previousSealHash,
        ReadOnlySpan<byte> entriesHash)
    {
        Span<byte> payload = stackalloc byte[8 + 4 + 8 + 8 + 32 + 32];
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(0, 8), sealNumber);
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(8, 4), kind);
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(12, 8), fromSeq);
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(20, 8), toSeq);
        if (previousSealHash.Length == 32)
            previousSealHash.CopyTo(payload.Slice(28, 32));
        else
            payload.Slice(28, 32).Clear();
        entriesHash.CopyTo(payload.Slice(60, 32));

        var mac = new byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(sealingKey, payload, mac);
        return mac;
    }

    /// <summary>Seals unsealed entries for <paramref name="tenantId"/> in one locked transaction.</summary>
    internal static async ValueTask<SpoAuditSealResult> SealAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        bool ignoreLag,
        int? maxEntries,
        CancellationToken cancellationToken)
    {
        if (model.AuditTable is not { } auditTable || model.AuditSealTable is not { } sealTable)
            return new SpoAuditSealResult(0, null, null, null);
        if (model.AuditOptions.SealsDisabled || model.KeysFor(connection) is not { } keyChain)
            return new SpoAuditSealResult(0, null, null, null);

        var now = model.TimeProvider.GetUtcNow();
        var cutoff = AuditWriter.WholeMicroseconds(now - model.AuditOptions.SealLagValue);
        var sealedAtUtc = AuditWriter.WholeMicroseconds(now);

        var savepointSeq = 0;
        var keyScope = new KeyScope(tenantId);
        ISpoTransaction? tx = null;
        try
        {
            tx = async
                ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : connection.BeginTransaction();

            if (connection is IAuditLockConnection lockConn)
                await lockConn.AcquireSealLockAsync(async, tx, tenantId, cancellationToken).ConfigureAwait(false);

            // Query unsealed entries ordered by (occurred_at ASC, id ASC).
            SpoPredicate predicate = new SpoNullCheckPredicate(AuditTables.Seq, IsNull: true);
            if (model.TenantMode)
                predicate = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), predicate);
            if (!ignoreLag)
                predicate = new SpoAndPredicate(predicate, new SpoComparisonPredicate(AuditTables.OccurredAt, SpoComparisonOperator.LessThanOrEqual, cutoff));

            var unsealedQuery = new SpoQuery(
                auditTable,
                predicate,
                [new SpoOrdering(AuditTables.OccurredAt, false), new SpoOrdering(AuditTables.Id, false)],
                null,
                maxEntries);
            var rows = async
                ? await connection.QueryAsync(unsealedQuery, cancellationToken).ConfigureAwait(false)
                : connection.Query(unsealedQuery);

            if (rows.Count == 0)
            {
                if (async) await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                else tx.Commit();
                return new SpoAuditSealResult(0, null, null, null);
            }

            // Read latest seal (if any) to continue seal_number, previous_seal_hash, and sequence.
            SpoPredicate? sealPred = model.TenantMode
                ? new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId)
                : null;
            var latestSealQuery = new SpoQuery(
                sealTable,
                sealPred,
                [new SpoOrdering(AuditTables.SealNumber, true)],
                null,
                1);
            var latestSeals = async
                ? await connection.QueryAsync(latestSealQuery, cancellationToken).ConfigureAwait(false)
                : connection.Query(latestSealQuery);

            long prevSealNumber = 0;
            byte[]? prevSealHash = null;
            long lastSeq = 0;
            if (latestSeals.Count > 0)
            {
                var sealRow = latestSeals[0];
                prevSealNumber = Convert.ToInt64(sealRow[ColumnIndexOf(sealTable, AuditTables.SealNumber)]!, System.Globalization.CultureInfo.InvariantCulture);
                prevSealHash = sealRow[ColumnIndexOf(sealTable, AuditTables.SealHash)] as byte[];
                lastSeq = await FindMaxSealedSeqAsync(async, connection, sealTable, model.TenantMode, tenantId, cancellationToken).ConfigureAwait(false);
            }

            // Assign monotonic seq to each unsealed row.
            var idIdx = ColumnIndexOf(auditTable, AuditTables.Id);
            var hashIdx = ColumnIndexOf(auditTable, AuditTables.EntryHash);
            var fromSeq = lastSeq + 1;
            var currentSeq = lastSeq;
            var entryHashes = new byte[rows.Count][];

            for (var i = 0; i < rows.Count; i++)
            {
                currentSeq++;
                var id = (Guid)rows[i][idIdx]!;
                var hash = rows[i][hashIdx] as byte[] ?? new byte[32];
                entryHashes[i] = hash;

                var key = model.TenantMode ? new SpoKeyValue(tenantId, id) : new SpoKeyValue(id);
                SpoColumnValue[] changes = [new(AuditTables.Seq, currentSeq)];
                if (async)
                    await connection.UpdateAsync(tx, auditTable, key, changes, null, null, cancellationToken).ConfigureAwait(false);
                else
                    connection.Update(tx, auditTable, key, changes, null, null);
            }

            var toSeq = currentSeq;
            var newSealNumber = prevSealNumber + 1;
            var entriesHash = ComputeEntriesHash(entryHashes);

            // Derive sealing key from active tenant Privacy key.
            var slot = KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty);
            using var baseKey = await keyChain.GetActiveKeyAsync(
                async, connection, tx, () => new SpoSavepoint(0, ++savepointSeq), keyScope, tenantId, slot, cancellationToken).ConfigureAwait(false);
            var sealingKey = AuditValueProtector.DeriveSealingKey(baseKey.Key);
            byte[] sealHash;
            try
            {
                sealHash = ComputeSealHash(sealingKey, newSealNumber, SealKindNormal, fromSeq, toSeq, prevSealHash, entriesHash);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sealingKey);
            }

            var sealValues = BuildSealRow(model.TenantMode, tenantId, SpoGuid.NewVersion7(model.TimeProvider, now), newSealNumber, fromSeq, toSeq,
                sealedAtUtc, entriesHash, prevSealHash, sealHash, baseKey.Id, SealKindNormal);
            if (async)
                await connection.InsertAsync(tx, sealTable, sealValues, cancellationToken).ConfigureAwait(false);
            else
                connection.Insert(tx, sealTable, sealValues);

            if (async) await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            else tx.Commit();
            keyChain.Publish(keyScope);

            return new SpoAuditSealResult(rows.Count, newSealNumber, fromSeq, toSeq);
        }
        finally
        {
            keyScope.Dispose();
            if (tx is not null)
            {
                if (async) await tx.DisposeAsync().ConfigureAwait(false);
                else tx.Dispose();
            }
        }
    }

    internal static async ValueTask<long> FindMaxSealedSeqAsync(
        bool async,
        ISpoConnection connection,
        SchemaTable sealTable,
        bool tenantMode,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        SpoPredicate pred = new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, SealKindNormal);
        if (tenantMode)
            pred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), pred);
        var q = new SpoQuery(sealTable, pred, [new SpoOrdering(AuditTables.ToSeq, true)], null, 1);
        var rows = async
            ? await connection.QueryAsync(q, cancellationToken).ConfigureAwait(false)
            : connection.Query(q);
        if (rows.Count == 0)
            return 0;
        return Convert.ToInt64(rows[0][ColumnIndexOf(sealTable, AuditTables.ToSeq)]!, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static object?[] BuildSealRow(
        bool tenantMode,
        Guid tenantId,
        Guid id,
        long sealNumber,
        long fromSeq,
        long toSeq,
        DateTime sealedAtUtc,
        byte[] entriesHash,
        byte[]? previousSealHash,
        byte[] sealHash,
        Guid keyId,
        int kind)
    {
        var values = new List<object?>(11);
        if (tenantMode)
            values.Add(tenantId);
        values.Add(id);
        values.Add(sealNumber);
        values.Add(fromSeq);
        values.Add(toSeq);
        values.Add(sealedAtUtc);
        values.Add(entriesHash);
        values.Add(previousSealHash);
        values.Add(sealHash);
        values.Add(keyId);
        values.Add(kind);
        return values.ToArray();
    }

    internal static int ColumnIndexOf(SchemaTable table, string name)
    {
        for (var i = 0; i < table.Columns.Count; i++)
            if (string.Equals(table.Columns[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }
}

/// <summary>
/// Background periodic sealer owned by <see cref="SpoDataLayer"/> (D-92, card P1.F15.13).
/// Seals entries past <c>SealLag</c> every <c>SealInterval</c> in single-tenant mode.
/// </summary>
internal sealed class AuditSealerWorker : IDisposable
{
    private readonly SpoModel model;
    private readonly Func<ISpoConnection> openConnection;
    private readonly Timer timer;
    private int running;
    private int disposed;

    internal AuditSealerWorker(SpoModel model, Func<ISpoConnection> openConnection)
    {
        this.model = model;
        this.openConnection = openConnection;
        var interval = model.AuditOptions.SealIntervalValue;
        timer = new Timer(OnTick, null, interval, interval);
    }

    private void OnTick(object? state)
    {
        if (Volatile.Read(ref disposed) != 0 || Interlocked.CompareExchange(ref running, 1, 0) != 0)
            return;
        try
        {
            using var conn = openConnection();
            AuditSealer.SealAsync(false, model, conn, Guid.Empty, ignoreLag: false, model.AuditOptions.SealBatchSizeValue, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            model.Trace?.Error(Frelis.SPO.Core.Diagnostics.SpoTraceEvent.CommandFailed, null, ex.GetType());
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        timer.Dispose();
    }
}
