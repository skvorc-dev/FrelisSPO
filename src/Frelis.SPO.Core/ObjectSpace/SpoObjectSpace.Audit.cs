using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private async ValueTask<List<(SPOLiteObject Entity, AuditReconstructor.PendingRevert Revert)>?> WriteAuditChangesAsync(
        bool async,
        ISpoTransaction transaction,
        List<(Tracked Tracked, long? NewVersion, SpoChangeOperation Operation)> pending,
        List<AuditWriter.LinkItem>? linkItems,
        bool inBlock,
        Guid? saveTransactionId,
        CancellationToken ct)
    {
        Guid? blockCorrelation = inBlock && block is not null
            ? (block.AuditCorrelationId ??= SpoGuid.NewVersion7(model.TimeProvider))
            : null;

        var middleMoved = MovesMiddleReference(pending);
        var items = new List<AuditWriter.ChangeItem>(pending.Count);
        List<(SPOLiteObject Entity, AuditReconstructor.PendingRevert Revert)>? reverts = null;
        for (var i = 0; i < pending.Count; i++)
        {
            var (tracked, newVersion, operation) = pending[i];
            var level = model.ResolveAuditLevel(tracked.Info.Metadata);
            if (level < SpoAuditLevel.Changes)
                continue;

            Guid? companyId = tracked.Info.Table.CompanyColumn is not null
                ? await AuditCompanyOfAsync(async, tracked.Info, tracked.Entity, ct).ConfigureAwait(false)
                : context?.CurrentCompanyId;

            IReadOnlyList<AuditValueRecord>? values = level >= SpoAuditLevel.Values
                ? await BuildAuditValuesAsync(async, transaction, tracked, operation, companyId ?? Guid.Empty, middleMoved, ct).ConfigureAwait(false)
                : null;

            var (relatedId, relatedKey) = ResolveAggregatedOwner(tracked.Info, tracked.Entity);
            SpoAuditKind? kindOverride = null;
            string? reasonOverride = null;
            if (operation == SpoChangeOperation.Updated && AuditReconstructor.PendingRevertFor(tracked.Info, tracked.Entity) is { } revert)
            {
                kindOverride = SpoAuditKind.Revert;
                reasonOverride = "revert:" + revert.TransactionId.ToString("D");
                (reverts ??= []).Add((tracked.Entity, revert));
            }
            items.Add(new AuditWriter.ChangeItem(tracked.Entity, tracked.Info, newVersion, companyId, operation, values, relatedId, relatedKey, kindOverride, reasonOverride));
        }

        var customEntries = AuditCustomEntries.Peek(this);
        if (items.Count == 0 && (linkItems is null || linkItems.Count == 0) && customEntries is null)
            return null;

        await AuditWriter.WriteChangesAsync(
            async,
            model,
            connection!,
            transaction,
            context,
            SystemReason,
            blockCorrelation,
            items,
            linkItems,
            ct,
            customEntries,
            AuditReason,
            AuditCorrelationId,
            saveTransactionId).ConfigureAwait(false);

        return reverts;
    }

    // A company-owned change must never become a shared audit entry. For a hard-deleted row the company was remembered before the DELETE.
    private async ValueTask<Guid> AuditCompanyOfAsync(bool async, EntityInfo info, SPOLiteObject entity, CancellationToken ct) =>
        await CompanyOfAsync(async, info, entity, 0, ct).ConfigureAwait(false)
        ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, Core.Resources.CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), info.KeyOf(entity));

    private bool AuditsLink(EntityInfo first, EntityInfo second) =>
        model.ResolveAuditLevel(first.Metadata) >= SpoAuditLevel.Changes || model.ResolveAuditLevel(second.Metadata) >= SpoAuditLevel.Changes;

    // Called after the link statement: keep exactly the company that the internal write path resolved and stamped on the pair.
    private void AuditWrittenLink(List<AuditWriter.LinkItem>? items, LinkChangeSet.Change change, object firstKey, object secondKey, Guid? company)
    {
        if (items is null || model.FindEntity(change.First.GetType()) is not { } first
            || model.FindEntity(change.Second.GetType()) is not { } second || !AuditsLink(first, second))
            return;
        items.Add(new(change.Added ? SpoAuditKind.LinkAdded : SpoAuditKind.LinkRemoved,
            first, AuditEntryBuilder.FormatKeyPart(firstKey), second, AuditEntryBuilder.FormatKeyPart(secondKey),
            change.Link.Table.CompanyColumn is not null ? company : context?.CurrentCompanyId));
    }

    // The pair of a hard-deleted endpoint came from the scoped link-table read in this transaction. No other entity row is read or materialized.
    private void AuditRemovedLink(List<AuditWriter.LinkItem>? items, SchemaLink link, IReadOnlyList<object?> row, Guid? company)
    {
        if (items is null || model.FindEntity(link.First.Id.Value) is not { } first
            || model.FindEntity(link.Second.Id.Value) is not { } second)
            return;
        // If a hierarchy endpoint is already tracked, retain its concrete type as an explicit link does; otherwise use the declared end.
        if (map.TryGetValue((first.Identity, new SpoKeyValue(row[0]!)), out var firstRecord))
            first = firstRecord.Info;
        if (map.TryGetValue((second.Identity, new SpoKeyValue(row[1]!)), out var secondRecord))
            second = secondRecord.Info;
        if (AuditsLink(first, second))
            items.Add(new(SpoAuditKind.LinkRemoved, first, AuditEntryBuilder.FormatKeyPart(row[0]), second,
                AuditEntryBuilder.FormatKeyPart(row[1]), link.Table.CompanyColumn is not null ? company : context?.CurrentCompanyId));
    }

    /// <summary>Finds the aggregated owner of <paramref name="entity"/> (if any) so child entries carry their owner in related columns (card P1.F15.6).</summary>
    private (Guid? OwnerEntityId, string? OwnerKey) ResolveAggregatedOwner(EntityInfo childInfo, SPOLiteObject entity)
    {
        var associations = childInfo.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
        {
            var assoc = associations[i];
            if (assoc.Kind != AssociationKind.Reference || assoc.ForeignKeyFieldNumbers.Count != 1)
                continue;
            var ownerInfo = model.FindEntity(assoc.TargetClrType);
            if (ownerInfo is null)
                continue;
            var isOwnedByAggregated = false;
            var ownerAssocs = ownerInfo.Metadata.Associations;
            for (var j = 0; j < ownerAssocs.Count; j++)
            {
                if (ownerAssocs[j].IsAggregated && string.Equals(ownerAssocs[j].AssociationName, assoc.AssociationName, StringComparison.Ordinal))
                {
                    isOwnedByAggregated = true;
                    break;
                }
            }
            if (!isOwnedByAggregated)
                continue;

            var fkNumber = assoc.ForeignKeyFieldNumbers[0];
            var fkCol = childInfo.FindColumnByNumber(fkNumber);
            if (fkCol < 0)
                continue;
            var fkProp = childInfo.ColumnProperties[fkCol];
            var rawKey = fkProp?.GetValue?.Invoke(entity);
            if (rawKey is null)
            {
                var slot = childInfo.Slots(entity)[fkCol];
                if (slot >= 0 && entity.SpoIsChanged(slot))
                    rawKey = EntityInfo.StoredOld(entity.SpoOldValue(slot));
            }
            if (rawKey is null)
                continue;
            var keyText = rawKey is Guid g ? g.ToString("D") : Convert.ToString(rawKey, System.Globalization.CultureInfo.InvariantCulture);
            return (ownerInfo.Metadata.Id.Value, keyText);
        }
        return (null, null);
    }

    // Use the same values the audit writer will record. Clearing a value or physically removing the row can still write its old value.
    private IEnumerable<(Tracked Holder, ProtectedColumn Column, bool Original)> AuditedSubjectPaths()
    {
        var writes = PendingSnapshot().Where(static row => !row.IsNew && !row.SkipsDatabase && !row.Forgotten
            && (row.PendingDelete || row.PendingRestore || row.Entity.SpoHasChanges)).ToArray();
        var middleMoved = model.HasProtectedFields && model.SubjectPaths.HasDownstream && writes.Any(MovesMiddleReference);
        foreach (var holder in added.Concat(writes))
        {
            if (holder.SkipsDatabase || holder.Forgotten || model.ResolveAuditLevel(holder.Info.Metadata) < SpoAuditLevel.Values)
                continue;
            var slots = holder.Info.Slots(holder.Entity);
            foreach (var column in holder.Info.Protected)
            {
                if (column.Protection is not { IsPersonalData: true, Retain: false } || column.SubjectPath is not { Count: > 1 }
                    || AuditResolution.ResolveTreatment(column.Property) != SpoAuditTreatment.Personal
                    || !ReadAuditValues(holder, column.Property, slots[column.Column], holder.IsNew, RowGoes(holder), out var oldValue, out var newValue))
                    continue;
                var moved = !holder.IsNew && (middleMoved || SubjectMoved(holder, column));
                if (moved && oldValue is not null)
                    yield return (holder, column, true);
                if (!moved || newValue is not null)
                    yield return (holder, column, false);
            }
        }
    }

    private static bool ReadAuditValues(Tracked tracked, PropertyMetadata property, int slot, bool isCreate, bool isFullOld,
        out object? oldValue, out object? newValue)
    {
        var entity = tracked.Entity;
        oldValue = newValue = null;
        if (isCreate)
        {
            newValue = property.GetValue!(entity);
            return !AuditValueFormatter.IsDefaultValue(newValue, property);
        }
        if (isFullOld)
        {
            oldValue = slot >= 0 && entity.SpoIsChanged(slot)
                ? UnwrapOldValue(entity.SpoOldValue(slot)) : property.GetValue!(entity);
            return true;
        }
        if (slot < 0 || !entity.SpoIsChanged(slot))
            return false;
        oldValue = UnwrapOldValue(entity.SpoOldValue(slot));
        newValue = property.GetValue!(entity);
        return true;
    }

    private async ValueTask<IReadOnlyList<AuditValueRecord>?> BuildAuditValuesAsync(
        bool async,
        ISpoTransaction transaction,
        Tracked tracked,
        SpoChangeOperation operation,
        Guid companyId,
        bool middleMoved,
        CancellationToken ct)
    {
        var info = tracked.Info;
        var entity = tracked.Entity;
        var slots = info.Slots(entity);
        var isCreate = operation == SpoChangeOperation.Added;
        var isFullOld = operation == SpoChangeOperation.Purged
            || (operation == SpoChangeOperation.Deleted && !info.HasSoftDelete);

        List<AuditValueRecord>? records = null;
        var tenantId = KeyTenant;
        var rowKey = tracked.Key.ValueAt(0);

        for (var c = 0; c < info.ColumnProperties.Count; c++)
        {
            var property = info.ColumnProperties[c];
            if (property is null || property.GetValue is null)
                continue;
            if (IsAuditSkippedSystemColumn(info, c))
                continue;

            if (!ReadAuditValues(tracked, property, slots[c], isCreate, isFullOld, out var oldVal, out var newVal))
                continue;

            var treatment = c == info.ProtectedFileNameColumn && NeedsSealedFileName(entity, out _)
                ? SpoAuditTreatment.Exclude
                : AuditResolution.ResolveTreatment(property);
            var record = await BuildOneAuditValueAsync(
                async, transaction, tracked, info, c, property, treatment, oldVal, newVal, tenantId, companyId, rowKey, middleMoved, ct).ConfigureAwait(false);
            (records ??= []).Add(record);
        }

        if (records is { Count: > 1 })
            records.Sort(static (a, b) => a.FieldNumber.CompareTo(b.FieldNumber));

        return records;
    }

    private async ValueTask<AuditValueRecord> BuildOneAuditValueAsync(
        bool async,
        ISpoTransaction transaction,
        Tracked tracked,
        EntityInfo info,
        int columnIndex,
        PropertyMetadata property,
        SpoAuditTreatment treatment,
        object? oldVal,
        object? newVal,
        Guid tenantId,
        Guid companyId,
        object rowKey,
        bool middleMoved,
        CancellationToken ct)
    {
        switch (treatment)
        {
            case SpoAuditTreatment.Exclude:
                return new AuditValueRecord(property.Number, property.ClrName, treatment, null, null, null, null, null);

            case SpoAuditTreatment.Plain:
                return new AuditValueRecord(
                    property.Number,
                    property.ClrName,
                    treatment,
                    AuditValueFormatter.FormatPlain(oldVal, property),
                    AuditValueFormatter.FormatPlain(newVal, property),
                    null,
                    null,
                    null);

            case SpoAuditTreatment.SizeOnly:
                return new AuditValueRecord(
                    property.Number,
                    property.ClrName,
                    treatment,
                    AuditValueFormatter.FormatSize(oldVal as byte[]),
                    AuditValueFormatter.FormatSize(newVal as byte[]),
                    null,
                    null,
                    null);

            case SpoAuditTreatment.Hash:
            {
                var (auditKeyId, auditKey, shouldZero) = await GetAuditPurposeKeyAsync(async, transaction, companyId, ct).ConfigureAwait(false);
                try
                {
                    var oldBytes = oldVal as byte[];
                    var newBytes = newVal as byte[];
                    var oldText = AuditValueFormatter.FormatSizeAndHmac(oldBytes, AuditValueProtector.ComputeHmacHex(oldBytes, auditKey));
                    var newText = AuditValueFormatter.FormatSizeAndHmac(newBytes, AuditValueProtector.ComputeHmacHex(newBytes, auditKey));
                    return new AuditValueRecord(property.Number, property.ClrName, treatment, oldText, newText, null, null, auditKeyId);
                }
                finally
                {
                    if (shouldZero)
                        CryptographicOperations.ZeroMemory(auditKey);
                }
            }

            case SpoAuditTreatment.Mask:
            {
                var oldText = AuditValueFormatter.FormatPlain(oldVal, property);
                var newText = AuditValueFormatter.FormatPlain(newVal, property);
                var oldHint = AuditValueFormatter.FormatMaskHint(oldText);
                var newHint = AuditValueFormatter.FormatMaskHint(newText);
                var (auditKeyId, auditKey, shouldZero) = await GetAuditPurposeKeyAsync(async, transaction, companyId, ct).ConfigureAwait(false);
                try
                {
                    var bound = AuditValueProtector.BuildBoundData(tenantId, companyId, info.Metadata.Id, property.Number, rowKey);
                    var oldCipher = AuditValueProtector.EncryptText(oldText, auditKeyId, auditKey, bound);
                    var newCipher = AuditValueProtector.EncryptText(newText, auditKeyId, auditKey, bound);
                    return new AuditValueRecord(property.Number, property.ClrName, treatment, oldCipher, newCipher, oldHint, newHint, auditKeyId);
                }
                finally
                {
                    if (shouldZero)
                        CryptographicOperations.ZeroMemory(auditKey);
                }
            }

            case SpoAuditTreatment.Personal:
            case SpoAuditTreatment.Confidential:
            {
                var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
                var protectedCol = FindProtectedColumn(info, columnIndex)
                    ?? throw new InvalidOperationException($"Protected column metadata missing for {info.Metadata.ClrName}.{property.ClrName}.");
                if (!tracked.IsNew && (SubjectMoved(tracked, protectedCol)
                    || (middleMoved && protectedCol is { Protection: { IsPersonalData: true, Retain: false }, SubjectPath.Count: > 1 })))
                    return await BuildMovedAuditValueAsync(async, transaction, tracked, protectedCol, treatment, oldVal, newVal, companyId, ct).ConfigureAwait(false);
                var keySlot = await SlotOfAsync(async, tracked, protectedCol, companyId, ct).ConfigureAwait(false);
                var scope = RunningKeys();
                using var key = await chain.GetActiveKeyAsync(
                    async, connection!, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope, tenantId, keySlot, ct).ConfigureAwait(false);
                var bound = AuditValueProtector.BuildBoundData(tenantId, companyId, info.Metadata.Id, property.Number, rowKey);
                var oldText = AuditValueFormatter.FormatPlain(oldVal, property);
                var newText = AuditValueFormatter.FormatPlain(newVal, property);
                var oldCipher = AuditValueProtector.EncryptText(oldText, key.Id, key.Key, bound);
                var newCipher = AuditValueProtector.EncryptText(newText, key.Id, key.Key, bound);
                return new AuditValueRecord(property.Number, property.ClrName, treatment, oldCipher, newCipher, null, null, key.Id);
            }

            default:
                throw new InvalidOperationException($"Unsupported audit treatment '{treatment}'.");
        }
    }

    // The row may belong to another person now: the old value stays under the key of the person it belonged to, the new one goes under the key of the
    // person it belongs to. Each text names its own key, which the reader goes by; the key column names the new value's key, or the old one's alone.
    // A former person without a key any more is erased: their value is not written down again, only that there was one.
    private async ValueTask<AuditValueRecord> BuildMovedAuditValueAsync(
        bool async,
        ISpoTransaction transaction,
        Tracked tracked,
        ProtectedColumn column,
        SpoAuditTreatment treatment,
        object? oldVal,
        object? newVal,
        Guid companyId,
        CancellationToken ct)
    {
        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
        var property = column.Property;
        var bound = AuditValueProtector.BuildBoundData(KeyTenant, companyId, tracked.Info.Metadata.Id, property.Number, tracked.Key.ValueAt(0));
        var scope = RunningKeys();
        string? oldCipher = null;
        string? newCipher = null;
        string? oldHint = null;
        Guid? keyId = null;
        if (AuditValueFormatter.FormatPlain(oldVal, property) is { } oldText)
        {
            var slot = await OriginalSlotOfAsync(async, tracked, column, companyId, ct).ConfigureAwait(false);
            using var key = await chain.FindActiveKeyAsync(async, connection!, scope, KeyTenant, slot, ct).ConfigureAwait(false);
            if (key is null)
                oldHint = AuditEntryBuilder.OldNotRecorded;
            else
                (oldCipher, keyId) = (AuditValueProtector.EncryptText(oldText, key.Id, key.Key, bound), key.Id);
        }
        if (AuditValueFormatter.FormatPlain(newVal, property) is { } newText)
        {
            var slot = await SlotOfAsync(async, tracked, column, companyId, ct).ConfigureAwait(false);
            using var key = await chain.GetActiveKeyAsync(
                async, connection!, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope, KeyTenant, slot, ct).ConfigureAwait(false);
            (newCipher, keyId) = (AuditValueProtector.EncryptText(newText, key.Id, key.Key, bound), key.Id);
        }
        return new AuditValueRecord(property.Number, property.ClrName, treatment, oldCipher, newCipher, oldHint, null, keyId);
    }

    private async ValueTask<(Guid KeyId, byte[] KeyBytes, bool ShouldZero)> GetAuditPurposeKeyAsync(
        bool async,
        ISpoTransaction transaction,
        Guid companyId,
        CancellationToken ct)
    {
        if (TenantKeyChain is { } chain)
        {
            var scope = RunningKeys();
            var slot = KeyStore.Slot.Purpose(KeyKind.Privacy, companyId);
            using var baseKey = await chain.GetActiveKeyAsync(
                async, connection!, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope, KeyTenant, slot, ct).ConfigureAwait(false);
            return (baseKey.Id, AuditValueProtector.DeriveAuditKey(baseKey.Key), true);
        }
        var fallback = model.GetFallbackAuditKey();
        return (fallback.Id, fallback.Key, false);
    }

    private static ProtectedColumn? FindProtectedColumn(EntityInfo info, int columnIndex)
    {
        for (var i = 0; i < info.Protected.Length; i++)
            if (info.Protected[i].Column == columnIndex)
                return info.Protected[i];
        return null;
    }

    private static bool IsAuditSkippedSystemColumn(EntityInfo info, int column) =>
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

    private static object? UnwrapOldValue(object? raw) => EntityInfo.StoredOld(raw);

    /// <summary>Records a level-Security audit event for a denied save or lock timeout (D-92, card P1.F15.5).</summary>
    private ValueTask RecordSecurityAuditAsync(
        bool async,
        SpoAuditKind kind,
        EntityMetadata metadata,
        string? entityKey,
        string? reasonCode,
        Guid? companyId = null,
        bool allowCompanyFallback = true)
    {
        if (model.AuditTable is null || model.ResolveAuditLevel(metadata) < SpoAuditLevel.Security)
            return ValueTask.CompletedTask;

        var effectiveCompany = companyId
            ?? (allowCompanyFallback && model.CompanyMode ? (metadata.CompanyOwned ? (rowScope.SingleActiveCompany ?? context?.CurrentCompanyId) : context?.CurrentCompanyId) : null);

        var blockCorr = block is not null
            ? (block.AuditCorrelationId ??= SpoGuid.NewVersion7(model.TimeProvider))
            : (Guid?)null;
        var ev = new AuditWriter.SecurityEvent(
            kind,
            metadata.Id.Value,
            metadata.ClrName,
            entityKey,
            effectiveCompany,
            reasonCode,
            blockCorr);

        if (block is not null)
        {
            (block.SecurityAudits ??= []).Add(ev);
            return ValueTask.CompletedTask;
        }

        if (connection is null || disposed)
            return ValueTask.CompletedTask;

        return AuditWriter.WriteSecurityEventAsync(async, model, connection, context, SystemReason, in ev);
    }

    /// <summary>Records a refused write of an audited class: the class and the reason code, never a value (D-92).</summary>
    private ValueTask RecordDeniedAsync(bool async, SpoAccessDeniedException denied)
    {
        if (FindAuditEntityByClrName(denied.Entity) is not { } entity)
            return ValueTask.CompletedTask;
        var companyOwned = model.FindEntity(entity.Id.Value)?.Table.CompanyColumn is not null;
        return RecordSecurityAuditAsync(async, SpoAuditKind.Denied, entity, null, denied.ReasonCode,
            denied.RowCompany, allowCompanyFallback: !companyOwned);
    }

    private EntityMetadata? FindAuditEntityByClrName(string? clrName)
    {
        if (string.IsNullOrEmpty(clrName))
            return null;
        foreach (var entity in model.Entities)
            if (string.Equals(entity.ClrName, clrName, StringComparison.Ordinal))
                return entity;
        return null;
    }

    private (EntityMetadata Metadata, Guid? Company)? FindFirstSecurityAuditedPendingEntity()
    {
        for (var i = 0; i < added.Count; i++)
            if (!added[i].Excluded && !added[i].PendingDelete && model.ResolveAuditLevel(added[i].Info.Metadata) >= SpoAuditLevel.Security)
                return (added[i].Info.Metadata, TryGetCompany(added[i].Entity, out var c) ? (Guid)c : null);
        foreach (var tracked in map.Values)
            if (!tracked.IsNew && !tracked.Excluded && (tracked.PendingDelete || tracked.PendingRestore || tracked.Entity.SpoHasChanges)
                && model.ResolveAuditLevel(tracked.Info.Metadata) >= SpoAuditLevel.Security)
                return (tracked.Info.Metadata, TryGetCompany(tracked.Entity, out var c) ? (Guid)c : null);
        return null;
    }

    // A normal commit's server phase is already inside its transaction even without ExecuteInTransaction. A nested hook
    // read belongs to that same transaction; before/after phases keep the ordinary immediate read-audit behavior.
    private ISpoTransaction? ReadAuditTransaction
    {
        get
        {
            var root = RootSpace;
            return root.readAuditState?.CommitTransaction ?? root.block?.Transaction;
        }
    }

    private bool AuditsReads(EntityInfo info) =>
        remote is null && model.AuditReadTable is not null && model.ResolveAuditLevel(info.Metadata) >= SpoAuditLevel.Reads;

    private bool NeedsRowCompanyForReadAudit(EntityInfo info) =>
        AuditsReads(info) && info.Table.CompanyColumn is not null && rowScope.MayReturnMultipleCompanies;

    private Guid? DefaultReadCompany(EntityInfo info) =>
        !model.CompanyMode ? null
        : info.Table.CompanyColumn is not null ? (rowScope.SingleActiveCompany ?? context?.CurrentCompanyId)
        : context?.CurrentCompanyId;

    private Guid? KnownRowCompany(EntityInfo info, object? item)
    {
        if (!model.CompanyMode)
            return null;
        if (info.Table.CompanyColumn is null)
            return context?.CurrentCompanyId;
        if (rowScope.SingleActiveCompany is { } single)
            return single;
        if (item is not null && TryGetCompany(item, out var known))
            return (Guid)known;
        return null;
    }

    private void AddCompanyScopedReadAudits(
        List<ReadAuditRecord> target,
        EntityInfo info,
        string filterText,
        int rowCount,
        IReadOnlyList<string>? keys)
    {
        if (model.CompanyMode && info.Table.CompanyColumn is not null && keys is null && rowScope.ActiveCompanies is { Count: > 1 } active)
        {
            for (var i = 0; i < active.Count; i++)
                target.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, info.Metadata.Id.Value, info.Metadata.ClrName,
                    filterText, rowCount, null, active[i], explicitCompany: true));
            return;
        }
        target.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, info.Metadata.Id.Value, info.Metadata.ClrName,
            filterText, rowCount, keys, DefaultReadCompany(info), explicitCompany: true));
    }

    /// <summary>Records a level-Reads audit entry for a query/load path without per-row company breakdown (aggregates, projections, raw reads).</summary>
    private ValueTask RecordReadAuditAsync(
        bool async,
        EntityInfo info,
        string accessKind,
        Frelis.SPO.Abstractions.Query.SpoPredicate? predicate,
        int rowCount,
        IReadOnlyList<string>? keys,
        CancellationToken ct)
    {
        // The remote caller never opens an audit connection; the server records the physical read under that caller's context.
        if (!AuditsReads(info))
            return ValueTask.CompletedTask;

        var filterText = FilterTextWriter.Format(accessKind, predicate);
        if (model.CompanyMode && info.Table.CompanyColumn is not null && keys is null && rowScope.ActiveCompanies is { Count: > 1 } active)
        {
            var entries = new List<ReadAuditRecord>(active.Count);
            for (var i = 0; i < active.Count; i++)
                entries.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, info.Metadata.Id.Value, info.Metadata.ClrName,
                    filterText, rowCount, null, active[i], explicitCompany: true));
            return RecordReadAuditBatchAsync(async, connection, ReadAuditTransaction, model.ReadAuditChannel, entries, ct);
        }

        return ReadAuditRecorder.RecordAsync(
            async,
            model,
            connection,
            ReadAuditTransaction,
            model.ReadAuditChannel,
            context,
            SystemReason,
            info.Metadata.Id.Value,
            info.Metadata.ClrName,
            filterText,
            rowCount,
            keys,
            ct,
            this,
            DefaultReadCompany(info),
            explicitCompany: true);
    }

    private ValueTask RecordSingleRowReadAuditAsync(
        bool async,
        EntityInfo info,
        string accessKind,
        string keyText,
        Guid? rowCompany,
        CancellationToken ct)
    {
        if (!AuditsReads(info))
            return ValueTask.CompletedTask;

        var filterText = FilterTextWriter.Format(accessKind, null);
        var company = !model.CompanyMode ? null
            : info.Table.CompanyColumn is not null ? (rowCompany ?? rowScope.SingleActiveCompany)
            : context?.CurrentCompanyId;
        return ReadAuditRecorder.RecordAsync(
            async,
            model,
            connection,
            ReadAuditTransaction,
            model.ReadAuditChannel,
            context,
            SystemReason,
            info.Metadata.Id.Value,
            info.Metadata.ClrName,
            filterText,
            1,
            [keyText],
            ct,
            this,
            company,
            explicitCompany: true);
    }

    private sealed class ReadAuditGroups(int keyLimit)
    {
        private readonly Dictionary<Guid, int> indexByCompany = [];
        private int nullIndex = -1;

        public List<(Guid? Company, int Count, List<string> Keys)> Groups { get; } = [];

        public void Add(string? key, Guid? company)
        {
            int index;
            if (company is { } value)
            {
                if (!indexByCompany.TryGetValue(value, out index))
                {
                    index = Groups.Count;
                    indexByCompany.Add(value, index);
                    Groups.Add((value, 0, []));
                }
            }
            else
            {
                if (nullIndex < 0)
                {
                    nullIndex = Groups.Count;
                    Groups.Add((null, 0, []));
                }
                index = nullIndex;
            }
            var group = Groups[index];
            if (key is not null && group.Keys.Count < keyLimit)
                group.Keys.Add(key);
            Groups[index] = (group.Company, group.Count + 1, group.Keys);
        }
    }

    private ValueTask RecordGroupedKeyReadAuditAsync(
        bool async,
        EntityInfo info,
        string accessKind,
        Frelis.SPO.Abstractions.Query.SpoPredicate? predicate,
        IReadOnlyList<(string? Key, Guid? Company)> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0 || !AuditsReads(info))
            return ValueTask.CompletedTask;
        var accumulator = new ReadAuditGroups(model.AuditOptions.ReadKeyProbeLimit);
        foreach (var (key, company) in rows)
            accumulator.Add(key, company);
        return RecordGroupedKeyReadAuditAsync(async, info, accessKind, predicate, accumulator, ct);
    }

    private ValueTask RecordGroupedKeyReadAuditAsync(
        bool async,
        EntityInfo info,
        string accessKind,
        Frelis.SPO.Abstractions.Query.SpoPredicate? predicate,
        ReadAuditGroups accumulator,
        CancellationToken ct)
    {
        var filterText = FilterTextWriter.Format(accessKind, predicate);
        var groups = accumulator.Groups;
        if (groups.Count == 1)
        {
            var (company, count, keys) = groups[0];
            return ReadAuditRecorder.RecordAsync(async, model, connection, ReadAuditTransaction, model.ReadAuditChannel,
                context, SystemReason, info.Metadata.Id.Value, info.Metadata.ClrName, filterText,
                count, keys, ct, this, company, explicitCompany: true);
        }

        var records = new List<ReadAuditRecord>(groups.Count);
        foreach (var (company, count, keys) in groups)
            records.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, info.Metadata.Id.Value, info.Metadata.ClrName,
                filterText, count, keys, company, explicitCompany: true));
        return RecordReadAuditBatchAsync(async, connection, ReadAuditTransaction, model.ReadAuditChannel, records, ct);
    }

    private ValueTask RecordEntityListReadAuditAsync<T>(
        bool async,
        EntityInfo info,
        string accessKind,
        Frelis.SPO.Abstractions.Query.SpoPredicate? predicate,
        IReadOnlyList<T> items,
        CancellationToken ct)
    {
        if (items.Count == 0 || !AuditsReads(info))
            return ValueTask.CompletedTask;

        if (!NeedsRowCompanyForReadAudit(info))
        {
            var limit = Math.Min(items.Count, model.AuditOptions.ReadKeyProbeLimit);
            var keys = new List<string>(limit);
            for (var i = 0; i < limit; i++)
            {
                if (items[i] is { } item && AuditEntryBuilder.KeyTextOf(info, item) is { } k)
                    keys.Add(k);
            }
            return ReadAuditRecorder.RecordAsync(
                async,
                model,
                connection,
                ReadAuditTransaction,
                model.ReadAuditChannel,
                context,
                SystemReason,
                info.Metadata.Id.Value,
                info.Metadata.ClrName,
                FilterTextWriter.Format(accessKind, predicate),
                items.Count,
                keys,
                ct,
                this,
                DefaultReadCompany(info),
                explicitCompany: true);
        }

        var rows = new (string? Key, Guid? Company)[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            rows[i] = (item is null ? null : AuditEntryBuilder.KeyTextOf(info, item), KnownRowCompany(info, item));
        }
        return RecordGroupedKeyReadAuditAsync(async, info, accessKind, predicate, rows, ct);
    }

    private async ValueTask RecordRawReadAuditAsync(
        bool async,
        Frelis.SPO.Abstractions.Query.SpoSqlOptions? options,
        IReadOnlyList<RawPart> parts,
        int rowCount,
        CancellationToken ct)
    {
        if (model.AuditReadTable is null || connection is null || options?.Tables is not { Count: > 0 } tables)
            return;

        var hash = RawSqlGuard.Hash(parts);
        var reasonSuffix = string.IsNullOrWhiteSpace(options.Reason) ? string.Empty : $" reason={AuditEntryBuilder.Sanitize(options.Reason, 200)}";
        var filterText = $"raw-read: hash={hash}{reasonSuffix}";

        var recorded = new HashSet<Guid>();
        var entries = new List<ReadAuditRecord>();
        for (var i = 0; i < tables.Count; i++)
        {
            if (model.FindEntity(tables[i]) is not { } info)
                continue;
            if (!info.Metadata.IsPersistent || model.ResolveAuditLevel(info.Metadata) < SpoAuditLevel.Reads)
                continue;
            if (!recorded.Add(info.Metadata.Id.Value))
                continue;
            AddCompanyScopedReadAudits(entries, info, filterText, rowCount, null);
        }
        await RecordReadAuditBatchAsync(async, connection, ReadAuditTransaction, model.ReadAuditChannel, entries, ct).ConfigureAwait(false);
    }

    // The audit trail lives on the server: a remote client is refused before any call (site/middle-tier.md member table).
    ISpoAudit ISpoObjectSpace.Audit
    {
        get
        {
            RefuseRemote("Audit");
            return new SpoAuditFacade(this);
        }
    }

    // Use this ObjectSpace's ordinary cached row and field decisions, including the security runtime's context knowledge.
    internal bool AuditMayReadEveryRow(EntityMetadata metadata) =>
        IsSystem || (model.FindEntity(metadata.Id.Value) is { } info && (BaseScope.Seam?.AllowsEveryRow(info) ?? true));

    internal bool AuditMayReadField(EntityMetadata? metadata, int fieldNumber)
    {
        if (IsSystem || BaseScope.Grants is not { } grants)
            return true;
        if (metadata is null || model.FindEntity(metadata.Id.Value) is not { } info)
            return false;
        for (var i = 0; i < info.ColumnProperties.Count; i++)
            if (info.ColumnProperties[i].Number == fieldNumber)
                return grants.Of(info)?.ReadDenied[i] != true
                    && grants.Withheld(info.Table)?.Contains(info.Table.Columns[i].Name) != true;
        return false;
    }

    private async ValueTask<ISpoConnection> OpenForAuditAsync(bool async, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (RootSpace.readAuditState?.Owed is not null)
        {
            var nested = Enter(CallKind.Read, "Audit");
            try
            {
                await BeginReadCallAsync(nested, ct, async, "Audit").ConfigureAwait(false);
            }
            finally
            {
                Leave(nested);
            }
        }
        // An audit call without owed reads does not pass Enter.
        var root = RootSpace;
        if (root.callDepth == 0)
            await root.ReleaseLostConnectionAsync(async).ConfigureAwait(false);
        DropStaleBorrow(root);
        if (async)
        {
            await EnsureOpenAsync(true, ct).ConfigureAwait(false);
            return opened!;
        }
        return connection;
    }

    internal async ValueTask<IReadOnlyList<SpoAuditEntry>> AuditForObjectAsync(bool async, SPOLiteObject obj, bool includeAggregated, CancellationToken ct)
    {
        RefuseAllTenants();
        ArgumentNullException.ThrowIfNull(obj);
        var info = model.FindEntity(obj.GetType())
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, Core.Resources.CoreMessages.ObjectSpaceEntityNotInModel(obj.GetType().Name));
        var keyText = AuditEntryBuilder.KeyTextOf(info, obj) ?? string.Empty;
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditReader.ForObjectAsync(
            async, model, conn, ReadAuditTransaction, context, SystemReason, IsSystem, KeyTenant,
            info, keyText, includeAggregated, ct, this)).ConfigureAwait(false);
    }

    internal async ValueTask<IReadOnlyList<SpoAuditEntry>> AuditQueryAsync(
        bool async,
        string? actor,
        SpoAuditKind? kind,
        Type? entityType,
        string? entityKey,
        Guid? transactionId,
        DateTime? fromUtc,
        DateTime? toUtc,
        int? skip,
        int? take,
        bool includeValues,
        CancellationToken ct,
        string? customCode = null)
    {
        AuditReader.EnsureAuditEnabled(model);
        await AuditReader.EnsurePermissionAsync(async, model, context, IsSystem, SpoAuditPermission.Read, "Query", ct).ConfigureAwait(false);
        var pred = BuildAuditQueryPredicate(actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, customCode);
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        var entries = await TypedAsync(AuditReader.ReadEntriesAsync(
            async, model, conn, context, IsSystem, KeyTenant, pred,
            [new Frelis.SPO.Abstractions.Query.SpoOrdering(AuditTables.OccurredAt, true), new Frelis.SPO.Abstractions.Query.SpoOrdering(AuditTables.Id, true)],
            skip, take, includeValues, ct, this)).ConfigureAwait(false);
        await TypedAsync(AuditReader.RecordAuditSelfReadAsync(async, model, conn, ReadAuditTransaction, context, SystemReason,
            "audit-read: Query", entries.Count, ct, this)).ConfigureAwait(false);
        return entries;
    }

    internal async ValueTask<long> AuditQueryCountAsync(
        bool async,
        string? actor,
        SpoAuditKind? kind,
        Type? entityType,
        string? entityKey,
        Guid? transactionId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken ct,
        string? customCode = null)
    {
        AuditReader.EnsureAuditEnabled(model);
        await AuditReader.EnsurePermissionAsync(async, model, context, IsSystem, SpoAuditPermission.Read, "Query.Count", ct).ConfigureAwait(false);
        var pred = BuildAuditQueryPredicate(actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, customCode);
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditReader.VisibleCountAsync(async, model, conn, pred, context, IsSystem, ct, this)).ConfigureAwait(false);
    }

    private Frelis.SPO.Abstractions.Query.SpoPredicate? BuildAuditQueryPredicate(
        string? actor,
        SpoAuditKind? kind,
        Type? entityType,
        string? entityKey,
        Guid? transactionId,
        DateTime? fromUtc,
        DateTime? toUtc,
        string? customCode = null)
    {
        var pred = AuditReader.BuildScopePredicate(model, KeyTenant, context, IsSystem, hasCompanyColumn: true);
        void And(Frelis.SPO.Abstractions.Query.SpoPredicate p) =>
            pred = pred is null ? p : new Frelis.SPO.Abstractions.Query.SpoAndPredicate(pred, p);

        if (actor is not null)
            And(new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.Actor, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, actor));
        if (kind.HasValue)
            And(new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.Kind, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, (int)kind.Value));
        if (customCode is not null)
        {
            var exact = new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.Reason, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, customCode);
            var prefix = new Frelis.SPO.Abstractions.Query.SpoStringMatchPredicate(
                AuditTables.Reason,
                Frelis.SPO.Abstractions.Query.SpoStringMatchKind.StartsWith,
                customCode + AuditCustomEntries.CodeSeparator);
            And(new Frelis.SPO.Abstractions.Query.SpoOrPredicate(exact, prefix));
        }
        if (entityType is not null)
        {
            var info = model.FindEntity(entityType)
                ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, Core.Resources.CoreMessages.ObjectSpaceEntityNotInModel(entityType.Name));
            And(new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.EntityId, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, info.Metadata.Id.Value));
        }
        if (entityKey is not null)
            And(new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.EntityKey, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, entityKey));
        if (transactionId.HasValue)
            And(new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.TransactionId, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, transactionId.Value));
        if (fromUtc.HasValue)
            And(AuditTables.OccurredAtBoundary(Frelis.SPO.Abstractions.Query.SpoComparisonOperator.GreaterThanOrEqual, fromUtc.Value));
        if (toUtc.HasValue)
            And(AuditTables.OccurredAtBoundary(Frelis.SPO.Abstractions.Query.SpoComparisonOperator.LessThanOrEqual, toUtc.Value));
        return pred;
    }

    internal async ValueTask<IReadOnlyList<SpoAuditReadEntry>> AuditReadsOfAsync<T>(bool async, SpoKeyValue key, CancellationToken ct) where T : SPOLiteObject
    {
        RefuseAllTenants();
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, Core.Resources.CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).Name));
        var raw = key.ValueAt(0);
        var keyText = raw is Guid g ? g.ToString("D") : Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditReader.ReadsOfAsync(
            async, model, conn, ReadAuditTransaction, context, SystemReason, IsSystem, KeyTenant, info, keyText, ct, this)).ConfigureAwait(false);
    }

    internal async ValueTask<IReadOnlyList<SpoAuditEntry>> AuditDecryptAsync(bool async, IEnumerable<SpoAuditEntry> entries, CancellationToken ct)
    {
        RefuseAllTenants();
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditReader.DecryptAsync(
            async, model, conn, context, SystemReason, IsSystem, KeyTenant, entries, ct, this)).ConfigureAwait(false);
    }

    internal async ValueTask<SpoAuditPurgeResult> AuditPurgeAsync(bool async, DateTime olderThanUtc, CancellationToken ct)
    {
        AuditReader.EnsureAuditEnabled(model);
        AuditReader.EnsureSystem(IsSystem, "Purge");
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditPurge.PurgeAsync(async, model, conn, context, SystemReason, KeyTenant, olderThanUtc, ct)).ConfigureAwait(false);
    }

    internal async ValueTask<SpoAuditSealResult> AuditSealAsync(bool async, bool ignoreLag, CancellationToken ct)
    {
        AuditReader.EnsureAuditEnabled(model);
        AuditReader.EnsureSystem(IsSystem, "Seal");
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditSealer.SealAsync(async, model, conn, KeyTenant, ignoreLag, null, ct)).ConfigureAwait(false);
    }

    internal async ValueTask<SpoAuditVerifyReport> AuditVerifyAsync(bool async, DateTime? fromUtc, DateTime? toUtc, CancellationToken ct)
    {
        AuditReader.EnsureAuditEnabled(model);
        AuditReader.EnsureSystem(IsSystem, "Verify");
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditVerifier.VerifyAsync(async, model, conn, context, SystemReason, KeyTenant, fromUtc, toUtc, ct)).ConfigureAwait(false);
    }

    internal async ValueTask<SpoAuditSnapshot<T>?> AuditGetStateAtAsync<T>(bool async, T obj, DateTime atUtc, CancellationToken ct) where T : SPOLiteObject
    {
        RefuseAllTenants();
        ArgumentNullException.ThrowIfNull(obj);
        ObjectDisposedException.ThrowIf(disposed, this);
        AuditReader.EnsureAuditEnabled(model);
        await AuditReader.EnsurePermissionAsync(async, model, context, IsSystem, SpoAuditPermission.Read, "GetStateAt", ct).ConfigureAwait(false);
        if (!ReferenceEquals(obj.SpoOwner, this))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotTracked, Core.Resources.CoreMessages.ObjectSpaceNotTracked(obj.GetType().Name));
        var tracked = TrackedOf(obj);
        if (tracked.IsNew && !IsWrittenInBlock(obj))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotTracked, Core.Resources.CoreMessages.ObjectSpaceNotTracked(obj.GetType().Name));

        var info = tracked.Info;
        var keyText = AuditEntryBuilder.KeyTextOf(info, obj) ?? string.Empty;
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        return await TypedAsync(AuditReconstructor.GetStateAtAsync<T>(
            async, model, conn, context, SystemReason, IsSystem, KeyTenant, info, tracked.Key, keyText, atUtc, ct, this)).ConfigureAwait(false);
    }

    // Read through the ordinary tenant, company and field scope without changing the tracked object or firing load hooks.
    internal async ValueTask<IReadOnlyList<object?>?> ReadAuditSnapshotRowAsync(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct)
    {
        var stored = async
            ? await rowScope.ReadRowAsync(connection, info.Table, key, ct, includeDelayed: true).ConfigureAwait(false)
            : rowScope.ReadRow(connection, info.Table, key, includeDelayed: true);
        await OpenRowAsync(async, info, stored, ct).ConfigureAwait(false);
        return RowOf(info, stored);
    }

    internal async ValueTask AuditRevertAsync<T>(bool async, T obj, Guid transactionId, bool force, CancellationToken ct) where T : SPOLiteObject
    {
        RefuseAllTenants();
        ArgumentNullException.ThrowIfNull(obj);
        if (!ReferenceEquals(obj.SpoOwner, this))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotTracked, Core.Resources.CoreMessages.ObjectSpaceNotTracked(obj.GetType().Name));
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, Core.Resources.CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).Name));
        var keyText = AuditEntryBuilder.KeyTextOf(info, obj) ?? string.Empty;
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        await TypedAsync(AuditReconstructor.RevertAsync(
            async, model, conn, context, SystemReason, IsSystem, KeyTenant, info, obj, keyText, transactionId, force, ct, this)).ConfigureAwait(false);
    }

    internal void AuditWritePending(string code, string? message, SPOLiteObject? about)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        RefuseAllTenants();
        AuditReader.EnsureAuditEnabled(model);
        AuditCustomEntries.ValidateCode(code);
        var entry = BuildPendingCustom(code, message, about);
        AuditCustomEntries.Enqueue(this, in entry);
    }

    internal async ValueTask AuditWriteNowAsync(bool async, string code, string? message, SPOLiteObject? about, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        RefuseAllTenants();
        AuditReader.EnsureAuditEnabled(model);
        AuditCustomEntries.ValidateCode(code);
        var entry = BuildPendingCustom(code, message, about);
        var conn = await OpenForAuditAsync(async, ct).ConfigureAwait(false);
        var reasonText = AuditCustomEntries.FormatReason(entry.Code, entry.Message);
        await TypedAsync(AuditWriter.WriteAdminEntryAsync(
            async, model, conn, block?.Transaction, context, SystemReason,
            SpoAuditKind.Custom, entry.EntityId, entry.EntityName, entry.EntityKey, reasonText, ct, subjectCompany: entry.CompanyId)).ConfigureAwait(false);
    }

    internal async ValueTask AuditWriteSecurityEventAsync(SpoAuditKind kind, SPOLiteObject? about, CancellationToken cancellationToken,
        string? reason = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        RefuseAllTenants();
        if (!IsSystem)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, Core.Resources.CoreMessages.AuditAccessDenied(nameof(ISpoAudit.WriteSecurityEventAsync)));
        if (!AuditEntryBuilder.IsAuthenticationEvent(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        cancellationToken.ThrowIfCancellationRequested();
        if (model.AuditTable is null)
            return;
        var subject = AuthenticationSubject(kind, about);
        var conn = await OpenForAuditAsync(true, cancellationToken).ConfigureAwait(false);
        await TypedAsync(AuditWriter.WriteAdminEntryAsync(true, model, conn, block?.Transaction, context, SystemReason, kind,
            subject.EntityId, subject.EntityName, subject.EntityKey, reason ?? kind.ToString(), cancellationToken, subjectCompany: subject.CompanyId)).ConfigureAwait(false);
    }

    internal void AuditStageSecurityEvent(SpoAuditKind kind, SPOLiteObject trigger, SPOLiteObject? about)
    {
        RefuseAllTenants();
        ArgumentNullException.ThrowIfNull(trigger);
        if (kind is not ((>= SpoAuditKind.PasswordChanged and <= SpoAuditKind.SettingsChanged) or (>= SpoAuditKind.RecoveryCodeUsed and <= SpoAuditKind.PasskeyRegistered)
            or SpoAuditKind.PasskeyRemoved or SpoAuditKind.SecondFactorReset))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (model.AuditTable is null)
            return;
        if (remote is not null || IsNested || IsNonPersistent || RootSpace.userCode is not (UserCode.Server or UserCode.Passes)
            || !IsSecurityAuditTrigger(TrackedOf(trigger).Info.Metadata))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditAccessDenied, Core.Resources.CoreMessages.AuditAccessDenied(nameof(ISpoAudit.StageSecurityEvent)));

        var subject = about ?? trigger;
        AuthenticationSubject(kind, subject); // refuses a subject that is not a security object, at the staging call
        var events = stagedSecurityEvents ??= [];
        if (events.Any(item => ReferenceEquals(item.Trigger, trigger) && item.Kind == kind))
            return;
        // The subject is kept as an object: its key is read when the event is written, behind the statements of the save, so a
        // key the database generates is the committed one.
        events.Add(new StagedSecurityEvent(trigger, subject, kind));
    }

    private readonly record struct StagedSecurityEvent(SPOLiteObject Trigger, SPOLiteObject Subject, SpoAuditKind Kind);

    private AuditCustomEntries.PendingCustom AuthenticationSubject(SpoAuditKind kind, SPOLiteObject? about)
    {
        if (about is not null && (about is not SPOLiteObject<Guid>
            || model.FindEntity(about.GetType()) is not { } info || !IsSecurityAuditTrigger(info.Metadata)))
            throw new ArgumentException(Core.Resources.CoreMessages.AuditAccessDenied(nameof(ISpoAudit.WriteSecurityEventAsync)), nameof(about));
        return BuildPendingCustom(kind.ToString(), null, about);
    }

    private bool IsSecurityAuditTrigger(EntityMetadata metadata)
    {
        for (var current = metadata; ;)
        {
            if (current.SecurityRelevant)
                return true;
            if (current.Hierarchy is not { } hierarchy || model.FindEntity(hierarchy.ParentId.Value) is not { } parent)
                return false;
            current = parent.Metadata;
        }
    }

    private async ValueTask WriteStagedSecurityEventsAsync(bool async, ISpoTransaction transaction, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written, Guid? saveTransactionId, CancellationToken ct)
    {
        if (stagedSecurityEvents is not { } events || connection is null)
            return;
        var correlation = block is null ? (Guid?)null : block.AuditCorrelationId ??= SpoGuid.NewVersion7(model.TimeProvider);
        foreach (var (trigger, about, kind) in events)
        {
            if (!written.Any(item => ReferenceEquals(item.Tracked.Entity, trigger)))
                continue;
            // The subject was checked at staging. Resolve its company inside the running commit, without entering a second public call.
            var info = InfoFor(about.GetType());
            Guid? companyId = info.Table.CompanyColumn is not null
                ? await AuditCompanyOfAsync(async, info, about, ct).ConfigureAwait(false)
                : context?.CurrentCompanyId;
            var entry = new AuditWriter.SecurityEvent(kind, info.Metadata.Id.Value, info.Metadata.ClrName, AuditEntryBuilder.KeyTextOf(info, about),
                companyId, kind.ToString(), correlation, saveTransactionId, AuditCorrelationId);
            await AuditWriter.WriteSecurityEventInTransactionAsync(async, model, connection, transaction, context, SystemReason, entry, ct).ConfigureAwait(false);
        }
    }

    private AuditCustomEntries.PendingCustom BuildPendingCustom(string code, string? message, SPOLiteObject? about)
    {
        Guid? entityId = null;
        string? entityName = null;
        string? entityKey = null;
        Guid? companyId = context?.CurrentCompanyId;
        if (about is not null)
        {
            var info = model.FindEntity(about.GetType())
                ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, Core.Resources.CoreMessages.ObjectSpaceEntityNotInModel(about.GetType().Name));
            entityId = info.Metadata.Id.Value;
            entityName = info.Metadata.ClrName;
            entityKey = AuditEntryBuilder.KeyTextOf(info, about);
            if (info.Table.CompanyColumn is not null)
                companyId = GetCompanyOf(about);
        }
        return new AuditCustomEntries.PendingCustom(code, message, entityId, entityName, entityKey, companyId);
    }
}
