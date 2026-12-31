using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Reconstructs historical entity state (<see cref="ISpoAudit.GetStateAt{T}"/>) and reverts single-object updates
/// (<see cref="ISpoAudit.Revert{T}"/>) (D-92, D-93, card P1.F15.11).
/// </summary>
internal static class AuditReconstructor
{
    internal sealed class PendingRevert(Guid transactionId, Dictionary<int, object?> values)
    {
        public Guid TransactionId { get; } = transactionId;

        /// <summary>The values the revert set, by field number.</summary>
        public Dictionary<int, object?> Values { get; } = values;
    }

    // Stored externally in a ConditionalWeakTable so SpoObjectSpace adds zero instance fields.
    private static readonly ConditionalWeakTable<SPOLiteObject, PendingRevert> PendingReverts = new();

    internal static void MarkPendingRevert(SPOLiteObject entity, Guid transactionId, Dictionary<int, object?> values) =>
        PendingReverts.AddOrUpdate(entity, new PendingRevert(transactionId, values));

    // A save is the revert only while it still writes a value the revert set. A reload, or a value set back by hand, leaves none.
    internal static PendingRevert? PendingRevertFor(EntityInfo info, SPOLiteObject entity)
    {
        if (PendingReverts.TryGetValue(entity, out var pending))
        {
            var slots = info.Slots(entity);
            for (var column = 0; column < slots.Length; column++)
            {
                if (slots[column] >= 0 && entity.SpoIsChanged(slots[column])
                    && info.PropertyAt(column) is var property && pending.Values.TryGetValue(property.Number, out var value)
                    && Equals(property.GetValue!(entity), value))
                    return pending;
            }
            PendingReverts.Remove(entity);
        }
        return null;
    }

    internal static void ConsumeWrittenReverts(List<(SPOLiteObject Entity, PendingRevert Revert)> written)
    {
        foreach (var (entity, revert) in written)
            if (PendingReverts.TryGetValue(entity, out var pending) && ReferenceEquals(pending, revert))
                PendingReverts.Remove(entity);
    }

    internal static void RestoreWrittenReverts(List<(SPOLiteObject Entity, PendingRevert Revert)> written)
    {
        for (var i = written.Count - 1; i >= 0; i--)
            PendingReverts.TryAdd(written[i].Entity, written[i].Revert);
    }

    internal static void ClearPendingRevert(SPOLiteObject entity) => PendingReverts.Remove(entity);

    internal static async ValueTask<SpoAuditSnapshot<T>?> GetStateAtAsync<T>(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        bool isSystem,
        Guid tenantId,
        EntityInfo info,
        SpoKeyValue key,
        string entityKeyText,
        DateTime atUtc,
        CancellationToken cancellationToken,
        SpoObjectSpace space) where T : SPOLiteObject
    {
        if (AuditReader.IsEntityDeniedByReadGate(space, info.Metadata))
            return null;

        var targetUtc = atUtc.Kind == DateTimeKind.Utc
            ? atUtc
            : DateTime.SpecifyKind(atUtc.ToUniversalTime(), DateTimeKind.Utc);

        await RefuseHiddenCompanyHistoryAsync(async, model, connection, context, isSystem, tenantId, info, entityKeyText,
            targetUtc, includeBoundary: false, "GetStateAt", cancellationToken).ConfigureAwait(false);
        await EnsureCompleteValueHistoryAsync(async, model, connection, info.Metadata, targetUtc, cancellationToken).ConfigureAwait(false);

        // A kept instance may contain pending edits or predate another ObjectSpace's commit. Start with the scoped stored row.
        var storedRow = await space.ReadAuditSnapshotRowAsync(async, info, key, cancellationToken).ConfigureAwait(false);
        if (storedRow is null)
            return null;

        // Load all entries for this object ordered oldest -> newest so we can check Create time and walk backwards.
        SpoPredicate pred = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, info.Metadata.Id.Value),
            new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, entityKeyText));
        var scope = AuditReader.BuildScopePredicate(model, tenantId, context, isSystem, hasCompanyColumn: true);
        if (scope is not null)
            pred = new SpoAndPredicate(scope, pred);

        var entries = await AuditReader.ReadEntriesAsync(
            async, model, connection, context, isSystem, tenantId, pred,
            [new SpoOrdering(AuditTables.OccurredAt, false), new SpoOrdering(AuditTables.Id, false)],
            null, null, includeValues: true, cancellationToken, space).ConfigureAwait(false);

        // If the object's Create entry is after atUtc, it did not exist yet.
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Kind == SpoAuditKind.Create && entries[i].OccurredAtUtc > targetUtc)
                return null;
        }

        var canDecrypt = await AuditReader.HasPermissionAsync(async, model, context, isSystem, SpoAuditPermission.Decrypt, cancellationToken).ConfigureAwait(false);

        // Map field numbers to current PropertyMetadata (so renamed fields still resolve).
        var propByNumber = new Dictionary<int, PropertyMetadata>();
        var statesByNumber = new Dictionary<int, SpoAuditFieldState>();

        for (var c = 0; c < info.ColumnProperties.Count; c++)
        {
            var prop = info.ColumnProperties[c];
            if (prop is null || prop.GetValue is null)
                continue;
            if (IsSkippedSystemColumn(info, c))
                continue;
            propByNumber[prop.Number] = prop;

            if (AuditReader.IsFieldDeniedByAccess(space, info.Metadata, prop.Number))
            {
                statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "denied");
            }
            else
            {
                var currentVal = EntityInfo.ToClrValue(prop, storedRow[c]);
                statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Known, currentVal);
            }
        }

        // A raw SQL write (card P1.F22.4) names tables, not rows, and records no value: it joins the walk as a step that leaves every field of
        // the class unknown. Entries older than it still tell what the fields were before them.
        var rawWrites = await RawWritesOfAsync(async, model, connection, context, isSystem, tenantId, info, targetUtc, null, cancellationToken, space).ConfigureAwait(false);
        if (rawWrites.Count > 0)
        {
            var merged = new List<SpoAuditEntry>(entries.Count + rawWrites.Count);
            merged.AddRange(entries);
            merged.AddRange(rawWrites);
            merged.Sort(static (a, b) => a.OccurredAtUtc != b.OccurredAtUtc ? a.OccurredAtUtc.CompareTo(b.OccurredAtUtc) : a.Id.CompareTo(b.Id));
            entries = merged;
        }

        // Walk backwards through all entries strictly after targetUtc.
        var decryptedEntryIds = new HashSet<Guid>();
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (entry.OccurredAtUtc <= targetUtc)
                break;

            if (entry.Kind == SpoAuditKind.RawWrite)
            {
                foreach (var prop in propByNumber.Values)
                    if (statesByNumber.TryGetValue(prop.Number, out var current) && !string.Equals(current.Reason, "denied", StringComparison.Ordinal))
                        statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "raw-write");
                continue;
            }
            if (entry.Kind == SpoAuditKind.BulkUpdate)
                MarkUnknownAfterBulkUpdate(info, entry, propByNumber, statesByNumber);

            for (var v = 0; v < entry.Values.Count; v++)
            {
                var val = entry.Values[v];
                if (!propByNumber.TryGetValue(val.FieldNumber, out var prop))
                    continue;
                if (val.IsFieldDenied || string.Equals(statesByNumber[val.FieldNumber].Reason, "denied", StringComparison.Ordinal))
                {
                    statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "denied");
                    continue;
                }

                // A bulk statement (card P1.F22.3) loaded no row, so the entry holds no old value to go back to.
                if (AuditEntryBuilder.IsBulk(entry.Kind))
                {
                    statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "bulk");
                    continue;
                }

                switch (val.Treatment)
                {
                    case SpoAuditTreatment.Exclude:
                        statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "excluded");
                        break;

                    case SpoAuditTreatment.Hash:
                        statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "hashed");
                        break;

                    case SpoAuditTreatment.SizeOnly:
                        statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "size-only");
                        break;

                    case SpoAuditTreatment.Plain:
                        if (AuditValueFormatter.TryParsePlain(val.StoredOldValue, prop.ClrType, out var parsed))
                            statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Known, parsed);
                        else
                            statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "unparseable");
                        break;

                    case SpoAuditTreatment.Personal:
                    case SpoAuditTreatment.Confidential:
                    case SpoAuditTreatment.Mask:
                        if (!canDecrypt)
                        {
                            statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "protected");
                        }
                        else
                        {
                            var (oldPlain, _, isErased, _) = await AuditReader.DecryptValuePairAsync(
                                async, model, connection, tenantId, entry, val, cancellationToken).ConfigureAwait(false);
                            decryptedEntryIds.Add(entry.Id);
                            if (isErased)
                                statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Erased, null, "erased");
                            else if (AuditValueFormatter.TryParsePlain(oldPlain, prop.ClrType, out var decParsed))
                                statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Known, decParsed);
                            else
                                statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "unparseable");
                        }
                        break;
                }
            }
        }

        // Write ONE AuditDecrypt entry if any protected/masked values were decrypted.
        if (decryptedEntryIds.Count > 0)
        {
            var idsSummary = "entries=" + string.Join(',', decryptedEntryIds.Select(static id => id.ToString("D")));
            await AuditWriter.WriteAdminEntryAsync(
                async, model, connection, null, context, systemReason,
                SpoAuditKind.AuditDecrypt, info.Metadata.Id.Value, info.Metadata.ClrName, entityKeyText,
                idsSummary, cancellationToken).ConfigureAwait(false);
        }

        var byName = new Dictionary<string, SpoAuditFieldState>(statesByNumber.Count, StringComparer.Ordinal);
        foreach (var state in statesByNumber.Values)
            byName[state.FieldName] = state;

        return new SpoAuditSnapshot<T>(targetUtc, key, byName, statesByNumber);
    }

    internal static async ValueTask RevertAsync<T>(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        bool isSystem,
        Guid tenantId,
        EntityInfo info,
        T obj,
        string entityKeyText,
        Guid transactionId,
        bool force,
        CancellationToken cancellationToken,
        SpoObjectSpace space) where T : SPOLiteObject
    {
        AuditReader.EnsureAuditEnabled(model);
        await AuditReader.EnsurePermissionAsync(async, model, context, isSystem, SpoAuditPermission.Read, "Revert", cancellationToken).ConfigureAwait(false);
        if (AuditReader.IsEntityDeniedByReadGate(space, info.Metadata))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied("Revert"));

        // Load all entries for this object ordered oldest -> newest.
        SpoPredicate pred = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, info.Metadata.Id.Value),
            new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, entityKeyText));
        var scope = AuditReader.BuildScopePredicate(model, tenantId, context, isSystem, hasCompanyColumn: true);
        if (scope is not null)
            pred = new SpoAndPredicate(scope, pred);

        var entries = await AuditReader.ReadEntriesAsync(
            async, model, connection, context, isSystem, tenantId, pred,
            [new SpoOrdering(AuditTables.OccurredAt, false), new SpoOrdering(AuditTables.Id, false)],
            null, null, includeValues: true, cancellationToken, space).ConfigureAwait(false);

        SpoAuditEntry? target = null;
        var targetIndex = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].TransactionId == transactionId)
            {
                target = entries[i];
                targetIndex = i;
                break;
            }
        }

        if (target is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused("transaction not found for object"));

        await RefuseHiddenCompanyHistoryAsync(async, model, connection, context, isSystem, tenantId, info, entityKeyText,
            target.OccurredAtUtc, includeBoundary: true, "Revert", cancellationToken).ConfigureAwait(false);

        if (target.Kind != SpoAuditKind.Update)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused($"only Update commits can be reverted, found {target.Kind}"));

        if (AuditEntryBuilder.IsBulk(target.Kind))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused("a bulk change recorded no old values"));

        // A raw SQL write since then may have changed any field of the class and recorded none of it: going back across it would be a guess, forced or not.
        if ((await RawWritesOfAsync(async, model, connection, context, isSystem, tenantId, info, target.OccurredAtUtc, target.Id, cancellationToken, space).ConfigureAwait(false)).Count > 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused("a raw SQL write changed the table since, and recorded no values"));

        await EnsureCompleteValueHistoryAsync(async, model, connection, info.Metadata, target.OccurredAtUtc, cancellationToken).ConfigureAwait(false);

        if (target.Values.Count == 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused("commit has no recorded field values"));

        // Map field numbers to current PropertyMetadata.
        var propByNumber = new Dictionary<int, PropertyMetadata>();
        for (var c = 0; c < info.ColumnProperties.Count; c++)
        {
            var prop = info.ColumnProperties[c];
            if (prop is not null)
                propByNumber[prop.Number] = prop;
        }

        // Check pending edits on the tracked object and later commits for conflicts on any field changed in target.
        var targetFieldNumbers = new HashSet<int>();
        for (var v = 0; v < target.Values.Count; v++)
            targetFieldNumbers.Add(target.Values[v].FieldNumber);

        if (!force)
        {
            var conflicted = new List<string>();
            for (var column = 0; column < info.ColumnProperties.Count; column++)
            {
                var property = info.ColumnProperties[column];
                if (property is not null && targetFieldNumbers.Contains(property.Number) && info.DiffersFromOriginal(obj, column))
                    conflicted.Add(property.ClrName);
            }
            for (var i = targetIndex + 1; i < entries.Count; i++)
            {
                var later = entries[i];
                for (var v = 0; v < later.Values.Count; v++)
                {
                    var fn = later.Values[v].FieldNumber;
                    if (targetFieldNumbers.Contains(fn))
                    {
                        var name = propByNumber.TryGetValue(fn, out var p) ? p.ClrName : later.Values[v].FieldName;
                        if (!conflicted.Contains(name, StringComparer.Ordinal))
                            conflicted.Add(name);
                    }
                }
            }
            if (conflicted.Count > 0)
            {
                throw new SpoObjectSpaceException(
                    SpoObjectSpaceException.AuditRevertRefused,
                    CoreMessages.AuditRevertRefused("pending edits or later commits changed fields: " + string.Join(", ", conflicted)));
            }
        }

        // Resolve and validate every old value BEFORE mutating the live object (all-or-nothing).
        var assignments = new List<(PropertyMetadata Property, object? OldValue)>(target.Values.Count);
        var anyDecrypted = false;

        for (var v = 0; v < target.Values.Count; v++)
        {
            var val = target.Values[v];
            if (!propByNumber.TryGetValue(val.FieldNumber, out var prop) || prop.SetValue is null)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused($"field '{val.FieldName}' cannot be set"));

            if (val.IsFieldDenied)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied("Revert"));

            if (val.Treatment is SpoAuditTreatment.Exclude or SpoAuditTreatment.Hash or SpoAuditTreatment.SizeOnly)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused($"field '{prop.ClrName}' is {val.Treatment}"));

            string? plainOld;
            if (val.Treatment is SpoAuditTreatment.Personal or SpoAuditTreatment.Confidential or SpoAuditTreatment.Mask)
            {
                await AuditReader.EnsurePermissionAsync(async, model, context, isSystem, SpoAuditPermission.Decrypt, "Revert", cancellationToken).ConfigureAwait(false);
                var (decOld, _, isErased, _) = await AuditReader.DecryptValuePairAsync(
                    async, model, connection, tenantId, target, val, cancellationToken).ConfigureAwait(false);
                anyDecrypted = true;
                if (isErased)
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused($"field '{prop.ClrName}' is erased"));
                plainOld = decOld;
            }
            else
            {
                plainOld = val.StoredOldValue;
            }

            if (!AuditValueFormatter.TryParsePlain(plainOld, prop.ClrType, out var parsedOld))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditRevertRefused, CoreMessages.AuditRevertRefused($"field '{prop.ClrName}' value cannot be parsed"));

            assignments.Add((prop, parsedOld));
        }

        if (anyDecrypted)
        {
            await AuditWriter.WriteAdminEntryAsync(
                async, model, connection, null, context, systemReason,
                SpoAuditKind.AuditDecrypt, info.Metadata.Id.Value, info.Metadata.ClrName, entityKeyText,
                "entries=" + target.Id.ToString("D"), cancellationToken).ConfigureAwait(false);
        }

        // Apply all old values through the normal property setters so the next CommitChanges runs hooks, gates, and version check.
        for (var i = 0; i < assignments.Count; i++)
            assignments[i].Property.SetValue!(obj, assignments[i].OldValue);

        MarkPendingRevert(obj, transactionId, assignments.ToDictionary(static a => a.Property.Number, a => a.Property.GetValue!(obj)));
    }

    // A bulk update (card P1.F22.3) loaded no row, so the entry cannot say what else it changed. Its value rows name the fields it set, and the
    // walk below marks those. Here the fields it may have changed without naming them become unknown too: the columns the database fills (a
    // computed column or a trigger follows the set field), and every field when the entry has no value rows at all (level Changes keeps none,
    // so the set fields are not known). A field known before the statement is not read from the row that followed it (card P1.CR.15).
    private static void MarkUnknownAfterBulkUpdate(EntityInfo info, SpoAuditEntry entry, Dictionary<int, PropertyMetadata> propByNumber,
        Dictionary<int, SpoAuditFieldState> statesByNumber)
    {
        for (var c = 0; c < info.ColumnProperties.Count; c++)
        {
            var prop = info.ColumnProperties[c];
            if (prop is null || !propByNumber.ContainsKey(prop.Number))
                continue;
            if (entry.Values.Count > 0 && !info.Table.Columns[c].IsDatabaseFilled)
                continue;
            if (statesByNumber.TryGetValue(prop.Number, out var state) && state.Status != SpoAuditFieldStatus.Known)
                continue;
            statesByNumber[prop.Number] = new SpoAuditFieldState(prop.Number, prop.ClrName, SpoAuditFieldStatus.Unknown, null, "bulk");
        }
    }

    // A company-scoped reader cannot reconstruct a row across a hidden piece of its history. Ask only whether such an entry exists,
    // with the same tenant and row identity, and disclose no entry values, company, transaction id or count.
    private static async ValueTask RefuseHiddenCompanyHistoryAsync(
        bool async, SpoModel model, ISpoConnection connection, ISpoExecutionContext? context, bool isSystem,
        Guid tenantId, EntityInfo info, string key, DateTime boundary, bool includeBoundary, string operation, CancellationToken ct)
    {
        if (isSystem || !model.CompanyMode || info.Table.CompanyColumn is null)
            return;

        SpoPredicate hiddenCompany = new SpoConstantPredicate(true);
        if (context?.ActiveCompanyIds is { Count: > 0 } active)
            hiddenCompany = new SpoOrPredicate(new SpoNullCheckPredicate(AuditTables.CompanyId, IsNull: true),
                new SpoNotPredicate(new SpoKeyInPredicate([AuditTables.CompanyId], [.. active.Select(c => (IReadOnlyList<object>)[c])])));

        SpoPredicate predicate = new SpoAndPredicate(
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, info.Metadata.Id.Value),
            new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, key),
                new SpoAndPredicate(hiddenCompany, AuditTables.OccurredAtBoundary(
                    includeBoundary ? SpoComparisonOperator.GreaterThanOrEqual : SpoComparisonOperator.GreaterThan, boundary))));
        SpoAuditKind[] historyKinds =
        [
            SpoAuditKind.Create, SpoAuditKind.Update, SpoAuditKind.Delete, SpoAuditKind.Restore, SpoAuditKind.Purge,
            SpoAuditKind.Revert, SpoAuditKind.BulkUpdate, SpoAuditKind.BulkDelete, SpoAuditKind.BulkPurge,
            SpoAuditKind.PrivacyErase, SpoAuditKind.PrivacyRetentionErase,
        ];
        predicate = new SpoAndPredicate(new SpoKeyInPredicate([AuditTables.Kind], [.. historyKinds.Select(kind => (IReadOnlyList<object>)[(int)kind])]), predicate);
        if (model.TenantMode)
            predicate = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId), predicate);

        var query = new SpoQuery(model.AuditTable!, predicate, [], null, null);
        var count = async ? await connection.CountAsync(query, ct).ConfigureAwait(false) : connection.Count(query);
        if (count != 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, CoreMessages.AuditAccessDenied(operation));
    }

    // The RawWrite entries after <afterUtc> that name the table of the class (card P1.F22.4). The entry names tables, never rows, so it is found by kind.
    // The barrier is the target class's own: it is read past the read gate of the class the entry is filed under (a reader of this class may not read that one),
    // and it never leaves this class; the caller has already checked the access to the target.
    private static async ValueTask<List<SpoAuditEntry>> RawWritesOfAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        bool isSystem,
        Guid tenantId,
        EntityInfo info,
        DateTime afterUtc,
        Guid? afterId,
        CancellationToken cancellationToken,
        SpoObjectSpace space)
    {
        SpoPredicate pred = new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.RawWrite);
        var scope = AuditReader.BuildScopePredicate(model, tenantId, context, isSystem, hasCompanyColumn: true);
        if (scope is not null)
            pred = new SpoAndPredicate(scope, pred);
        var found = await AuditReader.ReadEntriesAsync(
            async, model, connection, context, isSystem, tenantId, pred,
            [new SpoOrdering(AuditTables.OccurredAt, false), new SpoOrdering(AuditTables.Id, false)],
            null, null, includeValues: false, cancellationToken, space, ignoreReadGate: true).ConfigureAwait(false);
        var result = new List<SpoAuditEntry>();
        foreach (var entry in found)
        {
            // With the target's id the boundary is the entry's place in the history (time, then id: ids rise with the clock); a raw write of the very
            // same instant but an earlier id came before the target. Without it, only a later time counts.
            if (afterId is { } boundary
                ? entry.OccurredAtUtc < afterUtc || (entry.OccurredAtUtc == afterUtc && entry.Id.CompareTo(boundary) <= 0)
                : entry.OccurredAtUtc <= afterUtc)
                continue;
            if (AuditEntryBuilder.RawWriteNamesTable(entry.Reason, info.Table.Name))
                result.Add(entry);
        }
        return result;
    }

    private static async ValueTask EnsureCompleteValueHistoryAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        EntityMetadata metadata,
        DateTime atUtc,
        CancellationToken cancellationToken)
    {
        var auditTable = model.AuditTable!;
        SpoPredicate pred = new SpoAndPredicate(
            AuditWriter.LevelEntries(model),
            new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, metadata.Id.Value));

        var rows = async
            ? await connection.QueryAsync(new SpoQuery(auditTable, pred, [new SpoOrdering(AuditTables.OccurredAt, false)], null, null), cancellationToken).ConfigureAwait(false)
            : connection.Query(new SpoQuery(auditTable, pred, [new SpoOrdering(AuditTables.OccurredAt, false)], null, null));

        if (rows.Count == 0)
            return;

        var occurredIdx = AuditSealer.ColumnIndexOf(auditTable, AuditTables.OccurredAt);
        var reasonIdx = AuditSealer.ColumnIndexOf(auditTable, AuditTables.Reason);

        // Find the last transition FROM a level < Values TO a level >= Values (ignoring initial activation "None -> Values").
        DateTime? lastRaisedToValues = null;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i][reasonIdx] is not string reason)
                continue;
            var arrow = reason.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow < 0)
                continue;
            var fromText = reason[..arrow];
            var toText = reason[(arrow + 4)..];
            if (string.Equals(fromText, "None", StringComparison.Ordinal))
                continue;
            if (Enum.TryParse<SpoAuditLevel>(fromText, out var fromLevel)
                && Enum.TryParse<SpoAuditLevel>(toText, out var toLevel)
                && fromLevel < SpoAuditLevel.Values
                && toLevel >= SpoAuditLevel.Values)
            {
                var dt = (DateTime)rows[i][occurredIdx]!;
                if (dt.Kind != DateTimeKind.Utc)
                    dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                lastRaisedToValues = dt;
            }
        }

        if (lastRaisedToValues.HasValue && atUtc < lastRaisedToValues.Value)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditHistoryIncomplete, CoreMessages.AuditHistoryIncomplete(metadata.ClrName));
    }

    private static bool IsSkippedSystemColumn(EntityInfo info, int column) =>
        info.IsKeyColumn(column)
        || column == info.VersionColumn
        || column == info.IsDeletedColumn
        || column == info.CreatedColumn
        || column == info.CreatedByColumn
        || column == info.CreatedByIdColumn
        || column == info.ModifiedColumn
        || column == info.ModifiedByColumn
        || column == info.ModifiedByIdColumn
        || column == info.DeletedAtColumn
        || column == info.DeletedByColumn
        || column == info.DeletedByIdColumn;
}
