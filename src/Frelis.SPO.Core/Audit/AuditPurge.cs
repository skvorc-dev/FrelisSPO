using System.Globalization;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Purges whole sealed audit ranges older than a cutoff in a single locked transaction: writes an <see cref="SpoAuditKind.AuditPurge"/>
/// entry, appends a purge seal to <c>spo_audit_seal</c>, enables the provider purge guard setting, and deletes the purged entries and values
/// (D-92, cards P1.F15.10 and P1.F15.13).
/// </summary>
internal static class AuditPurge
{
    internal static async ValueTask<SpoAuditPurgeResult> PurgeAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid tenantId,
        DateTime olderThanUtc,
        CancellationToken cancellationToken)
    {
        var auditTable = model.AuditTable!;
        var valueTable = model.AuditValueTable!;
        var sealTable = model.AuditSealTable!;

        var cutoffUtc = olderThanUtc.Kind == DateTimeKind.Utc
            ? olderThanUtc
            : DateTime.SpecifyKind(olderThanUtc.ToUniversalTime(), DateTimeKind.Utc);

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

            // Read all seals for tenant ordered by seal_number ASC.
            SpoPredicate? sealPred = model.TenantMode
                ? new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId)
                : null;
            var sealRows = async
                ? await connection.QueryAsync(new SpoQuery(sealTable, sealPred, [new SpoOrdering(AuditTables.SealNumber, false)], null, null), cancellationToken).ConfigureAwait(false)
                : connection.Query(new SpoQuery(sealTable, sealPred, [new SpoOrdering(AuditTables.SealNumber, false)], null, null));

            if (sealRows.Count == 0)
            {
                if (async) await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                else tx.Commit();
                return new SpoAuditPurgeResult(0, null, null, null, null);
            }

            var sealNoIdx = AuditSealer.ColumnIndexOf(sealTable, AuditTables.SealNumber);
            var fromIdx = AuditSealer.ColumnIndexOf(sealTable, AuditTables.FromSeq);
            var toIdx = AuditSealer.ColumnIndexOf(sealTable, AuditTables.ToSeq);
            var sealHashIdx = AuditSealer.ColumnIndexOf(sealTable, AuditTables.SealHash);
            var kindIdx = AuditSealer.ColumnIndexOf(sealTable, AuditTables.Kind);

            long highestAlreadyPurgedSeq = 0;
            long lastSealNumber = 0;
            byte[]? lastSealHash = null;

            for (var i = 0; i < sealRows.Count; i++)
            {
                var row = sealRows[i];
                lastSealNumber = Convert.ToInt64(row[sealNoIdx]!, CultureInfo.InvariantCulture);
                lastSealHash = (byte[])row[sealHashIdx]!;
                var kind = Convert.ToInt32(row[kindIdx]!, CultureInfo.InvariantCulture);
                if (kind == AuditSealer.SealKindPurge)
                {
                    var to = Convert.ToInt64(row[toIdx]!, CultureInfo.InvariantCulture);
                    if (to > highestAlreadyPurgedSeq)
                        highestAlreadyPurgedSeq = to;
                }
            }

            // Find the longest contiguous prefix of unpurged normal seals where every entry has occurred_at < cutoffUtc.
            long? purgeFromSeq = null;
            long? purgeToSeq = null;
            byte[]? lastPurgedSealHash = null;

            for (var i = 0; i < sealRows.Count; i++)
            {
                var row = sealRows[i];
                var kind = Convert.ToInt32(row[kindIdx]!, CultureInfo.InvariantCulture);
                if (kind != AuditSealer.SealKindNormal)
                    continue;
                var fromSeq = Convert.ToInt64(row[fromIdx]!, CultureInfo.InvariantCulture);
                var toSeq = Convert.ToInt64(row[toIdx]!, CultureInfo.InvariantCulture);
                if (toSeq <= highestAlreadyPurgedSeq)
                    continue;

                // Check if any entry in this seal has occurred_at >= cutoffUtc
                SpoPredicate newerPred = new SpoAndPredicate(
                    new SpoAndPredicate(
                        new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.GreaterThanOrEqual, fromSeq),
                        new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.LessThanOrEqual, toSeq)),
                    AuditTables.OccurredAtBoundary(SpoComparisonOperator.GreaterThanOrEqual, cutoffUtc));
                if (model.TenantMode)
                    newerPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), newerPred);

                var newerCount = async
                    ? await connection.CountAsync(new SpoQuery(auditTable, newerPred, [], null, null), cancellationToken).ConfigureAwait(false)
                    : connection.Count(new SpoQuery(auditTable, newerPred, [], null, null));

                if (newerCount > 0)
                    break;

                purgeFromSeq ??= fromSeq;
                purgeToSeq = toSeq;
                lastPurgedSealHash = (byte[])row[sealHashIdx]!;
            }

            if (purgeFromSeq is null || purgeToSeq is null || lastPurgedSealHash is null)
            {
                if (async) await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                else tx.Commit();
                return new SpoAuditPurgeResult(0, null, null, null, null);
            }

            // 1. Write AuditPurge entry FIRST (seq = null, so it is never deleted by this purge).
            var now = model.TimeProvider.GetUtcNow();
            var purgeReason = $"purge seq={purgeFromSeq.Value}..{purgeToSeq.Value} olderThan={cutoffUtc:O}";
            var purgeEntryId = await AuditWriter.WriteAdminEntryAsync(
                async, model, connection, tx, context, systemReason,
                SpoAuditKind.AuditPurge, null, null, null, purgeReason, cancellationToken).ConfigureAwait(false);

            // 2. Write Purge seal recording [purgeFromSeq..purgeToSeq] and lastPurgedSealHash (when sealing is enabled).
            long? purgeSealNo = null;
            if (!model.AuditOptions.SealsDisabled && model.KeysFor(connection) is { } keyChain)
            {
                var newSealNumber = lastSealNumber + 1;
                var slot = KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty);
                using var baseKey = await keyChain.GetActiveKeyAsync(
                    async, connection, tx, () => new SpoSavepoint(0, ++savepointSeq), keyScope, tenantId, slot, cancellationToken).ConfigureAwait(false);
                var sealingKey = AuditValueProtector.DeriveSealingKey(baseKey.Key);
                byte[] sealHash;
                try
                {
                    sealHash = AuditSealer.ComputeSealHash(
                        sealingKey, newSealNumber, AuditSealer.SealKindPurge,
                        purgeFromSeq.Value, purgeToSeq.Value, lastSealHash, lastPurgedSealHash);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(sealingKey);
                }

                var sealValues = AuditSealer.BuildSealRow(
                    model.TenantMode, tenantId, SpoGuid.NewVersion7(model.TimeProvider, now), newSealNumber,
                    purgeFromSeq.Value, purgeToSeq.Value, AuditWriter.WholeMicroseconds(now),
                    lastPurgedSealHash, lastSealHash, sealHash, baseKey.Id, AuditSealer.SealKindPurge);
                if (async)
                    await connection.InsertAsync(tx, sealTable, sealValues, cancellationToken).ConfigureAwait(false);
                else
                    connection.Insert(tx, sealTable, sealValues);
                purgeSealNo = newSealNumber;
            }

            // 3. Enable provider purge guard (e.g. PostgreSQL SET LOCAL spo.audit_purge = 'on').
            if (connection is IAuditLockConnection purgeGuard)
                await purgeGuard.EnableAuditPurgeAsync(async, tx, cancellationToken).ConfigureAwait(false);

            // 4. Select ids of entries in [purgeFromSeq..purgeToSeq], delete their value rows, then delete the entries.
            SpoPredicate targetPred = new SpoAndPredicate(
                new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.GreaterThanOrEqual, purgeFromSeq.Value),
                new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.LessThanOrEqual, purgeToSeq.Value));
            if (model.TenantMode)
                targetPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), targetPred);

            var targetRows = async
                ? await connection.QueryAsync(new SpoQuery(auditTable, targetPred, [], null, null), cancellationToken).ConfigureAwait(false)
                : connection.Query(new SpoQuery(auditTable, targetPred, [], null, null));

            var auditIdIdx = AuditSealer.ColumnIndexOf(auditTable, AuditTables.Id);
            var valIdIdx = AuditSealer.ColumnIndexOf(valueTable, AuditTables.Id);
            long removed = 0;

            // What the purged level entries last said of each class: the next start compares with it.
            var kindColumn = AuditSealer.ColumnIndexOf(auditTable, AuditTables.Kind);
            var occurredColumn = AuditSealer.ColumnIndexOf(auditTable, AuditTables.OccurredAt);
            var entityIdColumn = AuditSealer.ColumnIndexOf(auditTable, AuditTables.EntityId);
            var entityNameColumn = AuditSealer.ColumnIndexOf(auditTable, AuditTables.EntityName);
            var reasonColumn = AuditSealer.ColumnIndexOf(auditTable, AuditTables.Reason);
            var levels = targetRows
                .Where(row => Convert.ToInt32(row[kindColumn]!, CultureInfo.InvariantCulture) == (int)SpoAuditKind.LevelChanged)
                .OrderBy(row => (DateTime)row[occurredColumn]!)
                .GroupBy(row => (Guid)row[entityIdColumn]!)
                .Select(group => group.Last())
                .ToList();

            for (var i = 0; i < targetRows.Count; i++)
            {
                var entryId = (Guid)targetRows[i][auditIdIdx]!;
                SpoPredicate valPred = new SpoComparisonPredicate(AuditTables.AuditId, SpoComparisonOperator.Equal, entryId);
                if (model.TenantMode)
                    valPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), valPred);

                var valRows = async
                    ? await connection.QueryAsync(new SpoQuery(valueTable, valPred, [], null, null), cancellationToken).ConfigureAwait(false)
                    : connection.Query(new SpoQuery(valueTable, valPred, [], null, null));

                for (var v = 0; v < valRows.Count; v++)
                {
                    var valId = (Guid)valRows[v][valIdIdx]!;
                    var valKey = model.TenantMode ? new SpoKeyValue(tenantId, valId) : new SpoKeyValue(valId);
                    if (async)
                        await connection.DeleteAsync(tx, valueTable, valKey, null, null, cancellationToken).ConfigureAwait(false);
                    else
                        connection.Delete(tx, valueTable, valKey);
                }

                var entryKey = model.TenantMode ? new SpoKeyValue(tenantId, entryId) : new SpoKeyValue(entryId);
                var deleted = async
                    ? await connection.DeleteAsync(tx, auditTable, entryKey, null, null, cancellationToken).ConfigureAwait(false)
                    : connection.Delete(tx, auditTable, entryKey);
                removed += deleted;
            }

            foreach (var level in levels)
            {
                var entityId = (Guid)level[entityIdColumn]!;
                var later = new SpoAndPredicate(AuditWriter.LevelEntries(model), new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, entityId));
                var query = new SpoQuery(auditTable, later, [], null, null);
                var count = async
                    ? await connection.CountAsync(query, cancellationToken).ConfigureAwait(false)
                    : connection.Count(query);
                if (count > 0)
                    continue;
                var current = AuditWriter.LevelOf((string)level[reasonColumn]!);
                await AuditWriter.WriteAdminEntryAsync(
                    async, model, connection, tx, context, systemReason, SpoAuditKind.LevelChanged, entityId,
                    (string?)level[entityNameColumn], null, $"{current} -> {current}", cancellationToken, companyIndependent: true).ConfigureAwait(false);
            }

            if (async) await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            else tx.Commit();
            model.KeysFor(connection)?.Publish(keyScope);

            return new SpoAuditPurgeResult(removed, purgeFromSeq, purgeToSeq, purgeSealNo, purgeEntryId);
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
}
