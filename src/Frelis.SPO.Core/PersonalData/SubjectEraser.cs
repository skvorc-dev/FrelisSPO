using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Final subject erasure inside a single transaction (D-94, card P1.F17.4a): sets <c>Erased</c> state (overriding any restriction),
/// destroys the subject's keys and clears non-retained search hashes (step F16), and writes a <c>PrivacyErase</c> audit entry.
/// Rows and foreign keys stay intact.
/// </summary>
internal static class SubjectEraser
{
    internal static async ValueTask<SpoSubjectEraseResult> EraseInTransactionAsync(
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
        object rowKey,
        string subjectKeyText,
        IReadOnlyList<(EntityInfo Holder, BulkCommand Command)> hashClearing,
        string cleanedReason,
        Action<EntityInfo>? traceHolder,
        Func<CancellationToken, ValueTask>? beforeAuditHook,
        CancellationToken cancellationToken)
    {
        var version = await SubjectStateStore.LockVersionAsync(async, model, connection, transaction, savepoint,
            tenantId, SpoLockMode.Exclusive, wait, cancellationToken).ConfigureAwait(false);
        var existing = await SubjectStateStore.FindStateBySubjectAsync(
            async,
            model,
            connection,
            tenantId,
            rootEntityId,
            subjectKeyText,
            cancellationToken).ConfigureAwait(false);
        if (existing is { State: SubjectStateKind.Erased })
            return new SpoSubjectEraseResult(AlreadyErased: true, KeysDestroyed: 0, HashStatementsRun: 0, ErasedAtUtc: existing.ChangedAtUtc);

        var erasedAt = TruncateToMicroseconds(model.TimeProvider.GetUtcNow().UtcDateTime);
        var actor = Truncate(AuditEntryBuilder.ActorOf(context, systemReason), PersonalDataTables.ActorMaxLength);
        var stateCompany = existing?.CompanyId ?? companyId;

        await SubjectStateStore.SetStateAsync(
            async,
            model,
            connection,
            transaction,
            tenantId,
            stateCompany,
            rootEntityId,
            subjectKeyText,
            SubjectStateKind.Erased,
            version,
            erasedAt,
            actor,
            cleanedReason,
            cancellationToken).ConfigureAwait(false);

        var keysDestroyed = 0;
        if (model.TenantKeys is { } chain)
        {
            var owner = KeyStore.Slot.Person(new EntityId(rootEntityId), rowKey, Guid.Empty).Owner;
            keysDestroyed = await chain.DestroyOwnerKeysAsync(
                async,
                connection,
                transaction,
                savepoint,
                tenantId,
                KeyKind.Person,
                owner,
                cleanedReason,
                cancellationToken).ConfigureAwait(false);
        }

        var hashStatements = 0;
        if (hashClearing.Count > 0)
        {
            var bulk = (IBulkConnection)connection;
            foreach (var (holder, command) in hashClearing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                traceHolder?.Invoke(holder);
                if (async)
                    await bulk.ExecuteBulkAsync(transaction, command, cancellationToken).ConfigureAwait(false);
                else
                    bulk.ExecuteBulk(transaction, command);
                hashStatements++;
            }
        }

        if (beforeAuditHook is not null)
            await beforeAuditHook(cancellationToken).ConfigureAwait(false);

        await AuditWriter.WriteAdminEntryAsync(
            async,
            model,
            connection,
            transaction,
            context,
            systemReason,
            SpoAuditKind.PrivacyErase,
            subjectMetadata.Id.Value,
            subjectMetadata.ClrName,
            subjectKeyText,
            cleanedReason,
            cancellationToken,
            subjectCompany: companyId == Guid.Empty ? null : companyId).ConfigureAwait(false);

        return new SpoSubjectEraseResult(
            AlreadyErased: false,
            KeysDestroyed: keysDestroyed,
            HashStatementsRun: hashStatements,
            ErasedAtUtc: erasedAt);
    }

    private static DateTime TruncateToMicroseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;
}
