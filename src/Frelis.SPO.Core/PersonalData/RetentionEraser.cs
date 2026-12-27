using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Explicit erasure of expired personal-data fields in batches (D-94, card P1.F17.5).
/// Sets expired fields and their search hashes to <c>NULL</c>, increments the row version, stamps modified columns,
/// re-checks version and cut-off in SQL <c>WHERE</c>, writes a <c>PrivacyRetentionErase</c> audit entry for each erased item, and never destroys any key.
/// </summary>
internal static class RetentionEraser
{
    internal sealed class RowErasure(long reportVersion)
    {
        internal long ReportVersion { get; } = reportVersion;
        internal long WrittenVersion { get; set; }
        internal HashSet<string> Fields { get; } = new(StringComparer.Ordinal);
    }

    internal static BulkCommand BuildEraseCommand(
        RowScope rowScope,
        EntityInfo info,
        IReadOnlyList<ProtectedColumn> targetColumns,
        string fromColumnName,
        object rowKey,
        Guid? companyId,
        long? expectedVersion,
        object cutoffParam,
        DateTime nowUtc,
        string? actor)
    {
        var stored = RowScope.StoredOf(info.Table);
        var keyCol = info.Table.Columns[info.KeyColumns[0]].Name;

        var sets = new List<BulkAssignment>();
        foreach (var col in targetColumns)
        {
            sets.Add(new BulkAssignment(col.Field.Column, new BulkConstant(null)));
            if (col.HashColumn is { } hashCol)
                sets.Add(new BulkAssignment(hashCol, new BulkConstant(null)));
        }

        if (info.VersionColumn >= 0 && expectedVersion is { } ver)
            sets.Add(new BulkAssignment(info.Table.Columns[info.VersionColumn].Name, new BulkConstant(ver + 1L)));
        if (info.ModifiedColumn >= 0)
            sets.Add(new BulkAssignment(info.Table.Columns[info.ModifiedColumn].Name, new BulkConstant(nowUtc)));
        if (info.ModifiedByColumn >= 0)
            sets.Add(new BulkAssignment(info.Table.Columns[info.ModifiedByColumn].Name, new BulkConstant(actor)));

        SpoPredicate where = new SpoAndPredicate(
            new SpoComparisonPredicate(keyCol, SpoComparisonOperator.Equal, rowKey),
            new SpoAndPredicate(
                new SpoNullCheckPredicate(fromColumnName, IsNull: false),
                new SpoComparisonPredicate(fromColumnName, SpoComparisonOperator.LessThan, cutoffParam)));

        // The candidate's company determined its retention policy. The statement must prove that the matched row still belongs to it.
        if (stored.CompanyColumn is { } companyColumn)
            where = new SpoAndPredicate(where, new SpoComparisonPredicate(companyColumn, SpoComparisonOperator.Equal,
                companyId ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement,
                    Frelis.SPO.Core.Resources.CoreMessages.UnscopedStatement(stored.Name))));

        if (info.VersionColumn >= 0 && expectedVersion is { } expected)
            where = new SpoAndPredicate(where, new SpoComparisonPredicate(info.Table.Columns[info.VersionColumn].Name, SpoComparisonOperator.Equal, expected));

        if (info.Table.TypeFilter is { } tf)
            where = new SpoAndPredicate(tf, where);

        var scopedWhere = rowScope.Where(info.Table, where, filtered: false);
        return new BulkCommand(stored, scopedWhere, sets, []);
    }

    internal static async ValueTask<(int Erased, int SkippedChanged, int SkippedRestricted)> EraseBatchInTransactionAsync(
        bool async,
        SpoModel model,
        RowScope rowScope,
        ISpoConnection connection,
        ISpoTransaction transaction,
        ISpoExecutionContext context,
        string? systemReason,
        Guid tenantId,
        IReadOnlyList<SpoExpiredItem> batch,
        HashSet<(string Entity, string SubjectKey)> restrictedSet,
        string? overrideRestrictionReason,
        string cleanedReason,
        List<SpoExpiredItem> skippedItems,
        Dictionary<(string Entity, Guid? Company, object Key), RowErasure> changedByThisRun,
        CancellationToken ct)
    {
        var nowUtc = TruncateToMicroseconds(model.TimeProvider.GetUtcNow().UtcDateTime);
        var today = DateOnly.FromDateTime(nowUtc);
        var actor = Truncate(AuditEntryBuilder.ActorOf(context, systemReason), PersonalDataTables.ActorMaxLength);
        var bulk = (IBulkConnection)connection;

        int erased = 0, skippedChanged = 0, skippedRestricted = 0;

        foreach (var item in batch)
        {
            ct.ThrowIfCancellationRequested();

            // Find the current fields described by the report. One item carries one purpose, retention source and subject path.
            var info = model.FindEntity(item.Entity);
            if (info is null || info.KeyColumns.Count != 1 || item.Key.Count != 1 || item.Key.ValueAt(0) is not { } rowKey)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            var targetCols = new List<ProtectedColumn>();
            string? fromColName = null;
            foreach (var fieldName in item.Fields.Distinct(StringComparer.Ordinal))
            {
                var col = info.Protected.FirstOrDefault(c => string.Equals(c.Property.ClrName, fieldName, StringComparison.Ordinal));
                if (col is null || !col.Protection.IsPersonalData || col.Protection.Purpose != item.Purpose
                    || (targetCols.Count > 0 && !SameSubjectPath(targetCols[0].SubjectPath, col.SubjectPath))
                    || RetentionSearch.ResolveRetentionFromColumn(model, info, col.Protection.RetentionFrom) is not { } fieldDate
                    || (fromColName is not null && fromColName != fieldDate))
                {
                    targetCols.Clear();
                    break;
                }
                targetCols.Add(col);
                fromColName = fieldDate;
            }

            if (targetCols.Count == 0 || fromColName is null)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            var stored = RowScope.StoredOf(info.Table);
            var fromSchema = stored.Columns.FirstOrDefault(c => string.Equals(c.Name, fromColName, StringComparison.Ordinal));
            if (fromSchema is null)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            var companyId = stored.CompanyColumn is not null ? item.CompanyId : null;
            if (stored.CompanyColumn is not null && (companyId is null || companyId == Guid.Empty))
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            var subject = targetCols[0].SubjectPath is { } path
                ? await RetentionSearch.ReadSubjectAsync(async, model, rowScope, connection, info, rowKey, companyId, path, ct).ConfigureAwait(false)
                : null;
            if (subject?.EntityName != item.SubjectEntity || subject?.KeyText != item.SubjectKey)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }
            var isRestricted = item.IsRestricted
                || (subject is { } person && restrictedSet.Contains((person.EntityName, person.KeyText)));
            if (isRestricted && overrideRestrictionReason is null)
            {
                skippedRestricted++;
                skippedItems.Add(item);
                continue;
            }

            var currentPolicy = await PolicyStore.GetEffectiveAsync(async, model, connection, tenantId, companyId, item.Purpose, today, ct).ConfigureAwait(false);
            if (currentPolicy.Retention is null)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            var cutoffDate = RetentionCutoff.ComputeCutoffDate(today, currentPolicy.Retention);
            var cutoffParam = RetentionCutoff.ToParameterValue(cutoffDate, fromSchema.StorageType);

            var row = (item.Entity, companyId, rowKey);
            var expectedVersion = item.RowVersion;
            changedByThisRun.TryGetValue(row, out var previous);
            if (previous is not null && expectedVersion == previous.ReportVersion)
            {
                if (item.Fields.All(previous.Fields.Contains))
                {
                    skippedChanged++;
                    skippedItems.Add(item);
                    continue;
                }
                expectedVersion = previous.WrittenVersion;
            }

            var command = BuildEraseCommand(rowScope, info, targetCols, fromColName, rowKey, companyId, expectedVersion, cutoffParam, nowUtc, actor);
            var affected = async
                ? await bulk.ExecuteBulkAsync(transaction, command, ct).ConfigureAwait(false)
                : bulk.ExecuteBulk(transaction, command);

            if (affected == 0)
            {
                skippedChanged++;
                skippedItems.Add(item);
                continue;
            }

            if (info.VersionColumn >= 0 && expectedVersion is { } storedVersion)
            {
                var erasure = previous ?? new RowErasure(storedVersion);
                erasure.WrittenVersion = storedVersion + 1;
                erasure.Fields.UnionWith(item.Fields);
                changedByThisRun[row] = erasure;
            }

            erased++;
            var auditReason = isRestricted && overrideRestrictionReason is not null
                ? $"{cleanedReason} (override: {overrideRestrictionReason})"
                : cleanedReason;
            await AuditWriter.WriteAdminEntryAsync(
                async,
                model,
                connection,
                transaction,
                context,
                systemReason,
                SpoAuditKind.PrivacyRetentionErase,
                info.Metadata.Id.Value,
                info.Metadata.ClrName,
                BoundData.RowKeyText(rowKey),
                auditReason,
                ct,
                subjectCompany: companyId).ConfigureAwait(false);
        }

        return (erased, skippedChanged, skippedRestricted);
    }

    private static DateTime TruncateToMicroseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;

    private static bool SameSubjectPath(IReadOnlyList<int>? first, IReadOnlyList<int>? second) =>
        first is null ? second is null : second is not null && first.SequenceEqual(second);
}
