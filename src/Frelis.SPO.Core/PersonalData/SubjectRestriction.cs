using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Processing restriction and lift operations and the commit-time <c>EXISTS</c> query builder (D-94, card P1.F17.4b).
/// </summary>
internal static class SubjectRestriction
{
    internal static async ValueTask<bool> RestrictInTransactionAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        Func<SpoSavepoint> savepoint,
        SpoLockWait wait,
        ISpoExecutionContext context,
        string? systemReason,
        Guid tenantId,
        Guid companyId,
        EntityMetadata subjectMetadata,
        Guid rootEntityId,
        string subjectKeyText,
        string cleanedReason,
        CancellationToken cancellationToken)
    {
        var version = await SubjectStateStore.LockVersionAsync(async, model, connection, transaction, savepoint,
            tenantId, SpoLockMode.Exclusive, wait, cancellationToken).ConfigureAwait(false);
        var existing = await SubjectStateStore.FindStateBySubjectAsync(
            async, model, connection, tenantId, rootEntityId, subjectKeyText, cancellationToken).ConfigureAwait(false);
        if (existing is { State: SubjectStateKind.Erased })
            throw new SpoSubjectErasedException(subjectMetadata.ClrName, "*", subjectMetadata.ClrName);
        if (existing is { State: SubjectStateKind.Restricted })
            return false;

        var now = TruncateToMicroseconds(model.TimeProvider.GetUtcNow().UtcDateTime);
        var actor = Truncate(AuditEntryBuilder.ActorOf(context, systemReason), PersonalDataTables.ActorMaxLength);

        await SubjectStateStore.SetStateAsync(
            async, model, connection, transaction, tenantId, companyId, rootEntityId, subjectKeyText,
            SubjectStateKind.Restricted, version, now, actor, cleanedReason, cancellationToken).ConfigureAwait(false);

        await AuditWriter.WriteAdminEntryAsync(
            async, model, connection, transaction, context, systemReason,
            SpoAuditKind.PrivacyRestrict, subjectMetadata.Id.Value, subjectMetadata.ClrName,
            subjectKeyText, cleanedReason, cancellationToken, subjectCompany: companyId == Guid.Empty ? null : companyId).ConfigureAwait(false);

        return true;
    }

    internal static async ValueTask<bool> LiftInTransactionAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        Func<SpoSavepoint> savepoint,
        SpoLockWait wait,
        ISpoExecutionContext context,
        string? systemReason,
        Guid tenantId,
        Guid companyId,
        EntityMetadata subjectMetadata,
        Guid rootEntityId,
        string subjectKeyText,
        string cleanedReason,
        CancellationToken cancellationToken)
    {
        var version = await SubjectStateStore.LockVersionAsync(async, model, connection, transaction, savepoint,
            tenantId, SpoLockMode.Exclusive, wait, cancellationToken).ConfigureAwait(false);
        var existing = await SubjectStateStore.FindStateBySubjectAsync(
            async, model, connection, tenantId, rootEntityId, subjectKeyText, cancellationToken).ConfigureAwait(false);
        if (existing is null || existing.State != SubjectStateKind.Restricted)
            return false;

        var now = TruncateToMicroseconds(model.TimeProvider.GetUtcNow().UtcDateTime);
        var actor = Truncate(AuditEntryBuilder.ActorOf(context, systemReason), PersonalDataTables.ActorMaxLength);

        await SubjectStateStore.LiftRestrictionAsync(
            async, model, connection, transaction, tenantId, existing.CompanyId, rootEntityId, subjectKeyText,
            version, now, actor, cancellationToken).ConfigureAwait(false);

        await AuditWriter.WriteAdminEntryAsync(
            async, model, connection, transaction, context, systemReason,
            SpoAuditKind.PrivacyLift, subjectMetadata.Id.Value, subjectMetadata.ClrName,
            subjectKeyText, cleanedReason, cancellationToken, subjectCompany: companyId == Guid.Empty ? null : companyId).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Builds one <c>EXISTS</c>-ready <see cref="SpoQuery"/> for <paramref name="holder"/> checking whether any of
    /// <paramref name="changedRowKeys"/> belongs to any restricted subject in <paramref name="restrictedByRoot"/>.
    /// Returns null when <paramref name="holder"/> has no relationship to any restricted subject root.
    /// </summary>
    internal static (SpoQuery Query, Guid FirstSubjectRootId)? BuildExistsQuery(
        SpoModel model,
        RowScope rowScope,
        EntityInfo holder,
        IReadOnlyList<object> changedRowKeys,
        IReadOnlyDictionary<Guid, IReadOnlyList<object>> restrictedByRoot)
    {
        if (changedRowKeys.Count == 0 || restrictedByRoot.Count == 0 || holder.KeyColumns.Count != 1)
            return null;

        var holderRootId = (holder.Metadata.Hierarchy?.RootId ?? holder.Metadata.Id).Value;
        var keyCol = holder.Table.Columns[holder.KeyColumns[0]].Name;
        SpoPredicate? subjectPred = null;
        Guid firstSubjectRoot = Guid.Empty;

        foreach (var (subjectRootId, restrictedKeys) in restrictedByRoot)
        {
            if (restrictedKeys.Count == 0)
                continue;

            if (holderRootId == subjectRootId)
            {
                var direct = InPredicate(keyCol, restrictedKeys);
                subjectPred = subjectPred is null ? direct : new SpoOrPredicate(subjectPred, direct);
                if (firstSubjectRoot == Guid.Empty)
                    firstSubjectRoot = subjectRootId;
            }

            foreach (var entry in model.SubjectPaths.MembershipOf(new EntityId(subjectRootId)))
            {
                var entryRootId = (entry.Holder.Metadata.Hierarchy?.RootId ?? entry.Holder.Metadata.Id).Value;
                if (entryRootId != holderRootId)
                    continue;
                var pathPred = ReferenceEquals(holder, entry.Holder)
                    ? PathInCondition(model, rowScope, holder, entry.Path, 0, restrictedKeys)
                    : HolderKeysInRestrictedPath(model, rowScope, keyCol, entry.Holder, entry.Path, restrictedKeys);
                subjectPred = subjectPred is null ? pathPred : new SpoOrPredicate(subjectPred, pathPred);
                if (firstSubjectRoot == Guid.Empty)
                    firstSubjectRoot = subjectRootId;
            }

            if (FileOwnership.IsFile(new EntityId(holderRootId)))
            {
                var addedDirectOwner = false;
                foreach (var fileOwner in model.SubjectPaths.FileOwnersOf(new EntityId(subjectRootId)))
                {
                    if (fileOwner.FileRootId.Value != holderRootId)
                        continue;
                    if (fileOwner.IsDirectSubjectOwner)
                    {
                        if (addedDirectOwner)
                            continue;
                        addedDirectOwner = true;
                        var ownerTypeCol = holder.Table.Columns[holder.FindColumnByNumber(FilesModule.OwnerTypeNumber)].Name;
                        var ownerIdCol = holder.Table.Columns[holder.FindColumnByNumber(FilesModule.OwnerIdNumber)].Name;
                        var textKeys = restrictedKeys.Select(static k => (object)BoundData.RowKeyText(k)).ToArray();
                        var directFile = new SpoAndPredicate(
                            new SpoComparisonPredicate(ownerTypeCol, SpoComparisonOperator.Equal, subjectRootId),
                            InPredicate(ownerIdCol, textKeys));
                        subjectPred = subjectPred is null ? directFile : new SpoOrPredicate(subjectPred, directFile);
                        if (firstSubjectRoot == Guid.Empty)
                            firstSubjectRoot = subjectRootId;
                    }
                    else if (!FileOwnership.IsFile(fileOwner.Owner.Metadata.Hierarchy?.RootId ?? fileOwner.Owner.Metadata.Id))
                    {
                        var ownerPath = PathInCondition(model, rowScope, fileOwner.Owner, fileOwner.OwnerPath, 0, restrictedKeys);
                        var nonNullFile = new SpoNullCheckPredicate(fileOwner.FileFkColumn, IsNull: false);
                        SpoPredicate ownerPred = new SpoAndPredicate(ownerPath, nonNullFile);
                        if (fileOwner.Owner.Table.TypeFilter is { } ownerTf)
                            ownerPred = new SpoAndPredicate(ownerTf, ownerPred);
                        var ownerWhere = rowScope.Where(fileOwner.Owner.Table, ownerPred, filtered: false);
                        var fileSubquery = new SpoSubqueryPredicate(keyCol, RowScope.StoredOf(fileOwner.Owner.Table), fileOwner.FileFkColumn, ownerWhere);
                        subjectPred = subjectPred is null ? fileSubquery : new SpoOrPredicate(subjectPred, fileSubquery);
                        if (firstSubjectRoot == Guid.Empty)
                            firstSubjectRoot = subjectRootId;
                    }
                }
            }
        }

        if (subjectPred is null)
            return null;

        SpoPredicate combined = new SpoAndPredicate(InPredicate(keyCol, changedRowKeys), subjectPred);
        if (holder.Table.TypeFilter is { } typeFilter)
            combined = new SpoAndPredicate(typeFilter, combined);
        var where = rowScope.Where(holder.Table, combined, filtered: false);
        return (new SpoQuery(RowScope.StoredOf(holder.Table), where, [], null, null), firstSubjectRoot);
    }

    /// <summary>The restricted subjects' keys per subject root, parsed to the key column's type.</summary>
    internal static Dictionary<Guid, IReadOnlyList<object>> KeysByRoot(SpoModel model, IReadOnlyList<SubjectStateRow> restricted)
    {
        var lists = new Dictionary<Guid, List<object>>();
        foreach (var row in restricted)
        {
            if (model.FindEntity(row.EntityId) is not { } subject || ParseSubjectKey(subject, row.SubjectKey) is not { } key)
                continue;
            if (!lists.TryGetValue(row.EntityId, out var list))
                lists[row.EntityId] = list = [];
            list.Add(key);
        }
        return lists.ToDictionary(static p => p.Key, static p => (IReadOnlyList<object>)p.Value);
    }

    /// <summary>
    /// The condition "<paramref name="column"/> holds the key of a <paramref name="end"/> row in a restricted subject's set": the subject's own
    /// key, or a row on a subject path. Null when no restricted subject's set can hold a row of that class.
    /// </summary>
    internal static (SpoPredicate Predicate, Guid FirstSubjectRootId, int KeyCount)? InRestrictedSet(
        SpoModel model,
        RowScope rowScope,
        string column,
        EntityMetadata end,
        IReadOnlyDictionary<Guid, IReadOnlyList<object>> restrictedByRoot)
    {
        var endRootId = (end.Hierarchy?.RootId ?? end.Id).Value;
        SpoPredicate? condition = null;
        var firstSubjectRoot = Guid.Empty;
        var keyCount = 0; // the restricted keys the condition carries, once per path
        foreach (var (subjectRootId, restrictedKeys) in restrictedByRoot)
        {
            if (endRootId == subjectRootId)
                Add(InPredicate(column, restrictedKeys), subjectRootId, restrictedKeys.Count);

            foreach (var entry in model.SubjectPaths.MembershipOf(new EntityId(subjectRootId)))
            {
                var holder = entry.Holder;
                if ((holder.Metadata.Hierarchy?.RootId ?? holder.Metadata.Id).Value != endRootId)
                    continue;
                Add(HolderKeysInRestrictedPath(model, rowScope, column, holder, entry.Path, restrictedKeys),
                    subjectRootId, restrictedKeys.Count);
            }
        }
        return condition is null ? null : (condition, firstSubjectRoot, keyCount);

        void Add(SpoPredicate predicate, Guid subjectRootId, int keys)
        {
            keyCount += keys;
            condition = condition is null ? predicate : new SpoOrPredicate(condition, predicate);
            if (firstSubjectRoot == Guid.Empty)
                firstSubjectRoot = subjectRootId;
        }
    }

    /// <summary>Parses a stored <c>spo_subject_state.subject_key</c> text back to the key column's CLR type.</summary>
    internal static object? ParseSubjectKey(EntityInfo subjectInfo, string keyText)
    {
        if (subjectInfo.KeyColumns.Count != 1)
            return null;
        return subjectInfo.Table.Columns[subjectInfo.KeyColumns[0]].StorageType switch
        {
            SpoStorageType.Guid => Guid.TryParseExact(keyText, "D", out var g) || Guid.TryParse(keyText, out g) ? g : null,
            SpoStorageType.Int32 => int.TryParse(keyText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null,
            SpoStorageType.Int64 => long.TryParse(keyText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
            SpoStorageType.String => keyText,
            _ => keyText,
        };
    }

    private static SpoPredicate InPredicate(string column, IReadOnlyList<object> values)
    {
        var rows = new IReadOnlyList<object>[values.Count];
        for (var i = 0; i < values.Count; i++)
            rows[i] = [values[i]];
        return new SpoKeyInPredicate([column], rows);
    }

    private static SpoPredicate HolderKeysInRestrictedPath(SpoModel model, RowScope rowScope, string outerColumn,
        EntityInfo holder, IReadOnlyList<int> path, IReadOnlyList<object> restrictedKeys)
    {
        var rows = PathInCondition(model, rowScope, holder, path, 0, restrictedKeys);
        if (holder.Table.TypeFilter is { } typeFilter)
            rows = new SpoAndPredicate(typeFilter, rows);
        var key = holder.Table.Columns[holder.KeyColumns[0]].Name;
        return new SpoSubqueryPredicate(outerColumn, RowScope.StoredOf(holder.Table), key, rowScope.Where(holder.Table, rows, filtered: false));
    }

    private static SpoPredicate PathInCondition(
        SpoModel model,
        RowScope rowScope,
        EntityInfo current,
        IReadOnlyList<int> path,
        int hop,
        IReadOnlyList<object> restrictedKeys)
    {
        var fkCol = current.Table.Columns[current.FindColumnByNumber(path[hop])].Name;
        if (hop == path.Count - 1)
            return InPredicate(fkCol, restrictedKeys);

        var next = NextHop(model, current, path[hop])!;
        var nextPred = PathInCondition(model, rowScope, next, path, hop + 1, restrictedKeys);
        if (next.Table.TypeFilter is { } typeFilter)
            nextPred = new SpoAndPredicate(typeFilter, nextPred);
        var innerWhere = rowScope.Where(next.Table, nextPred, filtered: false);
        return new SpoSubqueryPredicate(fkCol, RowScope.StoredOf(next.Table), next.Table.Columns[next.KeyColumns[0]].Name, innerWhere);
    }

    private static EntityInfo? NextHop(SpoModel model, EntityInfo current, int fieldNumber)
    {
        foreach (var association in current.Metadata.Associations)
        {
            if (association.Kind == AssociationKind.Reference
                && association.ForeignKeyFieldNumbers.Count == 1
                && association.ForeignKeyFieldNumbers[0] == fieldNumber)
                return model.FindEntity(association.TargetClrType);
        }
        return null;
    }

    private static DateTime TruncateToMicroseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;
}
