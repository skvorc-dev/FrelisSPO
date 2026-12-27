using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Records level <see cref="SpoAuditLevel.Reads"/> entries into <c>spo_audit_read</c> and <c>spo_audit_read_key</c>
/// (D-92, cards P1.F15.8 and P1.F15.9).
/// </summary>
internal static class ReadAuditRecorder
{
    internal static ValueTask RecordAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ReadAuditChannel? logChannel,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid entityId,
        string entityName,
        string? filterText,
        int rowCount,
        IReadOnlyList<string>? returnedKeys,
        CancellationToken cancellationToken,
        SpoObjectSpace? owner = null,
        Guid? companyId = null,
        bool explicitCompany = false)
    {
        if (model.AuditReadTable is null)
            return ValueTask.CompletedTask;

        var record = Prepare(model, context, systemReason, entityId, entityName, filterText, rowCount, returnedKeys, companyId, explicitCompany);
        return RecordPreparedAsync(async, model, connection, activeTransaction, logChannel, record, cancellationToken, owner);
    }

    internal static ReadAuditRecord Prepare(
        SpoModel model,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid entityId,
        string entityName,
        string? filterText,
        int rowCount,
        IReadOnlyList<string>? returnedKeys,
        Guid? companyId = null,
        bool explicitCompany = false)
    {
        var now = model.TimeProvider.GetUtcNow();
        var occurredAtUtc = AuditWriter.WholeMicroseconds(now);
        var cap = model.AuditOptions.ReadKeyCapValue;
        var truncated = false;
        IReadOnlyList<string>? cappedKeys = returnedKeys;
        if (returnedKeys is not null && returnedKeys.Count > cap)
        {
            truncated = true;
            var slice = new string[cap];
            for (var i = 0; i < cap; i++)
                slice[i] = returnedKeys[i];
            cappedKeys = slice;
        }

        return new ReadAuditRecord(
            Id: model.AuditOptions.FailureMode == SpoAuditFailure.Block ? SpoGuid.NewVersion7(model.TimeProvider, now) : Guid.Empty,
            TenantId: context?.TenantId ?? Guid.Empty,
            CompanyId: model.CompanyMode ? (explicitCompany ? companyId : context?.CurrentCompanyId) : null,
            OccurredAtUtc: occurredAtUtc,
            ActorId: null,
            Actor: AuditEntryBuilder.ActorOf(context, systemReason),
            EntityId: entityId,
            EntityName: entityName,
            FilterText: filterText,
            RowCount: rowCount,
            Truncated: truncated,
            Keys: cappedKeys,
            CorrelationId: AuditEntryBuilder.CorrelationOf(context, null),
            ClientInfo: AuditEntryBuilder.ClientInfoOf(context, model.AuditOptions.CapturesClientInfo));
    }

    internal static ValueTask RecordPreparedAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ReadAuditChannel? logChannel,
        ReadAuditRecord record,
        CancellationToken cancellationToken,
        SpoObjectSpace? owner)
    {
        if (model.AuditOptions.FailureMode == SpoAuditFailure.Log && logChannel is not null)
        {
            logChannel.Enqueue(in record);
            return ValueTask.CompletedTask;
        }

        // Block mode (default, fail closed): a failed write leaves a record owed on the ObjectSpace.
        if (model.AuditOptions.FailureMode == SpoAuditFailure.Block && owner is not null)
            return owner.WriteReadAuditAsync(async, connection, activeTransaction, record, cancellationToken);
        return WriteOneAsync(async, model, connection, activeTransaction, record, cancellationToken);
    }

    internal static void WriteBatchSync(SpoModel model, ISpoConnection connection, IReadOnlyList<ReadAuditRecord> records)
    {
        if (model.AuditReadTable is not { } readTable || records.Count == 0)
            return;
        var keyTable = model.AuditReadKeyTable;
        using var tx = connection.BeginTransaction();
        for (var i = 0; i < records.Count; i++)
            InsertRecordSync(model, connection, tx, readTable, keyTable, records[i]);
        tx.Commit();
    }

    internal static async ValueTask WriteOneAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? activeTransaction,
        ReadAuditRecord record,
        CancellationToken cancellationToken,
        bool retry = false)
    {
        if (model.AuditReadTable is not { } readTable)
            return;
        var keyTable = model.AuditReadKeyTable;

        if (activeTransaction is not null)
        {
            if (!retry || !await ExistsAsync(async, model, connection, readTable, record, cancellationToken).ConfigureAwait(false))
                await InsertRecordAsync(async, model, connection, activeTransaction, readTable, keyTable, record, cancellationToken).ConfigureAwait(false);
            return;
        }

        ISpoTransaction? ownedTx = null;
        try
        {
            ownedTx = async
                ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : connection.BeginTransaction();
            if (!retry || !await ExistsAsync(async, model, connection, readTable, record, cancellationToken).ConfigureAwait(false))
                await InsertRecordAsync(async, model, connection, ownedTx, readTable, keyTable, record, cancellationToken).ConfigureAwait(false);
            if (async)
                await ownedTx.CommitAsync(cancellationToken).ConfigureAwait(false);
            else
                ownedTx.Commit();
        }
        finally
        {
            if (ownedTx is not null)
            {
                if (async)
                    await ownedTx.DisposeAsync().ConfigureAwait(false);
                else
                    ownedTx.Dispose();
            }
        }
    }

    // A previous attempt can have committed before its acknowledgement failed. The complete header and keys are inserted
    // atomically, so a header with the original ID in this transaction means that entry is already present.
    private static async ValueTask<bool> ExistsAsync(
        bool async, SpoModel model, ISpoConnection connection, Frelis.SPO.Abstractions.Schema.SchemaTable table,
        ReadAuditRecord record, CancellationToken ct)
    {
        SpoPredicate predicate = new SpoComparisonPredicate(AuditTables.Id, SpoComparisonOperator.Equal, record.Id);
        if (model.TenantMode)
            predicate = new SpoAndPredicate(predicate, new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, record.TenantId));
        var query = new SpoQuery(table, predicate, [], null, null);
        return async
            ? await connection.AnyAsync(query, ct).ConfigureAwait(false)
            : connection.Any(query);
    }

    private static async ValueTask InsertRecordAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction tx,
        Frelis.SPO.Abstractions.Schema.SchemaTable readTable,
        Frelis.SPO.Abstractions.Schema.SchemaTable? keyTable,
        ReadAuditRecord record,
        CancellationToken cancellationToken)
    {
        var now = model.TimeProvider.GetUtcNow();
        var readId = record.Id == Guid.Empty ? SpoGuid.NewVersion7(model.TimeProvider, now) : record.Id;
        var readRow = BuildReadRow(model.TenantMode, model.CompanyMode, readId, in record);
        if (async)
            await connection.InsertAsync(tx, readTable, readRow, cancellationToken).ConfigureAwait(false);
        else
            connection.Insert(tx, readTable, readRow);

        if (keyTable is not null && record.Keys is { Count: > 0 } keys)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                var keyRow = BuildReadKeyRow(model.TenantMode, record.TenantId, SpoGuid.NewVersion7(model.TimeProvider, now), readId, record.EntityId, keys[i], record.OccurredAtUtc);
                if (async)
                    await connection.InsertAsync(tx, keyTable, keyRow, cancellationToken).ConfigureAwait(false);
                else
                    connection.Insert(tx, keyTable, keyRow);
            }
        }
    }

    private static void InsertRecordSync(
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction tx,
        Frelis.SPO.Abstractions.Schema.SchemaTable readTable,
        Frelis.SPO.Abstractions.Schema.SchemaTable? keyTable,
        in ReadAuditRecord record)
    {
        var now = model.TimeProvider.GetUtcNow();
        var readId = SpoGuid.NewVersion7(model.TimeProvider, now);
        connection.Insert(tx, readTable, BuildReadRow(model.TenantMode, model.CompanyMode, readId, in record));

        if (keyTable is not null && record.Keys is { Count: > 0 } keys)
        {
            for (var i = 0; i < keys.Count; i++)
                connection.Insert(tx, keyTable, BuildReadKeyRow(model.TenantMode, record.TenantId, SpoGuid.NewVersion7(model.TimeProvider, now), readId, record.EntityId, keys[i], record.OccurredAtUtc));
        }
    }

    private static object?[] BuildReadRow(bool tenantMode, bool companyMode, Guid readId, in ReadAuditRecord record)
    {
        var values = new List<object?>(13);
        if (tenantMode)
            values.Add(record.TenantId);
        values.Add(readId);
        if (companyMode)
            values.Add(record.CompanyId);
        values.Add(record.OccurredAtUtc);
        values.Add(record.ActorId);
        values.Add(record.Actor);
        values.Add(record.EntityId);
        values.Add(record.EntityName);
        values.Add(record.FilterText);
        values.Add(record.RowCount);
        values.Add(record.Truncated);
        values.Add(record.CorrelationId);
        values.Add(record.ClientInfo);
        return values.ToArray();
    }

    private static object?[] BuildReadKeyRow(bool tenantMode, Guid tenantId, Guid id, Guid readId, Guid entityId, string entityKey, DateTime occurredAtUtc)
    {
        var values = new List<object?>(6);
        if (tenantMode)
            values.Add(tenantId);
        values.Add(id);
        values.Add(readId);
        values.Add(entityId);
        values.Add(entityKey.Length <= AuditTables.EntityKeyLength ? entityKey : entityKey[..AuditTables.EntityKeyLength]);
        values.Add(occurredAtUtc);
        return values.ToArray();
    }
}
