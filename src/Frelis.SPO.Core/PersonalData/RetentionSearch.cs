using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Read-only retention search (D-94, card P1.F17.5): finds expired personal-data fields per type x company x purpose,
/// marks restricted subjects, skips erased non-retained fields, reports purposes without a period, and lists subjects with nothing personal left.
/// </summary>
internal static class RetentionSearch
{
    internal static async ValueTask<SpoExpiredReport> FindExpiredAsync(
        bool async,
        SpoModel model,
        RowScope rowScope,
        ISpoConnection connection,
        Guid tenantId,
        DateOnly? asOf,
        CancellationToken ct)
    {
        var today = asOf ?? DateOnly.FromDateTime(model.TimeProvider.GetUtcNow().UtcDateTime);
        var states = await SubjectStateStore.ReadTenantStatesAsync(async, model, connection, tenantId, null, ct).ConfigureAwait(false);
        var erasedSet = new HashSet<(Guid EntityId, string SubjectKey)>();
        var restrictedSet = new HashSet<(Guid EntityId, string SubjectKey)>();
        foreach (var s in states)
        {
            if (s.State == SubjectStateKind.Erased)
                erasedSet.Add((s.EntityId, s.SubjectKey));
            else if (s.State == SubjectStateKind.Restricted)
                restrictedSet.Add((s.EntityId, s.SubjectKey));
        }

        var allPolicies = await PolicyStore.ListAsync(async, model, connection, tenantId, ct).ConfigureAwait(false);
        var policiesByPurpose = new Dictionary<string, List<SpoRetentionPolicy>>(StringComparer.Ordinal);
        foreach (var p in allPolicies)
        {
            if (!policiesByPurpose.TryGetValue(p.Purpose, out var list))
                policiesByPurpose[p.Purpose] = list = [];
            list.Add(p);
        }

        var items = new List<SpoExpiredItem>();
        var noPeriodPurposes = new HashSet<string>(StringComparer.Ordinal);

        // Group personal-data fields by class, purpose, retention date and subject path.
        foreach (var info in model.ProtectedEntities)
        {
            if (info.IsNonPersistent || info.KeyColumns.Count != 1)
                continue;
            var stored = RowScope.StoredOf(info.Table);
            var groups = new Dictionary<(string Purpose, string FromCol, string? SubjectPath), List<ProtectedColumn>>();
            foreach (var col in info.Protected)
            {
                if (!col.Protection.IsPersonalData || string.IsNullOrEmpty(col.Protection.Purpose))
                    continue;
                var fromColName = ResolveRetentionFromColumn(model, info, col.Protection.RetentionFrom);
                if (fromColName is null)
                    continue;
                var key = (col.Protection.Purpose, fromColName, col.SubjectPath is { } path ? string.Join(',', path) : null);
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = [];
                list.Add(col);
            }

            foreach (var ((purpose, fromColName, _), fields) in groups)
            {
                var fromSchema = stored.Columns.FirstOrDefault(c => string.Equals(c.Name, fromColName, StringComparison.Ordinal));
                if (fromSchema is null)
                    continue;

                var purposePolicies = policiesByPurpose.TryGetValue(purpose, out var pp) ? pp : null;
                var companyOverrides = model.CompanyMode && stored.CompanyColumn is not null && purposePolicies is not null
                    ? purposePolicies.Where(static p => p.CompanyId is not null).Select(static p => p.CompanyId!.Value).Distinct().ToList()
                    : [];

                // 1. Evaluate each company override slice separately.
                foreach (var overrideCompany in companyOverrides)
                {
                    var eff = await PolicyStore.GetEffectiveAsync(async, model, connection, tenantId, overrideCompany, purpose, today, ct).ConfigureAwait(false);
                    if (eff.Retention is null)
                    {
                        noPeriodPurposes.Add(purpose);
                        continue;
                    }
                    await QueryExpiredSliceAsync(
                        async, model, rowScope, connection, info, stored, fromSchema, fields, purpose, eff, today,
                        includeCompany: overrideCompany, excludeCompanies: null, erasedSet, restrictedSet, items, ct).ConfigureAwait(false);
                }

                // 2. Evaluate tenant-default slice (all rows when no company overrides, or all companies not in companyOverrides).
                var defaultEff = await PolicyStore.GetEffectiveAsync(async, model, connection, tenantId, null, purpose, today, ct).ConfigureAwait(false);
                if (defaultEff.Retention is null)
                {
                    noPeriodPurposes.Add(purpose);
                    continue;
                }
                await QueryExpiredSliceAsync(
                    async, model, rowScope, connection, info, stored, fromSchema, fields, purpose, defaultEff, today,
                    includeCompany: null, excludeCompanies: companyOverrides.Count > 0 ? companyOverrides : null,
                    erasedSet, restrictedSet, items, ct).ConfigureAwait(false);
            }
        }

        items.Sort(static (a, b) =>
        {
            var cmp = string.CompareOrdinal(a.Entity, b.Entity);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.Purpose, b.Purpose);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(BoundData.RowKeyText(a.Key.ValueAt(0)!), BoundData.RowKeyText(b.Key.ValueAt(0)!));
        });

        var nothingLeft = await FindSubjectsWithNothingLeftAsync(async, model, rowScope, connection, erasedSet, ct).ConfigureAwait(false);
        var sortedNoPeriod = noPeriodPurposes.OrderBy(static p => p, StringComparer.Ordinal).ToList();

        return new SpoExpiredReport(today, items, sortedNoPeriod, nothingLeft);
    }

    internal static string? ResolveRetentionFromColumn(SpoModel model, EntityInfo info, string? retentionFromProperty)
    {
        if (!string.IsNullOrEmpty(retentionFromProperty))
        {
            var prop = info.Metadata.Properties.FirstOrDefault(p => string.Equals(p.ClrName, retentionFromProperty, StringComparison.Ordinal));
            return prop is null ? null : Schema.PropertyColumns.Of(prop, info.Metadata, model.BaseObjectOptions, model.NamingConvention);
        }
        return info.CreatedColumn >= 0 ? info.Table.Columns[info.CreatedColumn].Name : null;
    }

    internal static SpoQuery BuildExpiredSearchQuery(
        RowScope rowScope,
        EntityInfo info,
        SchemaTable stored,
        SchemaColumn fromSchema,
        IReadOnlyList<ProtectedColumn> fields,
        object cutoffParam,
        Guid? includeCompany,
        IReadOnlyList<Guid>? excludeCompanies,
        IReadOnlyList<string> selectColumns)
    {
        SpoPredicate nonNullFields = new SpoNullCheckPredicate(fields[0].Field.Column, IsNull: false);
        for (var i = 1; i < fields.Count; i++)
            nonNullFields = new SpoOrPredicate(nonNullFields, new SpoNullCheckPredicate(fields[i].Field.Column, IsNull: false));

        SpoPredicate pred = new SpoAndPredicate(
            new SpoAndPredicate(
                new SpoNullCheckPredicate(fromSchema.Name, IsNull: false),
                new SpoComparisonPredicate(fromSchema.Name, SpoComparisonOperator.LessThan, cutoffParam)),
            nonNullFields);

        if (stored.CompanyColumn is { } compCol)
        {
            if (includeCompany is { } onlyCompany)
                pred = new SpoAndPredicate(new SpoComparisonPredicate(compCol, SpoComparisonOperator.Equal, onlyCompany), pred);
            else if (excludeCompanies is { Count: > 0 })
            {
                foreach (var ex in excludeCompanies)
                    pred = new SpoAndPredicate(new SpoComparisonPredicate(compCol, SpoComparisonOperator.NotEqual, ex), pred);
            }
        }

        if (info.Table.TypeFilter is { } typeFilter)
            pred = new SpoAndPredicate(typeFilter, pred);

        var where = rowScope.Where(info.Table, pred, filtered: false);
        return new SpoQuery(stored, where, [], null, null) { Columns = selectColumns };
    }

    private static async ValueTask QueryExpiredSliceAsync(
        bool async,
        SpoModel model,
        RowScope rowScope,
        ISpoConnection connection,
        EntityInfo info,
        SchemaTable stored,
        SchemaColumn fromSchema,
        List<ProtectedColumn> fields,
        string purpose,
        SpoEffectiveRetention effective,
        DateOnly today,
        Guid? includeCompany,
        IReadOnlyList<Guid>? excludeCompanies,
        HashSet<(Guid EntityId, string SubjectKey)> erasedSet,
        HashSet<(Guid EntityId, string SubjectKey)> restrictedSet,
        List<SpoExpiredItem> output,
        CancellationToken ct)
    {
        var cutoffDate = RetentionCutoff.ComputeCutoffDate(today, effective.Retention!);
        var cutoffParam = RetentionCutoff.ToParameterValue(cutoffDate, fromSchema.StorageType);

        var keyCol = info.Table.Columns[info.KeyColumns[0]].Name;
        var versionCol = info.VersionColumn >= 0 ? info.Table.Columns[info.VersionColumn].Name : null;
        var companyCol = stored.CompanyColumn;

        var selectCols = new List<string> { keyCol, fromSchema.Name };
        var versionIdx = -1;
        if (versionCol is not null) { versionIdx = selectCols.Count; selectCols.Add(versionCol); }
        var companyIdx = -1;
        if (companyCol is not null) { companyIdx = selectCols.Count; selectCols.Add(companyCol); }

        var fieldStartIdx = selectCols.Count;
        foreach (var f in fields)
            selectCols.Add(f.Field.Column);

        var path = fields[0].SubjectPath;
        var subjectIndex = -1;
        if (path is { Count: > 0 } && info.FindColumnByNumber(path[0]) is var firstColumn and >= 0)
        {
            subjectIndex = selectCols.Count;
            selectCols.Add(info.Table.Columns[firstColumn].Name);
        }

        var query = BuildExpiredSearchQuery(rowScope, info, stored, fromSchema, fields, cutoffParam, includeCompany, excludeCompanies, selectCols);
        var rows = async
            ? await connection.QueryAsync(query, ct).ConfigureAwait(false)
            : connection.Query(query);

        foreach (var row in rows)
        {
            var rowKey = row[0]!;
            var fromVal = row[1]!;
            long? version = versionIdx >= 0 && row[versionIdx] is not null
                ? Convert.ToInt64(row[versionIdx]!, System.Globalization.CultureInfo.InvariantCulture)
                : null;
            Guid? companyId = companyIdx >= 0 && row[companyIdx] is Guid g ? g : null;

            var subject = path is null ? null : await ResolveSubjectAsync(async, model, rowScope, connection,
                info, rowKey, path, subjectIndex < 0 ? null : row[subjectIndex], ct).ConfigureAwait(false);

            var isErased = subject is not null && erasedSet.Contains((subject.Value.RootId, subject.Value.KeyText));
            var isRestricted = subject is not null && restrictedSet.Contains((subject.Value.RootId, subject.Value.KeyText));

            var nonNullFieldNames = new List<string>();
            for (var i = 0; i < fields.Count; i++)
            {
                if (row[fieldStartIdx + i] is null)
                    continue;
                // Erased people do not appear except their retained fields.
                if (isErased && !fields[i].Protection.Retain)
                    continue;
                nonNullFieldNames.Add(fields[i].Property.ClrName);
            }

            if (nonNullFieldNames.Count == 0)
                continue;

            var expiredSince = RetentionCutoff.ComputeExpiredSince(fromVal, effective.Retention!);
            output.Add(new SpoExpiredItem(
                info.Metadata.ClrName,
                new SpoKeyValue(rowKey),
                version,
                companyId,
                nonNullFieldNames,
                purpose,
                effective.Retention!,
                effective.Source,
                expiredSince,
                isRestricted,
                subject?.EntityName,
                subject?.KeyText));
        }
    }

    internal static async ValueTask<(Guid RootId, string KeyText, string EntityName)?> ReadSubjectAsync(
        bool async, SpoModel model, RowScope rowScope, ISpoConnection connection, EntityInfo info, object rowKey,
        Guid? company, IReadOnlyList<int> path, CancellationToken ct)
    {
        object? firstKey = null;
        if (path.Count > 0)
        {
            if (info.FindColumnByNumber(path[0]) is not (var firstColumn and >= 0))
                return null;
            var stored = RowScope.StoredOf(info.Table);
            var keyColumn = info.Table.Columns[info.KeyColumns[0]].Name;
            SpoPredicate existingRow = new SpoComparisonPredicate(keyColumn, SpoComparisonOperator.Equal, rowKey);
            if (stored.CompanyColumn is { } companyColumn && company is { } id)
                existingRow = new SpoAndPredicate(existingRow, new SpoComparisonPredicate(companyColumn, SpoComparisonOperator.Equal, id));
            if (info.Table.TypeFilter is { } type)
                existingRow = new SpoAndPredicate(existingRow, type);
            var where = rowScope.Where(info.Table, existingRow, filtered: false);
            var query = new SpoQuery(stored, where, [], null, 1, [info.Table.Columns[firstColumn].Name]);
            var rows = async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);
            if (rows.Count == 0)
                return null;
            firstKey = rows[0][0];
        }
        return await ResolveSubjectAsync(async, model, rowScope, connection, info, rowKey, path, firstKey, ct).ConfigureAwait(false);
    }

    private static async ValueTask<(Guid RootId, string KeyText, string EntityName)?> ResolveSubjectAsync(
        bool async,
        SpoModel model,
        RowScope rowScope,
        ISpoConnection connection,
        EntityInfo startInfo,
        object startKey,
        IReadOnlyList<int> path,
        object? firstKey,
        CancellationToken ct)
    {
        if (path.Count == 0)
        {
            var root = startInfo.Metadata.Hierarchy?.RootId ?? startInfo.Metadata.Id;
            var rootName = model.FindEntity(root.Value)?.Metadata.ClrName ?? startInfo.Metadata.ClrName;
            return (root.Value, BoundData.RowKeyText(startKey), rootName);
        }

        if (firstKey is not { } currentKey)
            return null;

        var currentInfo = NextHop(model, startInfo, path[0]);
        if (currentInfo is null)
            return null;

        for (var hop = 1; hop < path.Count; hop++)
        {
            var nextFkColIdx = currentInfo.FindColumnByNumber(path[hop]);
            if (nextFkColIdx < 0 || currentInfo.KeyColumns.Count != 1)
                return null;
            var stored = RowScope.StoredOf(currentInfo.Table);
            var keyCol = currentInfo.Table.Columns[currentInfo.KeyColumns[0]].Name;
            var fkCol = currentInfo.Table.Columns[nextFkColIdx].Name;
            var where = rowScope.Where(currentInfo.Table, new SpoComparisonPredicate(keyCol, SpoComparisonOperator.Equal, currentKey), filtered: false);
            var q = new SpoQuery(stored, where, [], null, 1) { Columns = [fkCol] };
            var rows = async
                ? await connection.QueryAsync(q, ct).ConfigureAwait(false)
                : connection.Query(q);
            if (rows.Count == 0 || rows[0][0] is not { } nextKey)
                return null;
            currentKey = nextKey;
            currentInfo = NextHop(model, currentInfo, path[hop]);
            if (currentInfo is null)
                return null;
        }

        var finalRoot = currentInfo.Metadata.Hierarchy?.RootId ?? currentInfo.Metadata.Id;
        var finalName = model.FindEntity(finalRoot.Value)?.Metadata.ClrName ?? currentInfo.Metadata.ClrName;
        return (finalRoot.Value, BoundData.RowKeyText(currentKey), finalName);
    }

    private static async ValueTask<List<SpoExpiredSubject>> FindSubjectsWithNothingLeftAsync(
        bool async,
        SpoModel model,
        RowScope rowScope,
        ISpoConnection connection,
        HashSet<(Guid EntityId, string SubjectKey)> erasedSet,
        CancellationToken ct)
    {
        var result = new List<SpoExpiredSubject>();
        foreach (var meta in model.Entities)
        {
            if (!meta.IsDataSubject || (meta.Hierarchy is { } h && h.RootId != meta.Id))
                continue;
            var info = model.FindEntity(meta.ClrName);
            if (info is null || info.IsNonPersistent || info.KeyColumns.Count != 1)
                continue;

            var ownPersonal = info.Protected.Where(static c => c.Protection.IsPersonalData).ToList();
            var ownPersonalFiles = info.ProtectedFiles is { Count: > 0 }
                ? info.ProtectedFiles.Values.Where(static f => f.Protection.IsPersonalData).ToList()
                : [];
            var childPaths = model.SubjectPaths.MembershipOf(meta.Id);
            if (ownPersonal.Count == 0 && ownPersonalFiles.Count == 0 && childPaths.Count == 0)
                continue;

            var stored = RowScope.StoredOf(info.Table);
            var keyCol = info.Table.Columns[info.KeyColumns[0]].Name;
            var companyCol = stored.CompanyColumn;

            // Find subject rows whose own personal columns and personal file references are all NULL.
            SpoPredicate? allOwnNull = null;
            foreach (var col in ownPersonal)
            {
                var isNull = new SpoNullCheckPredicate(col.Field.Column, IsNull: true);
                allOwnNull = allOwnNull is null ? isNull : new SpoAndPredicate(allOwnNull, isNull);
            }
            foreach (var file in ownPersonalFiles)
            {
                if (info.FindColumnByNumber(file.Association.ForeignKeyFieldNumbers[0]) is var colIdx and >= 0)
                {
                    var isNull = new SpoNullCheckPredicate(info.Table.Columns[colIdx].Name, IsNull: true);
                    allOwnNull = allOwnNull is null ? isNull : new SpoAndPredicate(allOwnNull, isNull);
                }
            }
            if (info.Table.TypeFilter is { } tf)
                allOwnNull = allOwnNull is null ? tf : new SpoAndPredicate(tf, allOwnNull);

            var where = rowScope.Where(info.Table, allOwnNull, filtered: false);
            IReadOnlyList<string> cols = companyCol is not null ? [keyCol, companyCol] : [keyCol];
            var q = new SpoQuery(stored, where, [], null, null) { Columns = cols };
            var rows = async
                ? await connection.QueryAsync(q, ct).ConfigureAwait(false)
                : connection.Query(q);

            foreach (var row in rows)
            {
                var keyVal = row[0]!;
                var keyText = BoundData.RowKeyText(keyVal);
                if (erasedSet.Contains((meta.Id.Value, keyText)))
                    continue;

                // Verify no child table along full membership paths still holds a non-null personal field or personal file for this subject.
                var hasChildPersonal = false;
                foreach (var entry in childPaths)
                {
                    SpoPredicate? anyNonNull = null;
                    for (var i = 0; i < entry.Columns.Count; i++)
                    {
                        var pred = new SpoNullCheckPredicate(entry.Columns[i].Field.Column, IsNull: false);
                        anyNonNull = anyNonNull is null ? pred : new SpoOrPredicate(anyNonNull, pred);
                    }
                    for (var i = 0; i < entry.Files.Count; i++)
                    {
                        if (entry.Holder.FindColumnByNumber(entry.Files[i].Association.ForeignKeyFieldNumbers[0]) is var colIdx and >= 0)
                        {
                            var pred = new SpoNullCheckPredicate(entry.Holder.Table.Columns[colIdx].Name, IsNull: false);
                            anyNonNull = anyNonNull is null ? pred : new SpoOrPredicate(anyNonNull, pred);
                        }
                    }
                    if (anyNonNull is null)
                        continue;
                    var pathPred = BuildSingleSubjectPathPredicate(model, rowScope, entry.Holder, entry.Path, 0, keyVal);
                    SpoPredicate combined = new SpoAndPredicate(pathPred, anyNonNull);
                    if (entry.Holder.Table.TypeFilter is { } childTf)
                        combined = new SpoAndPredicate(childTf, combined);
                    var childWhere = rowScope.Where(entry.Holder.Table, combined, filtered: false);
                    var childQuery = new SpoQuery(RowScope.StoredOf(entry.Holder.Table), childWhere, [], null, null);
                    var exists = async
                        ? await connection.AnyAsync(childQuery, ct).ConfigureAwait(false)
                        : connection.Any(childQuery);
                    if (exists)
                    {
                        hasChildPersonal = true;
                        break;
                    }
                }

                if (!hasChildPersonal)
                {
                    Guid? comp = companyCol is not null && row[1] is Guid g ? g : null;
                    result.Add(new SpoExpiredSubject(meta.ClrName, keyText, comp));
                }
            }
        }
        return result;
    }

    private static SpoPredicate BuildSingleSubjectPathPredicate(
        SpoModel model,
        RowScope rowScope,
        EntityInfo current,
        IReadOnlyList<int> path,
        int hop,
        object subjectKey)
    {
        var fkCol = current.Table.Columns[current.FindColumnByNumber(path[hop])].Name;
        if (hop == path.Count - 1)
            return new SpoComparisonPredicate(fkCol, SpoComparisonOperator.Equal, subjectKey);
        var next = NextHop(model, current, path[hop])!;
        var nextPred = BuildSingleSubjectPathPredicate(model, rowScope, next, path, hop + 1, subjectKey);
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
}
