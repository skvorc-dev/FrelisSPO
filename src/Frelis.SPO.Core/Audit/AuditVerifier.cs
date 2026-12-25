using System.Globalization;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Verifies the audit log's entry hashes, <c>entries_hash</c>, sequence continuity, purge seals, and HMAC seal chain,
/// and records an <see cref="SpoAuditKind.AuditVerify"/> entry (D-92, card P1.F15.13).
/// </summary>
internal static class AuditVerifier
{
    internal static async ValueTask<SpoAuditVerifyReport> VerifyAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid tenantId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken)
    {
        var auditTable = model.AuditTable!;
        var valueTable = model.AuditValueTable!;
        var sealTable = model.AuditSealTable!;

        var findings = new List<SpoAuditVerifyFinding>();
        long sealsChecked = 0;
        long entriesChecked = 0;
        long? firstBrokenSeal = null;

        void AddFinding(SpoAuditVerifyFindingKind kind, long? sealNo, long? seq, Guid? entryId, string detail)
        {
            findings.Add(new SpoAuditVerifyFinding(kind, sealNo, seq, entryId, detail));
            if (sealNo.HasValue && (firstBrokenSeal is null || sealNo.Value < firstBrokenSeal.Value))
                firstBrokenSeal = sealNo.Value;
        }

        if (model.AuditOptions.SealsDisabled || model.TenantKeys is null)
        {
            AddFinding(SpoAuditVerifyFindingKind.NoSeals, null, null, null, "Audit sealing is disabled (NoSeals).");
        }
        else
        {
            // 1. Read all seals for tenant ordered by seal_number ASC.
            SpoPredicate? sealPred = model.TenantMode
                ? new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId)
                : null;
            var sealRows = async
                ? await connection.QueryAsync(new SpoQuery(sealTable, sealPred, [new SpoOrdering(AuditTables.SealNumber, false)], null, null), cancellationToken).ConfigureAwait(false)
                : connection.Query(new SpoQuery(sealTable, sealPred, [new SpoOrdering(AuditTables.SealNumber, false)], null, null));

            if (sealRows.Count == 0)
            {
                // Check if there are any entries at all; if so, check unsealed past lag.
                var anyPred = model.TenantMode
                    ? new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId)
                    : null;
                var anyCount = async
                    ? await connection.CountAsync(new SpoQuery(auditTable, anyPred, [], null, null), cancellationToken).ConfigureAwait(false)
                    : connection.Count(new SpoQuery(auditTable, anyPred, [], null, null));
                if (anyCount > 0)
                    AddFinding(SpoAuditVerifyFindingKind.NoSeals, null, null, null, "No seals exist for this audit log.");
            }
            else
            {
                var seals = new List<SealRow>(sealRows.Count);
                for (var i = 0; i < sealRows.Count; i++)
                    seals.Add(ReadSeal(sealTable, sealRows[i]));

                // Collect purged sequence ranges and map normal seals by ToSeq for purge seal validation.
                var purgedRanges = new List<(long From, long To)>();
                var normalSealHashByToSeq = new Dictionary<long, byte[]>();
                for (var i = 0; i < seals.Count; i++)
                {
                    if (seals[i].Kind == AuditSealer.SealKindNormal)
                        normalSealHashByToSeq[seals[i].ToSeq] = seals[i].SealHash;
                    else if (seals[i].Kind == AuditSealer.SealKindPurge)
                        purgedRanges.Add((seals[i].FromSeq, seals[i].ToSeq));
                }

                long expectedSealNo = 1;
                long expectedNextNormalSeq = 1;
                byte[]? expectedPrevHash = null;

                for (var i = 0; i < seals.Count; i++)
                {
                    var seal = seals[i];
                    sealsChecked++;

                    // Check seal_number continuity
                    if (seal.SealNumber != expectedSealNo)
                    {
                        AddFinding(SpoAuditVerifyFindingKind.SealNumberGap, seal.SealNumber, null, null,
                            $"Expected seal_number {expectedSealNo} but found {seal.SealNumber}.");
                    }
                    expectedSealNo = seal.SealNumber + 1;

                    // Check previous_seal_hash chain link
                    if (expectedPrevHash is null)
                    {
                        if (seal.PreviousSealHash is { Length: > 0 })
                            AddFinding(SpoAuditVerifyFindingKind.SealChainBroken, seal.SealNumber, null, null, "First seal has non-null previous_seal_hash.");
                    }
                    else
                    {
                        if (seal.PreviousSealHash is null || !CryptographicOperations.FixedTimeEquals(seal.PreviousSealHash, expectedPrevHash))
                            AddFinding(SpoAuditVerifyFindingKind.SealChainBroken, seal.SealNumber, null, null, "previous_seal_hash does not match preceding seal_hash.");
                    }
                    expectedPrevHash = seal.SealHash;

                    // Verify HMAC-SHA256 seal_hash using the seal's key_id
                    try
                    {
                        // Safe: a model without tenant keys returned above.
                        using var baseKey = await model.KeysFor(connection)!.GetKeyAsync(async, connection, tenantId, seal.KeyId, cancellationToken).ConfigureAwait(false);
                        if (baseKey.IsDestroyed)
                        {
                            AddFinding(SpoAuditVerifyFindingKind.UnknownSealingKey, seal.SealNumber, null, null, $"Sealing key {seal.KeyId:D} is destroyed.");
                        }
                        else
                        {
                            var sealingKey = AuditValueProtector.DeriveSealingKey(baseKey.Key);
                            try
                            {
                                var recomputedSealHash = AuditSealer.ComputeSealHash(
                                    sealingKey, seal.SealNumber, seal.Kind, seal.FromSeq, seal.ToSeq,
                                    seal.PreviousSealHash, seal.EntriesHash);
                                if (!CryptographicOperations.FixedTimeEquals(recomputedSealHash, seal.SealHash))
                                    AddFinding(SpoAuditVerifyFindingKind.SealHashMismatch, seal.SealNumber, null, null, "Seal HMAC does not match stored seal_hash.");
                            }
                            finally
                            {
                                CryptographicOperations.ZeroMemory(sealingKey);
                            }
                        }
                    }
                    catch (SpoKeyUnknownException)
                    {
                        AddFinding(SpoAuditVerifyFindingKind.UnknownSealingKey, seal.SealNumber, null, null, $"Sealing key {seal.KeyId:D} is unknown.");
                    }

                    if (seal.Kind == AuditSealer.SealKindPurge)
                    {
                        if (!normalSealHashByToSeq.TryGetValue(seal.ToSeq, out var expectedLastHash)
                            || !CryptographicOperations.FixedTimeEquals(expectedLastHash, seal.EntriesHash))
                        {
                            AddFinding(SpoAuditVerifyFindingKind.PurgeSealMismatch, seal.SealNumber, seal.ToSeq, null,
                                "Purge seal entries_hash does not match the last purged normal seal.");
                        }
                        continue;
                    }

                    // Normal seal: check sequence continuity
                    if (seal.FromSeq != expectedNextNormalSeq)
                    {
                        AddFinding(SpoAuditVerifyFindingKind.SequenceGap, seal.SealNumber, seal.FromSeq, null,
                            $"Expected from_seq {expectedNextNormalSeq} but found {seal.FromSeq}.");
                    }
                    expectedNextNormalSeq = seal.ToSeq + 1;

                    // Skip entry-level check if this normal seal's range was legitimately purged
                    if (IsRangePurged(seal.FromSeq, seal.ToSeq, purgedRanges))
                        continue;

                    // Optional time window filter on seal
                    if (fromUtc.HasValue && seal.SealedAtUtc < fromUtc.Value)
                        continue;
                    if (toUtc.HasValue && seal.SealedAtUtc > toUtc.Value)
                        continue;

                    // Load all entries in [from_seq..to_seq]
                    SpoPredicate entryPred = new SpoAndPredicate(
                        new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.GreaterThanOrEqual, seal.FromSeq),
                        new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.LessThanOrEqual, seal.ToSeq));
                    if (model.TenantMode)
                        entryPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), entryPred);

                    var entryRows = async
                        ? await connection.QueryAsync(new SpoQuery(auditTable, entryPred, [new SpoOrdering(AuditTables.Seq, false)], null, null), cancellationToken).ConfigureAwait(false)
                        : connection.Query(new SpoQuery(auditTable, entryPred, [new SpoOrdering(AuditTables.Seq, false)], null, null));

                    var expectedCount = seal.ToSeq - seal.FromSeq + 1;
                    var recomputedEntryHashes = new List<byte[]>(entryRows.Count);
                    var expectedSeq = seal.FromSeq;

                    for (var e = 0; e < entryRows.Count; e++)
                    {
                        entriesChecked++;
                        var parsed = ReadAuditRowForHash(auditTable, model.TenantMode, model.CompanyMode, entryRows[e]);
                        if (parsed.Seq != expectedSeq)
                        {
                            AddFinding(SpoAuditVerifyFindingKind.EntryMissing, seal.SealNumber, expectedSeq, parsed.Id,
                                $"Expected seq {expectedSeq} but found {parsed.Seq}.");
                            expectedSeq = parsed.Seq;
                        }
                        expectedSeq++;

                        // Load value rows for this entry
                        SpoPredicate valPred = new SpoComparisonPredicate(AuditTables.AuditId, SpoComparisonOperator.Equal, parsed.Id);
                        if (model.TenantMode)
                            valPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), valPred);
                        var valRows = async
                            ? await connection.QueryAsync(new SpoQuery(valueTable, valPred, [new SpoOrdering(AuditTables.FieldNumber, false)], null, null), cancellationToken).ConfigureAwait(false)
                            : connection.Query(new SpoQuery(valueTable, valPred, [new SpoOrdering(AuditTables.FieldNumber, false)], null, null));

                        var valueRecords = new AuditValueRecord[valRows.Count];
                        for (var v = 0; v < valRows.Count; v++)
                            valueRecords[v] = ReadValueRecord(valueTable, valRows[v]);

                        var canonicalInput = parsed.Input;
                        var computedHash = AuditHasher.ComputeEntryHash(in canonicalInput, valueRecords);
                        if (parsed.StoredHash is null || !CryptographicOperations.FixedTimeEquals(computedHash, parsed.StoredHash))
                        {
                            AddFinding(SpoAuditVerifyFindingKind.EntryHashMismatch, seal.SealNumber, parsed.Seq, parsed.Id,
                                "Recomputed entry_hash does not match stored entry_hash.");
                        }
                        recomputedEntryHashes.Add(computedHash);
                    }

                    if (entryRows.Count != expectedCount)
                    {
                        AddFinding(SpoAuditVerifyFindingKind.EntryMissing, seal.SealNumber, expectedSeq, null,
                            $"Seal covers {expectedCount} entries ({seal.FromSeq}..{seal.ToSeq}) but found {entryRows.Count}.");
                    }

                    var computedEntriesHash = AuditSealer.ComputeEntriesHash(recomputedEntryHashes);
                    if (!CryptographicOperations.FixedTimeEquals(computedEntriesHash, seal.EntriesHash))
                    {
                        AddFinding(SpoAuditVerifyFindingKind.EntriesHashMismatch, seal.SealNumber, null, null,
                            "Recomputed entries_hash does not match seal entries_hash.");
                    }
                }
            }

            // An entry with a sequence number behind the last seal is covered by none: the sealer gives the number and writes the seal in one transaction.
            // A sealer can commit between the two reads, so after a hit the last seal is read again: an entry seen before it is covered by now.
            if (sealRows.Count > 0)
            {
                var lastSealed = await AuditSealer.FindMaxSealedSeqAsync(async, connection, sealTable, model.TenantMode, tenantId, cancellationToken).ConfigureAwait(false);
                while (true)
                {
                    SpoPredicate beyondPred = new SpoComparisonPredicate(AuditTables.Seq, SpoComparisonOperator.GreaterThan, lastSealed);
                    if (model.TenantMode)
                        beyondPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), beyondPred);
                    var beyondQuery = new SpoQuery(auditTable, beyondPred, [new SpoOrdering(AuditTables.Seq, false)], null, 100);
                    var beyondRows = async
                        ? await connection.QueryAsync(beyondQuery, cancellationToken).ConfigureAwait(false)
                        : connection.Query(beyondQuery);
                    if (beyondRows.Count == 0)
                        break;
                    var sealedNow = await AuditSealer.FindMaxSealedSeqAsync(async, connection, sealTable, model.TenantMode, tenantId, cancellationToken).ConfigureAwait(false);
                    if (sealedNow > lastSealed)
                    {
                        lastSealed = sealedNow;
                        continue;
                    }
                    foreach (var row in beyondRows)
                        AddFinding(SpoAuditVerifyFindingKind.SequenceGap, null,
                            Convert.ToInt64(row[AuditSealer.ColumnIndexOf(auditTable, AuditTables.Seq)]!, CultureInfo.InvariantCulture),
                            (Guid)row[AuditSealer.ColumnIndexOf(auditTable, AuditTables.Id)]!, "The entry has a sequence number that no seal covers.");
                    break;
                }
            }

            // Check for unsealed entries older than SealLag
            var lagCutoff = (model.TimeProvider.GetUtcNow() - model.AuditOptions.SealLagValue).UtcDateTime;
            SpoPredicate stalePred = new SpoAndPredicate(
                new SpoNullCheckPredicate(AuditTables.Seq, IsNull: true),
                AuditTables.OccurredAtBoundary(SpoComparisonOperator.LessThan, lagCutoff));
            if (model.TenantMode)
                stalePred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), stalePred);

            var staleRows = async
                ? await connection.QueryAsync(new SpoQuery(auditTable, stalePred, [new SpoOrdering(AuditTables.OccurredAt, false)], null, 100), cancellationToken).ConfigureAwait(false)
                : connection.Query(new SpoQuery(auditTable, stalePred, [new SpoOrdering(AuditTables.OccurredAt, false)], null, 100));

            var idIdx = AuditSealer.ColumnIndexOf(auditTable, AuditTables.Id);
            for (var i = 0; i < staleRows.Count; i++)
            {
                var id = (Guid)staleRows[i][idIdx]!;
                AddFinding(SpoAuditVerifyFindingKind.UnsealedPastLag, null, null, id, "Entry is older than SealLag and still unsealed.");
            }
        }

        var report = new SpoAuditVerifyReport(findings.Count == 0, sealsChecked, entriesChecked, firstBrokenSeal, findings);

        // Record AuditVerify entry with summary (never values).
        var summary = report.IsValid
            ? $"OK seals={sealsChecked} entries={entriesChecked}"
            : $"FAILED findings={findings.Count} seals={sealsChecked} entries={entriesChecked}";
        await AuditWriter.WriteAdminEntryAsync(
            async, model, connection, null, context, systemReason,
            SpoAuditKind.AuditVerify, null, null, null, summary, cancellationToken).ConfigureAwait(false);

        return report;
    }

    private static bool IsRangePurged(long fromSeq, long toSeq, List<(long From, long To)> purgedRanges)
    {
        for (var i = 0; i < purgedRanges.Count; i++)
            if (fromSeq >= purgedRanges[i].From && toSeq <= purgedRanges[i].To)
                return true;
        return false;
    }

    private readonly record struct SealRow(
        long SealNumber,
        long FromSeq,
        long ToSeq,
        DateTime SealedAtUtc,
        byte[] EntriesHash,
        byte[]? PreviousSealHash,
        byte[] SealHash,
        Guid KeyId,
        int Kind);

    private static SealRow ReadSeal(SchemaTable table, IReadOnlyList<object?> row) => new(
        SealNumber: Convert.ToInt64(row[AuditSealer.ColumnIndexOf(table, AuditTables.SealNumber)]!, CultureInfo.InvariantCulture),
        FromSeq: Convert.ToInt64(row[AuditSealer.ColumnIndexOf(table, AuditTables.FromSeq)]!, CultureInfo.InvariantCulture),
        ToSeq: Convert.ToInt64(row[AuditSealer.ColumnIndexOf(table, AuditTables.ToSeq)]!, CultureInfo.InvariantCulture),
        SealedAtUtc: AsUtc((DateTime)row[AuditSealer.ColumnIndexOf(table, AuditTables.SealedAt)]!),
        EntriesHash: (byte[])row[AuditSealer.ColumnIndexOf(table, AuditTables.EntriesHash)]!,
        PreviousSealHash: row[AuditSealer.ColumnIndexOf(table, AuditTables.PreviousSealHash)] as byte[],
        SealHash: (byte[])row[AuditSealer.ColumnIndexOf(table, AuditTables.SealHash)]!,
        KeyId: (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.KeyId)]!,
        Kind: Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.Kind)]!, CultureInfo.InvariantCulture));

    private readonly record struct ParsedAuditRow(Guid Id, long Seq, byte[]? StoredHash, AuditCanonicalWriter.EntryInput Input);

    private static ParsedAuditRow ReadAuditRowForHash(SchemaTable table, bool tenantMode, bool companyMode, IReadOnlyList<object?> row)
    {
        var tenantId = tenantMode ? (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.TenantId)]! : Guid.Empty;
        var id = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.Id)]!;
        var companyId = companyMode ? row[AuditSealer.ColumnIndexOf(table, AuditTables.CompanyId)] as Guid? : null;
        var seq = Convert.ToInt64(row[AuditSealer.ColumnIndexOf(table, AuditTables.Seq)]!, CultureInfo.InvariantCulture);
        var occurredAt = AsUtc((DateTime)row[AuditSealer.ColumnIndexOf(table, AuditTables.OccurredAt)]!);
        var actorId = row[AuditSealer.ColumnIndexOf(table, AuditTables.ActorId)] as Guid?;
        var actor = (string)row[AuditSealer.ColumnIndexOf(table, AuditTables.Actor)]!;
        var onBehalfId = row[AuditSealer.ColumnIndexOf(table, AuditTables.OnBehalfId)] as Guid?;
        var onBehalf = row[AuditSealer.ColumnIndexOf(table, AuditTables.OnBehalf)] as string;
        var kind = (SpoAuditKind)Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.Kind)]!, CultureInfo.InvariantCulture);
        var entityId = row[AuditSealer.ColumnIndexOf(table, AuditTables.EntityId)] as Guid?;
        var entityName = row[AuditSealer.ColumnIndexOf(table, AuditTables.EntityName)] as string;
        var entityKey = row[AuditSealer.ColumnIndexOf(table, AuditTables.EntityKey)] as string;
        var rowVersionObj = row[AuditSealer.ColumnIndexOf(table, AuditTables.RowVersion)];
        long? rowVersion = rowVersionObj is null ? null : Convert.ToInt64(rowVersionObj, CultureInfo.InvariantCulture);
        var relatedEntityId = row[AuditSealer.ColumnIndexOf(table, AuditTables.RelatedEntityId)] as Guid?;
        var relatedEntityKey = row[AuditSealer.ColumnIndexOf(table, AuditTables.RelatedEntityKey)] as string;
        var storedHash = row[AuditSealer.ColumnIndexOf(table, AuditTables.EntryHash)] as byte[];
        var transactionId = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.TransactionId)]!;
        var correlationId = row[AuditSealer.ColumnIndexOf(table, AuditTables.CorrelationId)] as string;
        var causationId = row[AuditSealer.ColumnIndexOf(table, AuditTables.CausationId)] as string;
        var reason = row[AuditSealer.ColumnIndexOf(table, AuditTables.Reason)] as string;
        var clientInfo = row[AuditSealer.ColumnIndexOf(table, AuditTables.ClientInfo)] as string;

        var input = new AuditCanonicalWriter.EntryInput(
            tenantMode, tenantId, id, companyId, occurredAt, actorId, actor, onBehalfId, onBehalf,
            kind, entityId, entityName, entityKey, rowVersion, relatedEntityId, relatedEntityKey,
            transactionId, correlationId, causationId, reason, clientInfo);
        return new ParsedAuditRow(id, seq, storedHash, input);
    }

    private static AuditValueRecord ReadValueRecord(SchemaTable table, IReadOnlyList<object?> row) => new(
        FieldNumber: Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.FieldNumber)]!, CultureInfo.InvariantCulture),
        FieldName: (string)row[AuditSealer.ColumnIndexOf(table, AuditTables.FieldName)]!,
        Treatment: (SpoAuditTreatment)Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.Treatment)]!, CultureInfo.InvariantCulture),
        OldValue: row[AuditSealer.ColumnIndexOf(table, AuditTables.OldValue)] as string,
        NewValue: row[AuditSealer.ColumnIndexOf(table, AuditTables.NewValue)] as string,
        OldHint: row[AuditSealer.ColumnIndexOf(table, AuditTables.OldHint)] as string,
        NewHint: row[AuditSealer.ColumnIndexOf(table, AuditTables.NewHint)] as string,
        KeyId: row[AuditSealer.ColumnIndexOf(table, AuditTables.KeyId)] as Guid?);

    private static DateTime AsUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
}
