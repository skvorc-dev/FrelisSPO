using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Writes audit entries and value rows inside the save's transaction right before <c>COMMIT</c> (D-92, cards P1.F15.3 and P1.F15.4).
/// Any failure fails and rolls back the commit; a rolled-back commit leaves zero audit rows.
/// </summary>
internal static class AuditWriter
{
    internal readonly record struct ChangeItem(
        object? Entity,
        EntityInfo Info,
        long? NewVersion,
        Guid? CompanyId,
        SpoChangeOperation Operation,
        IReadOnlyList<AuditValueRecord>? Values,
        Guid? RelatedEntityId = null,
        string? RelatedEntityKey = null,
        SpoAuditKind? KindOverride = null,
        string? ReasonOverride = null,
        string? KeyText = null);

    internal readonly record struct LinkItem(
        SpoAuditKind Kind,
        EntityInfo FirstInfo,
        string? FirstKey,
        EntityInfo SecondInfo,
        string? SecondKey,
        Guid? CompanyId);

    internal static async ValueTask WriteChangesAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid? blockCorrelationId,
        IReadOnlyList<ChangeItem> changes,
        IReadOnlyList<LinkItem>? links,
        CancellationToken cancellationToken,
        IReadOnlyList<AuditCustomEntries.PendingCustom>? customEntries = null,
        string? commitReason = null,
        string? commitCorrelationId = null,
        Guid? saveTransactionId = null)
    {
        var hasCustom = customEntries is { Count: > 0 };
        if (model.AuditTable is not { } table || (changes.Count == 0 && (links is null || links.Count == 0) && !hasCustom))
            return;

        // D-92, card P1.F15.6: acting on behalf fails closed unless ISpoAuditAccess grants Impersonate (or system ObjectSpace).
        var (onBehalfId, onBehalf) = AuditEntryBuilder.OnBehalfOf(context);
        if ((onBehalf is not null || onBehalfId is not null) && context?.IsSystem != true)
        {
            if (!await AuditReader.HasPermissionAsync(async, model, context, false, SpoAuditPermission.Impersonate, cancellationToken).ConfigureAwait(false))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AuditImpersonationNotAllowed, Core.Resources.CoreMessages.AuditImpersonationNotAllowed());
        }

        // Fast check: skip allocating transaction id or actor text when no changed class, link, or custom entry is audited.
        var anyAudited = links is { Count: > 0 } || hasCustom;
        if (!anyAudited)
        {
            for (var i = 0; i < changes.Count; i++)
            {
                if (model.ResolveAuditLevel(changes[i].Info.Metadata) >= SpoAuditLevel.Changes)
                {
                    anyAudited = true;
                    break;
                }
            }
        }
        if (!anyAudited)
            return;

        var now = model.TimeProvider.GetUtcNow();
        var occurredAtUtc = WholeMicroseconds(now);
        var transactionId = saveTransactionId ?? SpoGuid.NewVersion7(model.TimeProvider, now);
        var tenantId = context?.TenantId ?? Guid.Empty;
        var actor = AuditEntryBuilder.ActorOf(context, systemReason);
        // Card P1.F26.47: what the ObjectSpace was given for its commits wins over the context's item and a block's id.
        var reason = commitReason ?? AuditEntryBuilder.ReasonOf(context);
        var correlationId = commitCorrelationId ?? AuditEntryBuilder.CorrelationOf(context, blockCorrelationId);
        var causationId = AuditEntryBuilder.CausationOf(context);
        var clientInfo = AuditEntryBuilder.ClientInfoOf(context, model.AuditOptions.CapturesClientInfo);
        var valueTable = model.AuditValueTable;

        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (model.ResolveAuditLevel(change.Info.Metadata) < SpoAuditLevel.Changes)
                continue;

            RequireCompany(change.Info, change.CompanyId);
            var entryId = SpoGuid.NewVersion7(model.TimeProvider, now);
            var kind = change.KindOverride ?? AuditEntryBuilder.MapOperation(change.Operation);
            var itemReason = change.ReasonOverride is not null
                ? AuditEntryBuilder.Sanitize(change.ReasonOverride, AuditTables.ReasonLength)
                : reason;
            var entityId = change.Info.Metadata.Id.Value;
            var entityName = change.Info.Metadata.ClrName;
            // A bulk call (card P1.F22.3) has no object: its entry carries the key text the statement returned.
            var entityKey = change.Entity is { } changed ? AuditEntryBuilder.KeyTextOf(change.Info, changed) : change.KeyText;
            var canonicalInput = new AuditCanonicalWriter.EntryInput(
                model.TenantMode,
                tenantId,
                entryId,
                model.CompanyMode ? change.CompanyId : null,
                occurredAtUtc,
                null,
                actor,
                onBehalfId,
                onBehalf,
                kind,
                entityId,
                entityName,
                entityKey,
                change.NewVersion,
                change.RelatedEntityId,
                change.RelatedEntityKey,
                transactionId,
                correlationId,
                causationId,
                itemReason,
                clientInfo);
            var entryHash = AuditHasher.ComputeEntryHash(in canonicalInput, change.Values);

            var row = AuditEntryBuilder.BuildRow(
                model.TenantMode,
                model.CompanyMode,
                tenantId,
                entryId,
                change.CompanyId,
                occurredAtUtc,
                actor,
                kind,
                entityId,
                entityName,
                entityKey,
                change.NewVersion,
                entryHash,
                transactionId,
                correlationId,
                itemReason,
                clientInfo,
                onBehalfId,
                onBehalf,
                change.RelatedEntityId,
                change.RelatedEntityKey,
                causationId);

            if (async)
                await connection.InsertAsync(transaction, table, row, cancellationToken).ConfigureAwait(false);
            else
                connection.Insert(transaction, table, row);

            if (valueTable is not null && change.Values is { Count: > 0 } values)
            {
                for (var v = 0; v < values.Count; v++)
                {
                    var valueRow = AuditEntryBuilder.BuildValueRow(
                        model.TenantMode,
                        tenantId,
                        SpoGuid.NewVersion7(model.TimeProvider, now),
                        entryId,
                        values[v]);

                    if (async)
                        await connection.InsertAsync(transaction, valueTable, valueRow, cancellationToken).ConfigureAwait(false);
                    else
                        connection.Insert(transaction, valueTable, valueRow);
                }
            }
        }

        if (links is { Count: > 0 })
        {
            for (var i = 0; i < links.Count; i++)
            {
                var link = links[i];
                RequireCompany(link.FirstInfo, link.CompanyId);
                RequireCompany(link.SecondInfo, link.CompanyId);
                var entryId = SpoGuid.NewVersion7(model.TimeProvider, now);
                var entityId = link.FirstInfo.Metadata.Id.Value;
                var entityName = link.FirstInfo.Metadata.ClrName;
                var entityKey = link.FirstKey;
                var relatedId = link.SecondInfo.Metadata.Id.Value;
                var relatedKey = link.SecondKey;

                var canonicalInput = new AuditCanonicalWriter.EntryInput(
                    model.TenantMode,
                    tenantId,
                    entryId,
                    model.CompanyMode ? link.CompanyId : null,
                    occurredAtUtc,
                    null,
                    actor,
                    onBehalfId,
                    onBehalf,
                    link.Kind,
                    entityId,
                    entityName,
                    entityKey,
                    null,
                    relatedId,
                    relatedKey,
                    transactionId,
                    correlationId,
                    causationId,
                    reason,
                    clientInfo);
                var entryHash = AuditHasher.ComputeEntryHash(in canonicalInput, null);

                var row = AuditEntryBuilder.BuildRow(
                    model.TenantMode,
                    model.CompanyMode,
                    tenantId,
                    entryId,
                    link.CompanyId,
                    occurredAtUtc,
                    actor,
                    link.Kind,
                    entityId,
                    entityName,
                    entityKey,
                    null,
                    entryHash,
                    transactionId,
                    correlationId,
                    reason,
                    clientInfo,
                    onBehalfId,
                    onBehalf,
                    relatedId,
                    relatedKey,
                    causationId);

                if (async)
                    await connection.InsertAsync(transaction, table, row, cancellationToken).ConfigureAwait(false);
                else
                    connection.Insert(transaction, table, row);
            }
        }

        if (customEntries is { Count: > 0 })
        {
            for (var i = 0; i < customEntries.Count; i++)
            {
                var custom = customEntries[i];
                var entryId = SpoGuid.NewVersion7(model.TimeProvider, now);
                var customReason = AuditCustomEntries.FormatReason(custom.Code, custom.Message);
                var companyId = model.CompanyMode ? custom.CompanyId : null;
                if (custom.EntityKey is not null && custom.EntityId is { } entityId && model.FindEntity(entityId) is { } info)
                    RequireCompany(info, companyId);

                var canonicalInput = new AuditCanonicalWriter.EntryInput(
                    model.TenantMode,
                    tenantId,
                    entryId,
                    companyId,
                    occurredAtUtc,
                    null,
                    actor,
                    onBehalfId,
                    onBehalf,
                    SpoAuditKind.Custom,
                    custom.EntityId,
                    custom.EntityName,
                    custom.EntityKey,
                    null,
                    null,
                    null,
                    transactionId,
                    correlationId,
                    causationId,
                    customReason,
                    clientInfo);
                var entryHash = AuditHasher.ComputeEntryHash(in canonicalInput, null);

                var row = AuditEntryBuilder.BuildRow(
                    model.TenantMode,
                    model.CompanyMode,
                    tenantId,
                    entryId,
                    companyId,
                    occurredAtUtc,
                    actor,
                    SpoAuditKind.Custom,
                    custom.EntityId,
                    custom.EntityName,
                    custom.EntityKey,
                    null,
                    entryHash,
                    transactionId,
                    correlationId,
                    customReason,
                    clientInfo,
                    onBehalfId,
                    onBehalf,
                    causationId: causationId);

                if (async)
                    await connection.InsertAsync(transaction, table, row, cancellationToken).ConfigureAwait(false);
                else
                    connection.Insert(transaction, table, row);
            }
        }
    }

    internal static DateTime WholeMicroseconds(DateTimeOffset utc)
    {
        var dt = utc.UtcDateTime;
        return new DateTime(dt.Ticks - (dt.Ticks % 10), DateTimeKind.Utc);
    }

    /// <summary>A security audit event (denied save or lock timeout) to write outside the failed transaction (card P1.F15.5).</summary>
    internal readonly record struct SecurityEvent(
        SpoAuditKind Kind,
        Guid EntityId,
        string EntityName,
        string? EntityKey,
        Guid? CompanyId,
        string? ReasonCode,
        Guid? BlockCorrelationId,
        Guid? TransactionId = null,
        string? CommitCorrelationId = null);

    /// <summary>
    /// Writes one security audit event on <paramref name="connection"/> after the save/block transaction has ended (card P1.F15.5).
    /// Never writes refused property values and never throws: any write failure is sent to <see cref="SpoModel.Trace"/> so the
    /// caller always receives the original <c>SpoAccessDeniedException</c> or <c>SpoLockTimeoutException</c>.
    /// </summary>
    internal static ValueTask WriteSecurityEventAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        in SecurityEvent ev) =>
        WriteSecurityEventsAsync(async, model, connection, context, systemReason, [ev]);

    internal static async ValueTask WriteSecurityEventsAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoExecutionContext? context,
        string? systemReason,
        IReadOnlyList<SecurityEvent> events)
    {
        if (model.AuditTable is not { } table || events.Count == 0)
            return;

        try
        {
            var now = model.TimeProvider.GetUtcNow();
            var occurredAtUtc = WholeMicroseconds(now);
            var tenantId = context?.TenantId ?? Guid.Empty;
            var actor = AuditEntryBuilder.ActorOf(context, systemReason);
            var clientInfo = AuditEntryBuilder.ClientInfoOf(context, model.AuditOptions.CapturesClientInfo);

            ISpoTransaction? tx = null;
            try
            {
                tx = async
                    ? await connection.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false)
                    : connection.BeginTransaction();

                for (var i = 0; i < events.Count; i++)
                    await InsertSecurityEventAsync(async, model, table, connection, tx, tenantId, actor, clientInfo, occurredAtUtc, now, context, events[i], CancellationToken.None).ConfigureAwait(false);

                if (async)
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                else
                    tx.Commit();
            }
            finally
            {
                if (tx is not null)
                {
                    if (async)
                        await tx.DisposeAsync().ConfigureAwait(false);
                    else
                        tx.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            model.Trace?.Error(Frelis.SPO.Core.Diagnostics.SpoTraceEvent.CommandFailed, null, ex.GetType());
        }
    }

    /// <summary>
    /// Writes one typed administration event inside <paramref name="transaction"/>, the transaction of the change it records. Unlike the
    /// events of a failed save, a write failure is not swallowed: it fails the save and the change rolls back with the event.
    /// </summary>
    internal static async ValueTask WriteSecurityEventInTransactionAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        ISpoExecutionContext? context,
        string? systemReason,
        SecurityEvent ev,
        CancellationToken cancellationToken)
    {
        if (model.AuditTable is not { } table)
            return;
        if (ev.EntityKey is not null && model.FindEntity(ev.EntityId) is { } info)
            RequireCompany(info, ev.CompanyId);

        var now = model.TimeProvider.GetUtcNow();
        await InsertSecurityEventAsync(async, model, table, connection, transaction, context?.TenantId ?? Guid.Empty,
            AuditEntryBuilder.ActorOf(context, systemReason), AuditEntryBuilder.ClientInfoOf(context, model.AuditOptions.CapturesClientInfo),
            WholeMicroseconds(now), now, context, ev, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask InsertSecurityEventAsync(
        bool async,
        SpoModel model,
        Frelis.SPO.Abstractions.Schema.SchemaTable table,
        ISpoConnection connection,
        ISpoTransaction tx,
        Guid tenantId,
        string actor,
        string? clientInfo,
        DateTime occurredAtUtc,
        DateTimeOffset now,
        ISpoExecutionContext? context,
        SecurityEvent ev,
        CancellationToken cancellationToken)
    {
        var entryId = SpoGuid.NewVersion7(model.TimeProvider, now);
        // A typed event written with its change shares the save's transaction id; a standalone event keeps its own.
        var transactionId = ev.TransactionId ?? SpoGuid.NewVersion7(model.TimeProvider, now);
        var correlationId = ev.CommitCorrelationId ?? AuditEntryBuilder.CorrelationOf(context, ev.BlockCorrelationId);
        var reason = AuditEntryBuilder.Sanitize(ev.ReasonCode, AuditTables.ReasonLength);

        var canonicalInput = new AuditCanonicalWriter.EntryInput(
            model.TenantMode,
            tenantId,
            entryId,
            model.CompanyMode ? ev.CompanyId : null,
            occurredAtUtc,
            null,
            actor,
            null,
            null,
            ev.Kind,
            ev.EntityId,
            ev.EntityName,
            ev.EntityKey,
            null,
            null,
            null,
            transactionId,
            correlationId,
            null,
            reason,
            clientInfo);
        var entryHash = AuditHasher.ComputeEntryHash(in canonicalInput, null);

        var row = AuditEntryBuilder.BuildRow(
            model.TenantMode,
            model.CompanyMode,
            tenantId,
            entryId,
            ev.CompanyId,
            occurredAtUtc,
            actor,
            ev.Kind,
            ev.EntityId,
            ev.EntityName,
            ev.EntityKey,
            null,
            entryHash,
            transactionId,
            correlationId,
            reason,
            clientInfo);

        if (async)
            await connection.InsertAsync(tx, table, row, cancellationToken).ConfigureAwait(false);
        else
            connection.Insert(tx, table, row);
    }

    private static void RequireCompany(EntityInfo info, Guid? company)
    {
        if (info.Table.CompanyColumn is not null && company is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(info.Table.Name));
    }

    internal static ValueTask<Guid?> WriteSubjectKeyDestroyedAsync(SpoModel model, ISpoConnection connection, ISpoTransaction transaction,
        ISpoExecutionContext? context, string? systemReason, EntityMetadata subject, string subjectKey, Guid? company,
        int destroyed, string reason, CancellationToken ct) =>
        WriteAdminEntryAsync(true, model, connection, transaction, context, systemReason, SpoAuditKind.KeyDestroyed,
            subject.Id.Value, subject.ClrName, subjectKey,
            FormattableString.Invariant($"keys_destroyed={destroyed} reason={reason}"), ct,
            companyIndependent: company is null, subjectCompany: company);

    /// <summary>
    /// Writes one administrative/system audit entry (<c>LevelChanged</c>, <c>NumberAdministration</c>, etc.)
    /// with <c>entry_hash</c> computed (D-92, card P1.F15.7). Uses <paramref name="transaction"/> if supplied, else opens a short transaction.
    /// </summary>
    internal static async ValueTask<Guid?> WriteAdminEntryAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? transaction,
        ISpoExecutionContext? context,
        string? systemReason,
        SpoAuditKind kind,
        Guid? entityId,
        string? entityName,
        string? entityKey,
        string? reasonText,
        CancellationToken cancellationToken,
        bool companyIndependent = false,
        Guid? subjectCompany = null,
        string? explicitCorrelation = null)
    {
        if (model.AuditTable is not { } table)
            return null;

        var now = model.TimeProvider.GetUtcNow();
        var occurredAtUtc = WholeMicroseconds(now);
        var tenantId = context?.TenantId ?? Guid.Empty;
        // An entry about a whole table (a raw write) belongs to no company: a reader of another company must find it too.
        var companyId = model.CompanyMode && !companyIndependent ? subjectCompany ?? context?.CurrentCompanyId : null;
        if (!companyIndependent && entityKey is not null && entityId is { } aboutId && model.FindEntity(aboutId) is { } info
            && (transaction is not null || kind == SpoAuditKind.Custom || AuditEntryBuilder.IsAuthenticationEvent(kind)))
            RequireCompany(info, companyId);
        var actor = AuditEntryBuilder.ActorOf(context, systemReason);
        var entryId = SpoGuid.NewVersion7(model.TimeProvider, now);
        var transactionId = SpoGuid.NewVersion7(model.TimeProvider, now);
        var correlationId = AuditEntryBuilder.Sanitize(explicitCorrelation, AuditTables.CorrelationLength)
            ?? AuditEntryBuilder.CorrelationOf(context, null);
        var causationId = AuditEntryBuilder.CausationOf(context);
        var reason = AuditEntryBuilder.Sanitize(reasonText, AuditTables.ReasonLength);
        var clientInfo = AuditEntryBuilder.ClientInfoOf(context, model.AuditOptions.CapturesClientInfo);

        var canonicalInput = new AuditCanonicalWriter.EntryInput(
            model.TenantMode,
            tenantId,
            entryId,
            companyId,
            occurredAtUtc,
            null,
            actor,
            null,
            null,
            kind,
            entityId,
            entityName,
            entityKey,
            null,
            null,
            null,
            transactionId,
            correlationId,
            causationId,
            reason,
            clientInfo);
        var row = AuditEntryBuilder.BuildAdminRow(in canonicalInput, model.CompanyMode);

        if (transaction is not null)
        {
            if (async)
                await connection.InsertAsync(transaction, table, row, cancellationToken).ConfigureAwait(false);
            else
                connection.Insert(transaction, table, row);
            return entryId;
        }

        ISpoTransaction? ownedTx = null;
        try
        {
            ownedTx = async
                ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : connection.BeginTransaction();
            if (async)
                await connection.InsertAsync(ownedTx, table, row, cancellationToken).ConfigureAwait(false);
            else
                connection.Insert(ownedTx, table, row);
            if (async)
                await ownedTx.CommitAsync(cancellationToken).ConfigureAwait(false);
            else
                ownedTx.Commit();
            return entryId;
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

    /// <summary>
    /// At data-layer activation, compares each persistent entity's resolved audit level against its last recorded
    /// <see cref="SpoAuditKind.LevelChanged"/> entry and writes a new entry whenever the level changed (D-92, card P1.F15.7).
    /// </summary>
    /// <remarks>
    /// A level belongs to the model, not to a tenant: in tenant mode the entries have the empty tenant id, one per class (card P1.AUDIT.LEVELS).
    /// What is to be written is read again inside the writing transaction, under the lock of that chain, so that of two instances
    /// starting together only one writes.
    /// </remarks>
    internal static async ValueTask RecordLevelChangesAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        CancellationToken cancellationToken)
    {
        if (model.AuditTable is not { } table)
            return;

        // Without a change nothing is locked and no transaction starts.
        if ((await ChangedLevelsAsync(async, model, connection, table, cancellationToken).ConfigureAwait(false)).Count == 0)
            return;

        ISpoTransaction? tx = null;
        try
        {
            tx = async
                ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : connection.BeginTransaction();
            if (connection is IAuditLockConnection lockConnection)
                await lockConnection.AcquireSealLockAsync(async, tx, Guid.Empty, cancellationToken).ConfigureAwait(false);

            var toWrite = await ChangedLevelsAsync(async, model, connection, table, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < toWrite.Count; i++)
            {
                var (eid, clrName, reason) = toWrite[i];
                await WriteAdminEntryAsync(
                    async, model, connection, tx, null, "activation",
                    SpoAuditKind.LevelChanged, eid, clrName, null, reason, cancellationToken).ConfigureAwait(false);
            }
            if (async)
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            else
                tx.Commit();
        }
        finally
        {
            if (tx is not null)
            {
                if (async)
                    await tx.DisposeAsync().ConfigureAwait(false);
                else
                    tx.Dispose();
            }
        }
    }

    private static async ValueTask<List<(Guid EntityId, string ClrName, string Reason)>> ChangedLevelsAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Frelis.SPO.Abstractions.Schema.SchemaTable table,
        CancellationToken cancellationToken)
    {
        // Read existing LevelChanged rows ordered by occurred_at ascending so the last one per entity_id wins.
        var query = new Frelis.SPO.Abstractions.Query.SpoQuery(
            table,
            LevelEntries(model),
            [new Frelis.SPO.Abstractions.Query.SpoOrdering(AuditTables.OccurredAt, false)],
            null,
            null);
        var existingRows = async
            ? await connection.QueryAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Query(query);

        var entityIdIdx = ColumnIndexOf(table, AuditTables.EntityId);
        var reasonIdx = ColumnIndexOf(table, AuditTables.Reason);
        var lastLevelByEntity = new Dictionary<Guid, string>();
        for (var i = 0; i < existingRows.Count; i++)
        {
            if (existingRows[i][entityIdIdx] is Guid eid && existingRows[i][reasonIdx] is string r)
                lastLevelByEntity[eid] = LevelOf(r);
        }

        var toWrite = new List<(Guid EntityId, string ClrName, string Reason)>();
        foreach (var entity in model.Entities)
        {
            if (!entity.IsPersistent)
                continue;
            var current = model.ResolveAuditLevel(entity).ToString();
            if (lastLevelByEntity.TryGetValue(entity.Id.Value, out var previous))
            {
                if (!string.Equals(previous, current, StringComparison.Ordinal))
                    toWrite.Add((entity.Id.Value, entity.ClrName, $"{previous} -> {current}"));
            }
            else if (model.ResolveAuditLevel(entity) >= SpoAuditLevel.Changes)
            {
                toWrite.Add((entity.Id.Value, entity.ClrName, $"None -> {current}"));
            }
        }

        return toWrite;
    }

    /// <summary>The level a <see cref="SpoAuditKind.LevelChanged"/> reason leaves its class at.</summary>
    internal static string LevelOf(string reason)
    {
        var arrow = reason.LastIndexOf(" -> ", StringComparison.Ordinal);
        return arrow >= 0 ? reason[(arrow + 4)..] : reason;
    }

    /// <summary>
    /// The level entries of the database. In tenant mode they are those with the empty tenant id, and no other entry of it: this is the one
    /// read that looks outside the tenant of an ObjectSpace.
    /// </summary>
    internal static Frelis.SPO.Abstractions.Query.SpoPredicate LevelEntries(SpoModel model)
    {
        Frelis.SPO.Abstractions.Query.SpoPredicate predicate = new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(
            AuditTables.Kind, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, (int)SpoAuditKind.LevelChanged);
        return model.TenantMode
            ? new Frelis.SPO.Abstractions.Query.SpoAndPredicate(
                new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(AuditTables.TenantId, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, Guid.Empty),
                predicate)
            : predicate;
    }

    private static int ColumnIndexOf(Frelis.SPO.Abstractions.Schema.SchemaTable table, string name)
    {
        for (var i = 0; i < table.Columns.Count; i++)
            if (string.Equals(table.Columns[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }
}
