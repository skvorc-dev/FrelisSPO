using System.Globalization;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Reads <c>spo_audit</c>, <c>spo_audit_value</c>, <c>spo_audit_read</c>, and <c>spo_audit_read_key</c> with permission,
/// tenant/company, read-gate, and field-access enforcement, plus audited decryption (D-92, card P1.F15.10).
/// </summary>
internal static class AuditReader
{
    private static readonly Guid AuditLogEntityId = new("00000000-0000-0000-0000-00000000a0d1");

    internal static async ValueTask EnsurePermissionAsync(
        bool async,
        SpoModel model,
        ISpoExecutionContext? context,
        bool isSystem,
        SpoAuditPermission permission,
        string operationName,
        CancellationToken cancellationToken)
    {
        if (isSystem)
            return;
        if (model.AuditAccess is { } access && context is not null)
        {
            var allowed = async
                ? await access.IsAllowedAsync(context, permission, cancellationToken).ConfigureAwait(false)
                : access.IsAllowedAsync(context, permission, cancellationToken).GetAwaiter().GetResult();
            if (allowed)
                return;
        }
        throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied(operationName));
    }

    internal static async ValueTask<bool> HasPermissionAsync(
        bool async,
        SpoModel model,
        ISpoExecutionContext? context,
        bool isSystem,
        SpoAuditPermission permission,
        CancellationToken cancellationToken)
    {
        if (isSystem)
            return true;
        if (model.AuditAccess is { } access && context is not null)
        {
            return async
                ? await access.IsAllowedAsync(context, permission, cancellationToken).ConfigureAwait(false)
                : access.IsAllowedAsync(context, permission, cancellationToken).GetAwaiter().GetResult();
        }
        return false;
    }

    internal static void EnsureSystem(bool isSystem, string operationName)
    {
        if (!isSystem)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied(operationName));
    }

    internal static void EnsureAuditEnabled(SpoModel model)
    {
        if (model.AuditTable is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditNotEnabled, CoreMessages.AuditNotEnabled());
    }

    internal static void EnsureReadAuditEnabled(SpoModel model)
    {
        if (model.AuditReadTable is null || model.AuditReadKeyTable is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditNotEnabled, CoreMessages.AuditNotEnabled());
    }

    // An audit entry holds no row a rule could be evaluated on, so any read restriction of the class (constant false or a row predicate)
    // hides all of its entries from a non-system reader. A filter every row matches (SpoFilter.True) restricts nothing.
    internal static bool IsEntityDeniedByReadGate(SpoModel model, EntityMetadata metadata, ISpoExecutionContext? context, bool isSystem)
    {
        if (isSystem || model.QueryFilters.Count == 0)
            return false;
        var ctx = context ?? SpoExecutionContext.Empty;
        for (var i = 0; i < model.QueryFilters.Count; i++)
        {
            if (model.QueryFilters[i].FilterFor(metadata, SpoOperation.Read, ctx) is { Root: not SpoFilterConstant { Value: true } })
                return true;
        }
        return false;
    }

    /// <summary>
    /// The one rule of what a reader sees of the audit entries, as SQL, so that a page (skip and take) and a count agree and a short page or a
    /// count cannot reveal a hidden entry; null when nothing is hidden. It leaves out the entries of every class
    /// <see cref="IsEntityDeniedByReadGate"/> hides, every link with either end read-restricted, and every raw write that names a table
    /// of such a class (a raw write entry names several tables under the first audited class, so a reader who may not read one of them does not learn it was named). A raw write whose table list lost its
    /// end (cut by the limit of the reason) cannot prove which tables it named: it counts for every table.
    /// </summary>
    internal static SpoPredicate? VisibleEntries(SpoModel model, ISpoExecutionContext? context, bool isSystem)
    {
        if (isSystem || model.QueryFilters.Count == 0)
            return null;
        var denied = model.Entities.Where(e => IsEntityDeniedByReadGate(model, e, context, isSystem)).ToList();
        if (denied.Count == 0)
            return null;

        // An entry about no object (entity_id NULL) is no class's: kept (a negated IN alone is unknown for NULL).
        SpoPredicate visible = new SpoOrPredicate(
            new SpoNullCheckPredicate(AuditTables.EntityId, true),
            new SpoNotPredicate(new SpoKeyInPredicate([AuditTables.EntityId], denied.Select(static e => (IReadOnlyList<object>)[e.Id.Value]).ToList())));

        // A link identifies two classes. Carry read restrictions down to the concrete descendants, whose reads inherit them,
        // and up to association-declared ancestors: an unloaded end has no concrete type in the audit row.
        var linkRestricted = denied.Select(e => e.Id.Value).ToHashSet();
        foreach (var entity in denied)
        {
            if (model.FindEntity(entity.Id.Value) is not { Levels: not null } info)
                continue;
            foreach (var below in model.ClassesOf(info))
                linkRestricted.Add(below.Metadata.Id.Value);
            foreach (var above in model.AncestorsOf(info))
                linkRestricted.Add(above.Metadata.Id.Value);
        }
        var linkIds = linkRestricted.Order().Select(id => (IReadOnlyList<object>)[id]).ToArray();
        var linkKind = new SpoOrPredicate(
            new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.LinkAdded),
            new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.LinkRemoved));
        var restrictedEnd = new SpoOrPredicate(
            new SpoKeyInPredicate([AuditTables.EntityId], linkIds),
            new SpoKeyInPredicate([AuditTables.RelatedEntityId], linkIds));
        visible = new SpoAndPredicate(visible, new SpoNotPredicate(new SpoAndPredicate(linkKind, restrictedEnd)));

        var tables = denied.Select(e => model.FindEntity(e.Id.Value)?.Table.Name).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (tables.Count == 0)
            return visible;

        var namesDeniedTable = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.RawWrite),
            new SpoListHeaderPredicate(AuditTables.Reason, AuditEntryBuilder.RawWriteTablesPrefix, AuditEntryBuilder.RawWriteTablesEnd, tables));
        return new SpoAndPredicate(visible, new SpoNotPredicate(namesDeniedTable));
    }

    internal static bool IsFieldDeniedByAccess(SpoModel model, EntityMetadata? metadata, int fieldNumber, ISpoExecutionContext? context, bool isSystem)
    {
        if (isSystem || metadata is null || model.FieldAccess.Count == 0)
            return false;
        PropertyMetadata? property = null;
        for (var i = 0; i < metadata.Properties.Count; i++)
        {
            if (metadata.Properties[i].Number == fieldNumber)
            {
                property = metadata.Properties[i];
                break;
            }
        }
        if (property is null)
            return false;
        var ctx = context ?? SpoExecutionContext.Empty;
        for (var i = 0; i < model.FieldAccess.Count; i++)
        {
            if (model.FieldAccess[i].Grant(metadata, property, SpoOperation.Read, ctx) == SpoFieldGrant.Denied)
                return true;
        }
        return false;
    }

    internal static SpoPredicate? BuildScopePredicate(
        SpoModel model,
        Guid tenantId,
        ISpoExecutionContext? context,
        bool isSystem,
        bool hasCompanyColumn,
        bool readAudit = false)
    {
        SpoPredicate? pred = null;
        if (model.TenantMode)
            pred = new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId);

        if (hasCompanyColumn && model.CompanyMode && !isSystem)
        {
            // A legacy NULL company cannot be treated as shared when the audited class requires a company for every row.
            // A keyless change entry (such as a raw-write table marker) is intentionally company-independent.
            SpoPredicate shared = new SpoNullCheckPredicate(AuditTables.CompanyId, IsNull: true);
            var owned = model.Entities.Where(e => model.FindEntity(e.Id.Value)?.Table.CompanyColumn is not null)
                .Select(e => (IReadOnlyList<object>)[e.Id.Value]).ToList();
            if (owned.Count > 0)
            {
                SpoPredicate sharedEntity = new SpoOrPredicate(
                    new SpoNullCheckPredicate(AuditTables.EntityId, IsNull: true),
                    new SpoNotPredicate(new SpoKeyInPredicate([AuditTables.EntityId], owned)));
                if (!readAudit)
                    sharedEntity = new SpoOrPredicate(new SpoNullCheckPredicate(AuditTables.EntityKey, IsNull: true), sharedEntity);
                shared = new SpoAndPredicate(shared, sharedEntity);
            }
            var activeCompanies = context?.ActiveCompanyIds;
            var companyPred = activeCompanies is { Count: > 0 }
                ? new SpoOrPredicate(shared, new SpoKeyInPredicate([AuditTables.CompanyId], [.. activeCompanies.Select(c => (IReadOnlyList<object>)[c])]))
                : shared;
            pred = pred is null ? companyPred : new SpoAndPredicate(pred, companyPred);
        }

        return pred;
    }

    internal static async ValueTask<IReadOnlyList<SpoAuditEntry>> ForObjectAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ISpoExecutionContext? context,
        string? systemReason,
        bool isSystem,
        Guid tenantId,
        EntityInfo info,
        string entityKey,
        bool includeAggregated,
        CancellationToken cancellationToken)
    {
        EnsureAuditEnabled(model);
        await EnsurePermissionAsync(async, model, context, isSystem, SpoAuditPermission.Read, "ForObject", cancellationToken).ConfigureAwait(false);

        if (IsEntityDeniedByReadGate(model, info.Metadata, context, isSystem))
            return [];

        var entityId = info.Metadata.Id.Value;
        SpoPredicate targetPred = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, entityId),
            new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, entityKey));
        if (includeAggregated)
        {
            var relatedPred = new SpoAndPredicate(
                new SpoComparisonPredicate(AuditTables.RelatedEntityId, SpoComparisonOperator.Equal, entityId),
                new SpoComparisonPredicate(AuditTables.RelatedEntityKey, SpoComparisonOperator.Equal, entityKey));
            targetPred = new SpoOrPredicate(targetPred, relatedPred);
        }

        var scope = BuildScopePredicate(model, tenantId, context, isSystem, hasCompanyColumn: true);
        var fullPred = scope is null ? targetPred : new SpoAndPredicate(scope, targetPred);

        var entries = await ReadEntriesAsync(
            async, model, connection, context, isSystem, tenantId, fullPred,
            [new SpoOrdering(AuditTables.OccurredAt, true), new SpoOrdering(AuditTables.Id, true)],
            null, null, includeValues: true, cancellationToken).ConfigureAwait(false);

        await RecordAuditSelfReadAsync(async, model, connection, activeTransaction, context, systemReason,
            $"audit-read: ForObject({info.Metadata.ClrName})", entries.Count, cancellationToken).ConfigureAwait(false);

        return entries;
    }

    internal static async ValueTask<IReadOnlyList<SpoAuditEntry>> ReadEntriesAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        bool isSystem,
        Guid tenantId,
        SpoPredicate? predicate,
        IReadOnlyList<SpoOrdering> orderings,
        int? skip,
        int? take,
        bool includeValues,
        CancellationToken cancellationToken,
        bool ignoreReadGate = false)
    {
        var auditTable = model.AuditTable!;
        var valueTable = model.AuditValueTable!;
        // ignoreReadGate: the history barrier of a raw write (see AuditReconstructor); the caller never hands such entries on.
        // The visibility rule is part of the WHERE clause, so skip and take count only entries the reader sees.
        if (!ignoreReadGate && VisibleEntries(model, context, isSystem) is { } visible)
            predicate = predicate is null ? visible : new SpoAndPredicate(predicate, visible);
        var query = new SpoQuery(auditTable, predicate, orderings, skip, take);
        var rows = async
            ? await connection.QueryAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Query(query);

        if (rows.Count == 0)
            return [];

        var entityById = BuildEntityByIdMap(model);
        var results = new List<SpoAuditEntry>(rows.Count);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var entryEntityId = row[AuditSealer.ColumnIndexOf(auditTable, AuditTables.EntityId)] as Guid?;
            EntityMetadata? entityMeta = entryEntityId.HasValue && entityById.TryGetValue(entryEntityId.Value, out var m) ? m : null;

            var entryId = (Guid)row[AuditSealer.ColumnIndexOf(auditTable, AuditTables.Id)]!;
            IReadOnlyList<SpoAuditValue> values = [];
            if (includeValues)
            {
                SpoPredicate valPred = new SpoComparisonPredicate(AuditTables.AuditId, SpoComparisonOperator.Equal, entryId);
                if (model.TenantMode)
                    valPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), valPred);

                var valRows = async
                    ? await connection.QueryAsync(new SpoQuery(valueTable, valPred, [new SpoOrdering(AuditTables.FieldNumber, false)], null, null), cancellationToken).ConfigureAwait(false)
                    : connection.Query(new SpoQuery(valueTable, valPred, [new SpoOrdering(AuditTables.FieldNumber, false)], null, null));

                if (valRows.Count > 0)
                {
                    var list = new List<SpoAuditValue>(valRows.Count);
                    for (var v = 0; v < valRows.Count; v++)
                        list.Add(ReadAuditValue(model, valueTable, valRows[v], entityMeta, context, isSystem));
                    values = list;
                }
            }

            results.Add(ReadAuditEntry(auditTable, model.TenantMode, model.CompanyMode, row, values,
                redactCompanyRawWrite: model.CompanyMode && !isSystem && !ignoreReadGate));
        }

        return results;
    }

    /// <summary>
    /// How many of the entries <paramref name="predicate"/> selects the reader may see: one <c>COUNT</c> with the rule the reads page with
    /// (<see cref="VisibleEntries"/>).
    /// </summary>
    internal static async ValueTask<long> VisibleCountAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        SpoPredicate? predicate,
        ISpoExecutionContext? context,
        bool isSystem,
        CancellationToken cancellationToken)
    {
        if (VisibleEntries(model, context, isSystem) is { } visible)
            predicate = predicate is null ? visible : new SpoAndPredicate(predicate, visible);
        var query = new SpoQuery(model.AuditTable!, predicate, [], null, null);
        return async
            ? await connection.CountAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Count(query);
    }

    internal static async ValueTask<IReadOnlyList<SpoAuditReadEntry>> ReadsOfAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ISpoExecutionContext? context,
        string? systemReason,
        bool isSystem,
        Guid tenantId,
        EntityInfo info,
        string entityKey,
        CancellationToken cancellationToken)
    {
        EnsureReadAuditEnabled(model);
        await EnsurePermissionAsync(async, model, context, isSystem, SpoAuditPermission.Read, "ReadsOf", cancellationToken).ConfigureAwait(false);

        if (IsEntityDeniedByReadGate(model, info.Metadata, context, isSystem))
            return [];

        var readKeyTable = model.AuditReadKeyTable!;
        var readTable = model.AuditReadTable!;
        var entityId = info.Metadata.Id.Value;

        // Uses the (tenant_id, entity_id, entity_key, occurred_at) index on spo_audit_read_key.
        SpoPredicate keyPred = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, entityId),
            new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, entityKey));
        if (model.TenantMode)
            keyPred = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), keyPred);

        var keyRows = async
            ? await connection.QueryAsync(new SpoQuery(readKeyTable, keyPred, [new SpoOrdering(AuditTables.OccurredAt, true)], null, null), cancellationToken).ConfigureAwait(false)
            : connection.Query(new SpoQuery(readKeyTable, keyPred, [new SpoOrdering(AuditTables.OccurredAt, true)], null, null));

        if (keyRows.Count == 0)
        {
            await RecordAuditSelfReadAsync(async, model, connection, activeTransaction, context, systemReason,
                $"audit-read: ReadsOf({info.Metadata.ClrName})", 0, cancellationToken).ConfigureAwait(false);
            return [];
        }

        var readIdIdx = AuditSealer.ColumnIndexOf(readKeyTable, AuditTables.ReadId);
        var readIds = new List<object>(keyRows.Count);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < keyRows.Count; i++)
        {
            var rid = (Guid)keyRows[i][readIdIdx]!;
            if (seen.Add(rid))
                readIds.Add(rid);
        }

        SpoPredicate readPred = new SpoComparisonPredicate(AuditTables.Id, SpoComparisonOperator.Equal, readIds[0]);
        for (var i = 1; i < readIds.Count; i++)
            readPred = new SpoOrPredicate(readPred, new SpoComparisonPredicate(AuditTables.Id, SpoComparisonOperator.Equal, readIds[i]));
        var scope = BuildScopePredicate(model, tenantId, context, isSystem, hasCompanyColumn: true, readAudit: true);
        if (scope is not null)
            readPred = new SpoAndPredicate(scope, readPred);

        var readRows = async
            ? await connection.QueryAsync(new SpoQuery(readTable, readPred, [new SpoOrdering(AuditTables.OccurredAt, true)], null, null), cancellationToken).ConfigureAwait(false)
            : connection.Query(new SpoQuery(readTable, readPred, [new SpoOrdering(AuditTables.OccurredAt, true)], null, null));

        var result = new List<SpoAuditReadEntry>(readRows.Count);
        for (var i = 0; i < readRows.Count; i++)
            result.Add(ReadAuditReadEntry(readTable, model.CompanyMode, readRows[i]));

        await RecordAuditSelfReadAsync(async, model, connection, activeTransaction, context, systemReason,
            $"audit-read: ReadsOf({info.Metadata.ClrName})", result.Count, cancellationToken).ConfigureAwait(false);

        return result;
    }

    internal static async ValueTask<IReadOnlyList<SpoAuditEntry>> DecryptAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        bool isSystem,
        Guid tenantId,
        IEnumerable<SpoAuditEntry> entries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        EnsureAuditEnabled(model);
        await EnsurePermissionAsync(async, model, context, isSystem, SpoAuditPermission.Decrypt, "Decrypt", cancellationToken).ConfigureAwait(false);

        var entityById = BuildEntityByIdMap(model);
        var decrypted = new List<SpoAuditEntry>();
        var decryptedEntryIds = new List<Guid>();

        foreach (var entry in entries)
        {
            if (entry is null)
                continue;
            // Tenant isolation: never decrypt entries belonging to another tenant.
            if (model.TenantMode && entry.TenantId != tenantId)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied("Decrypt"));

            var entityMeta = entry.EntityId.HasValue && entityById.TryGetValue(entry.EntityId.Value, out var m) ? m : null;
            var newValues = new List<SpoAuditValue>(entry.Values.Count);
            var anyEntryDecrypted = false;

            for (var i = 0; i < entry.Values.Count; i++)
            {
                var val = entry.Values[i];
                if (val.IsFieldDenied || IsFieldDeniedByAccess(model, entityMeta, val.FieldNumber, context, isSystem))
                {
                    newValues.Add(val);
                    continue;
                }

                if (val.Treatment is not (SpoAuditTreatment.Personal or SpoAuditTreatment.Confidential or SpoAuditTreatment.Mask))
                {
                    newValues.Add(val);
                    continue;
                }

                var (decOld, decNew, isErased) = await DecryptValuePairAsync(
                    async, model, connection, tenantId, entry, val, cancellationToken).ConfigureAwait(false);
                anyEntryDecrypted = true;
                newValues.Add(new SpoAuditValue(
                    val.FieldNumber,
                    val.FieldName,
                    val.Treatment,
                    isErased ? "[erased]" : decOld,
                    isErased ? "[erased]" : decNew,
                    val.OldHint,
                    val.NewHint,
                    val.KeyId,
                    isDecrypted: !isErased,
                    isErased: isErased,
                    isFieldDenied: false,
                    val.StoredOldValue,
                    val.StoredNewValue));
            }

            if (anyEntryDecrypted)
                decryptedEntryIds.Add(entry.Id);

            decrypted.Add(new SpoAuditEntry(
                entry.TenantId, entry.Id, entry.CompanyId, entry.Sequence, entry.OccurredAtUtc,
                entry.ActorId, entry.Actor, entry.OnBehalfId, entry.OnBehalf, entry.Kind,
                entry.EntityId, entry.EntityName, entry.EntityKey, entry.RowVersion,
                entry.RelatedEntityId, entry.RelatedEntityKey, entry.TransactionId,
                entry.CorrelationId, entry.CausationId, entry.Reason, entry.ClientInfo, newValues));
        }

        // Write ONE AuditDecrypt entry per Decrypt call listing the decrypted entry IDs (D-92, card P1.F15.10).
        var idsSummary = decryptedEntryIds.Count == 0
            ? "entries=none"
            : "entries=" + string.Join(',', decryptedEntryIds.Select(static id => id.ToString("D")));
        await AuditWriter.WriteAdminEntryAsync(
            async, model, connection, null, context, systemReason,
            SpoAuditKind.AuditDecrypt, null, null, null, idsSummary, cancellationToken).ConfigureAwait(false);

        return decrypted;
    }

    internal static async ValueTask<(string? OldPlain, string? NewPlain, bool IsErased)> DecryptValuePairAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        SpoAuditEntry entry,
        SpoAuditValue val,
        CancellationToken cancellationToken)
    {
        if (val.StoredOldValue is null && val.StoredNewValue is null)
            return (null, null, false);

        if (val.KeyId is not { } keyId || entry.EntityId is not { } entityId || entry.EntityKey is null)
            return (val.OldValue, val.NewValue, false);

        var rowKeyObj = ParseKeyObjectForBoundData(model, entityId, entry.EntityKey);
        var bound = AuditValueProtector.BuildBoundData(
            tenantId,
            entry.CompanyId ?? Guid.Empty,
            new EntityId(entityId),
            val.FieldNumber,
            rowKeyObj);

        if (val.Treatment == SpoAuditTreatment.Mask && model.TenantKeys is null)
        {
            var fallback = model.GetFallbackAuditKey();
            if (fallback.Id != keyId)
                return (null, null, true);
            var oldP = val.StoredOldValue is null ? null : AuditValueProtector.DecryptText(val.StoredOldValue, keyId, fallback.Key, bound);
            var newP = val.StoredNewValue is null ? null : AuditValueProtector.DecryptText(val.StoredNewValue, keyId, fallback.Key, bound);
            return (oldP, newP, false);
        }

        if (model.TenantKeys is not { } keyChain)
            return (null, null, true);

        try
        {
            using var unwrapped = await keyChain.GetKeyAsync(async, connection, tenantId, keyId, cancellationToken).ConfigureAwait(false);
            if (unwrapped.IsDestroyed)
                return (null, null, true);

            if (val.Treatment == SpoAuditTreatment.Mask)
            {
                var auditKey = AuditValueProtector.DeriveAuditKey(unwrapped.Key);
                try
                {
                    var oldP = val.StoredOldValue is null ? null : AuditValueProtector.DecryptText(val.StoredOldValue, keyId, auditKey, bound);
                    var newP = val.StoredNewValue is null ? null : AuditValueProtector.DecryptText(val.StoredNewValue, keyId, auditKey, bound);
                    return (oldP, newP, false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(auditKey);
                }
            }
            else
            {
                var oldP = val.StoredOldValue is null ? null : AuditValueProtector.DecryptText(val.StoredOldValue, keyId, unwrapped.Key, bound);
                var newP = val.StoredNewValue is null ? null : AuditValueProtector.DecryptText(val.StoredNewValue, keyId, unwrapped.Key, bound);
                return (oldP, newP, false);
            }
        }
        catch (SpoKeyUnknownException)
        {
            return (null, null, true);
        }
    }

    internal static object ParseKeyObjectForBoundData(SpoModel model, Guid entityId, string entityKeyText)
    {
        if (model.FindEntity(entityId) is { } info && info.ColumnProperties.Count > 0)
        {
            for (var c = 0; c < info.ColumnProperties.Count; c++)
            {
                if (info.IsKeyColumn(c) && info.ColumnProperties[c] is { } keyProp
                    && AuditValueFormatter.TryParsePlain(entityKeyText, keyProp.ClrType, out var parsed)
                    && parsed is not null)
                    return parsed;
            }
        }
        return Guid.TryParse(entityKeyText, out var g) ? g : entityKeyText;
    }

    internal static ValueTask RecordAuditSelfReadAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ISpoExecutionContext? context,
        string? systemReason,
        string filterText,
        int rowCount,
        CancellationToken cancellationToken)
    {
        if (model.AuditReadTable is null)
            return ValueTask.CompletedTask;
        return ReadAuditRecorder.RecordAsync(
            async, model, connection, activeTransaction, model.ReadAuditChannel,
            context, systemReason, AuditLogEntityId, AuditTables.AuditName,
            filterText, rowCount, null, cancellationToken);
    }

    private static Dictionary<Guid, EntityMetadata> BuildEntityByIdMap(SpoModel model)
    {
        var map = new Dictionary<Guid, EntityMetadata>(model.Entities.Count);
        foreach (var e in model.Entities)
            map[e.Id.Value] = e;
        return map;
    }

    private static SpoAuditValue ReadAuditValue(
        SpoModel model,
        SchemaTable table,
        IReadOnlyList<object?> row,
        EntityMetadata? entityMeta,
        ISpoExecutionContext? context,
        bool isSystem)
    {
        var fieldNumber = Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.FieldNumber)]!, CultureInfo.InvariantCulture);
        var fieldName = (string)row[AuditSealer.ColumnIndexOf(table, AuditTables.FieldName)]!;
        var treatment = (SpoAuditTreatment)Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.Treatment)]!, CultureInfo.InvariantCulture);
        var storedOld = row[AuditSealer.ColumnIndexOf(table, AuditTables.OldValue)] as string;
        var storedNew = row[AuditSealer.ColumnIndexOf(table, AuditTables.NewValue)] as string;
        var oldHint = row[AuditSealer.ColumnIndexOf(table, AuditTables.OldHint)] as string;
        var newHint = row[AuditSealer.ColumnIndexOf(table, AuditTables.NewHint)] as string;
        var keyId = row[AuditSealer.ColumnIndexOf(table, AuditTables.KeyId)] as Guid?;

        if (IsFieldDeniedByAccess(model, entityMeta, fieldNumber, context, isSystem))
        {
            return new SpoAuditValue(
                fieldNumber, fieldName, treatment,
                storedOld is null ? null : "[denied]",
                storedNew is null ? null : "[denied]",
                null, null, null,
                isDecrypted: false, isErased: false, isFieldDenied: true,
                storedOldValue: null, storedNewValue: null);
        }

        var shownOld = AuditValueFormatter.FormatShown(treatment, storedOld, oldHint);
        var shownNew = AuditValueFormatter.FormatShown(treatment, storedNew, newHint);
        return new SpoAuditValue(
            fieldNumber, fieldName, treatment,
            shownOld, shownNew, oldHint, newHint, keyId,
            isDecrypted: false, isErased: false, isFieldDenied: false,
            storedOldValue: storedOld, storedNewValue: storedNew);
    }

    private static SpoAuditEntry ReadAuditEntry(
        SchemaTable table,
        bool tenantMode,
        bool companyMode,
        IReadOnlyList<object?> row,
        IReadOnlyList<SpoAuditValue> values,
        bool redactCompanyRawWrite)
    {
        var tenantId = tenantMode ? (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.TenantId)]! : Guid.Empty;
        var id = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.Id)]!;
        var companyId = companyMode ? row[AuditSealer.ColumnIndexOf(table, AuditTables.CompanyId)] as Guid? : null;
        var seqObj = row[AuditSealer.ColumnIndexOf(table, AuditTables.Seq)];
        long? seq = seqObj is null ? null : Convert.ToInt64(seqObj, CultureInfo.InvariantCulture);
        var occurredAt = (DateTime)row[AuditSealer.ColumnIndexOf(table, AuditTables.OccurredAt)]!;
        if (occurredAt.Kind != DateTimeKind.Utc)
            occurredAt = DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc);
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
        var transactionId = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.TransactionId)]!;
        var correlationId = row[AuditSealer.ColumnIndexOf(table, AuditTables.CorrelationId)] as string;
        var causationId = row[AuditSealer.ColumnIndexOf(table, AuditTables.CausationId)] as string;
        var reason = row[AuditSealer.ColumnIndexOf(table, AuditTables.Reason)] as string;
        var clientInfo = row[AuditSealer.ColumnIndexOf(table, AuditTables.ClientInfo)] as string;

        // The raw statement may have touched other companies. Public company readers see the marker and hash only;
        // the reconstruction barrier and system audit reader still use the full, sealed entry.
        if (redactCompanyRawWrite && kind == SpoAuditKind.RawWrite)
            return new SpoAuditEntry(tenantId, id, companyId, null, occurredAt, actorId, actor, null, null,
                kind, entityId, entityName, null, null, null, null, Guid.Empty, null, null,
                AuditEntryBuilder.RawWritePublicReason(reason), null, []);

        return new SpoAuditEntry(
            tenantId, id, companyId, seq, occurredAt, actorId, actor, onBehalfId, onBehalf,
            kind, entityId, entityName, entityKey, rowVersion, relatedEntityId, relatedEntityKey,
            transactionId, correlationId, causationId, reason, clientInfo, values);
    }

    internal static SpoAuditReadEntry ReadAuditReadEntry(SchemaTable table, bool companyMode, IReadOnlyList<object?> row)
    {
        var id = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.Id)]!;
        var companyId = companyMode ? row[AuditSealer.ColumnIndexOf(table, AuditTables.CompanyId)] as Guid? : null;
        var occurredAt = (DateTime)row[AuditSealer.ColumnIndexOf(table, AuditTables.OccurredAt)]!;
        if (occurredAt.Kind != DateTimeKind.Utc)
            occurredAt = DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc);
        var actorId = row[AuditSealer.ColumnIndexOf(table, AuditTables.ActorId)] as Guid?;
        var actor = (string)row[AuditSealer.ColumnIndexOf(table, AuditTables.Actor)]!;
        var entityId = (Guid)row[AuditSealer.ColumnIndexOf(table, AuditTables.EntityId)]!;
        var entityName = (string)row[AuditSealer.ColumnIndexOf(table, AuditTables.EntityName)]!;
        var filterText = row[AuditSealer.ColumnIndexOf(table, AuditTables.FilterText)] as string;
        var rowCount = Convert.ToInt32(row[AuditSealer.ColumnIndexOf(table, AuditTables.RowCount)]!, CultureInfo.InvariantCulture);
        var truncated = Convert.ToBoolean(row[AuditSealer.ColumnIndexOf(table, AuditTables.Truncated)]!, CultureInfo.InvariantCulture);
        var correlationId = row[AuditSealer.ColumnIndexOf(table, AuditTables.CorrelationId)] as string;
        var clientInfo = row[AuditSealer.ColumnIndexOf(table, AuditTables.ClientInfo)] as string;

        return new SpoAuditReadEntry(id, companyId, occurredAt, actorId, actor, entityId, entityName, filterText, rowCount, truncated, correlationId, clientInfo);
    }
}
