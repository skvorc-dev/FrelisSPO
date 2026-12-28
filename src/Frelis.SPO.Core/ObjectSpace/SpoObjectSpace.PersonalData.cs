using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Erasing a data subject by destroying their key (D-93, card P1.F16.6), and destroying every key of a tenant. The keys become tombstones (the retired ones of the
// subject too), and the searchable hashes of the subject's personal values are set to NULL with one statement per table on the subject's path, in one transaction.
internal sealed partial class SpoObjectSpace
{
    /// <inheritdoc />
    public ISpoPersonalData PersonalData => new PersonalDataOperations(this); // no field: the state of an ObjectSpace stays small

    /// <summary>Optional seams for tests and later cards (P1.F17.2 / P1.F17.3c); zero instance fields on SpoObjectSpace.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpoObjectSpace, IExportAuditSink> exportAuditSinks = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpoObjectSpace, Func<CancellationToken, ValueTask>> eraseBeforeAuditHooks = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpoObjectSpace, Stack<string>> restrictionOverrides = new();

    internal string? CurrentRestrictionOverrideReason =>
        restrictionOverrides.TryGetValue(this, out var stack) && stack.Count > 0 ? stack.Peek() : null;

    internal IExportAuditSink? ExportAuditSink
    {
        get => exportAuditSinks.TryGetValue(this, out var sink) ? sink : null;
        set
        {
            if (value is null)
                exportAuditSinks.Remove(this);
            else
                exportAuditSinks.AddOrUpdate(this, value);
        }
    }

    internal Func<CancellationToken, ValueTask>? EraseBeforeAuditHook
    {
        get => eraseBeforeAuditHooks.TryGetValue(this, out var hook) ? hook : null;
        set
        {
            if (value is null)
                eraseBeforeAuditHooks.Remove(this);
            else
                eraseBeforeAuditHooks.AddOrUpdate(this, value);
        }
    }

    private sealed class PersonalDataOperations(SpoObjectSpace space) : ISpoPersonalData
    {
        public Task DestroySubjectKeyAsync(SPOLiteObject subject, string reason, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(subject);
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.DestroySubjectKeyCoreAsync(subject, reason, cancellationToken);
        }

        public Task<SpoSubjectExport> ExportSubjectAsync<T>(SpoKeyValue key, SpoSubjectExportOptions? options = null, CancellationToken cancellationToken = default)
            where T : SPOLiteObject
        {
            cancellationToken.ThrowIfCancellationRequested();
            return space.ExportSubjectHandleAsync<T>(async: true, key, options, cancellationToken);
        }

        public SpoSubjectExport ExportSubject<T>(SpoKeyValue key, SpoSubjectExportOptions? options = null)
            where T : SPOLiteObject =>
            space.ExportSubjectHandleAsync<T>(async: false, key, options, CancellationToken.None).GetAwaiter().GetResult();

        public Task ExportSubjectAsync<T>(SpoKeyValue key, SpoSubjectExportOptions? options, Stream destination, CancellationToken cancellationToken)
            where T : SPOLiteObject
        {
            ValidateExportDestination(destination);
            cancellationToken.ThrowIfCancellationRequested();
            return space.ExportSubjectCoreAsync<T>(async: true, key, options, destination, cancellationToken);
        }

        public void ExportSubject<T>(SpoKeyValue key, SpoSubjectExportOptions? options, Stream destination)
            where T : SPOLiteObject
        {
            ValidateExportDestination(destination);
            space.ExportSubjectCoreAsync<T>(async: false, key, options, destination, CancellationToken.None).GetAwaiter().GetResult();
        }

        private static void ValidateExportDestination(Stream destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (!destination.CanWrite)
                throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        }

        public ISpoRetentionPolicies Policies => new RetentionPolicyOperations(space);

        public Task<SpoSubjectEraseResult> EraseSubjectAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.EraseSubjectCoreAsync<T>(async: true, key, reason, cancellationToken);
        }

        public SpoSubjectEraseResult EraseSubject<T>(SpoKeyValue key, string reason)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            return space.EraseSubjectCoreAsync<T>(async: false, key, reason, CancellationToken.None).GetAwaiter().GetResult();
        }

        public Task<bool> RestrictSubjectAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.RestrictSubjectCoreAsync<T>(async: true, key, reason, cancellationToken);
        }

        public bool RestrictSubject<T>(SpoKeyValue key, string reason)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            return space.RestrictSubjectCoreAsync<T>(async: false, key, reason, CancellationToken.None).GetAwaiter().GetResult();
        }

        public Task<bool> LiftRestrictionAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.LiftRestrictionCoreAsync<T>(async: true, key, reason, cancellationToken);
        }

        public bool LiftRestriction<T>(SpoKeyValue key, string reason)
            where T : SPOLiteObject
        {
            ArgumentNullException.ThrowIfNull(reason);
            return space.LiftRestrictionCoreAsync<T>(async: false, key, reason, CancellationToken.None).GetAwaiter().GetResult();
        }

        public IDisposable OverrideRestriction(string reason)
        {
            ArgumentNullException.ThrowIfNull(reason);
            return space.BeginRestrictionOverride(reason);
        }

        public Task<SpoExpiredReport> FindExpiredAsync(DateOnly? asOf = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return space.FindExpiredCoreAsync(async: true, asOf, cancellationToken);
        }

        public SpoExpiredReport FindExpired(DateOnly? asOf = null) =>
            space.FindExpiredCoreAsync(async: false, asOf, CancellationToken.None).GetAwaiter().GetResult();

        public Task<SpoRetentionEraseResult> EraseExpiredAsync(IEnumerable<SpoExpiredItem> items, string reason, int batchSize = 100, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.EraseExpiredCoreAsync(async: true, items, reason, batchSize, cancellationToken);
        }

        public SpoRetentionEraseResult EraseExpired(IEnumerable<SpoExpiredItem> items, string reason, int batchSize = 100)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(reason);
            return space.EraseExpiredCoreAsync(async: false, items, reason, batchSize, CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    private sealed class RetentionPolicyOperations(SpoObjectSpace space) : ISpoRetentionPolicies
    {
        public Task<SpoRetentionPolicy> SetAsync(
            Guid? companyId,
            string purpose,
            SpoRetentionPeriod? retention,
            SpoLegalBasis? legalBasis,
            string? lawReference,
            DateOnly validFrom,
            string reason,
            string? backdate = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(purpose);
            ArgumentNullException.ThrowIfNull(reason);
            cancellationToken.ThrowIfCancellationRequested();
            return space.SetRetentionPolicyCoreAsync(true, companyId, purpose, retention, legalBasis, lawReference, validFrom, reason, backdate, cancellationToken);
        }

        public SpoRetentionPolicy Set(
            Guid? companyId,
            string purpose,
            SpoRetentionPeriod? retention,
            SpoLegalBasis? legalBasis,
            string? lawReference,
            DateOnly validFrom,
            string reason,
            string? backdate = null)
        {
            ArgumentNullException.ThrowIfNull(purpose);
            ArgumentNullException.ThrowIfNull(reason);
            return space.SetRetentionPolicyCoreAsync(false, companyId, purpose, retention, legalBasis, lawReference, validFrom, reason, backdate, CancellationToken.None).GetAwaiter().GetResult();
        }

        public Task<SpoEffectiveRetention> GetEffectiveAsync(Guid? companyId, string purpose, DateOnly date, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(purpose);
            cancellationToken.ThrowIfCancellationRequested();
            return space.GetEffectiveRetentionCoreAsync(true, companyId, purpose, date, cancellationToken);
        }

        public SpoEffectiveRetention GetEffective(Guid? companyId, string purpose, DateOnly date)
        {
            ArgumentNullException.ThrowIfNull(purpose);
            return space.GetEffectiveRetentionCoreAsync(false, companyId, purpose, date, CancellationToken.None).GetAwaiter().GetResult();
        }

        public Task<IReadOnlyList<SpoRetentionPolicy>> ListAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return space.ListRetentionPoliciesCoreAsync(true, cancellationToken);
        }

        public IReadOnlyList<SpoRetentionPolicy> List() =>
            space.ListRetentionPoliciesCoreAsync(false, CancellationToken.None).GetAwaiter().GetResult();

        public Task<SpoPolicyCheckReport> CheckAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return space.CheckRetentionPoliciesCoreAsync(true, cancellationToken);
        }

        public SpoPolicyCheckReport Check() =>
            space.CheckRetentionPoliciesCoreAsync(false, CancellationToken.None).GetAwaiter().GetResult();
    }

    private async Task<SpoRetentionPolicy> SetRetentionPolicyCoreAsync(
        bool async,
        Guid? companyId,
        string purpose,
        SpoRetentionPeriod? retention,
        SpoLegalBasis? legalBasis,
        string? lawReference,
        DateOnly validFrom,
        string reason,
        string? backdate,
        CancellationToken ct)
    {
        RefuseRemote("PersonalData.Policies.Set");
        RefuseNested("PersonalData.Policies.Set");
        RequirePersonalDataSystemSpace();
        var nested = Enter(CallKind.Change, "PersonalData.Policies.Set");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, async ? "PersonalData.Policies.SetAsync" : "PersonalData.Policies.Set").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct).ConfigureAwait(false);
            return await PolicyStore.SetAsync(
                async, model, connection, block?.Transaction, context, SystemReason, KeyTenant,
                companyId, purpose, retention, legalBasis, lawReference, validFrom, reason, backdate, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<SpoEffectiveRetention> GetEffectiveRetentionCoreAsync(bool async, Guid? companyId, string purpose, DateOnly date, CancellationToken ct)
    {
        RefuseRemote("PersonalData.Policies.GetEffective");
        RefuseNested("PersonalData.Policies.GetEffective");
        RequirePersonalDataSystemSpace();
        var nested = Enter(CallKind.Read, "PersonalData.Policies.GetEffective");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, async ? "PersonalData.Policies.GetEffectiveAsync" : "PersonalData.Policies.GetEffective").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct).ConfigureAwait(false);
            return await PolicyStore.GetEffectiveAsync(async, model, connection, KeyTenant, companyId, purpose, date, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<IReadOnlyList<SpoRetentionPolicy>> ListRetentionPoliciesCoreAsync(bool async, CancellationToken ct)
    {
        RefuseRemote("PersonalData.Policies.List");
        RefuseNested("PersonalData.Policies.List");
        RequirePersonalDataSystemSpace();
        var nested = Enter(CallKind.Read, "PersonalData.Policies.List");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, async ? "PersonalData.Policies.ListAsync" : "PersonalData.Policies.List").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct).ConfigureAwait(false);
            return await PolicyStore.ListAsync(async, model, connection, KeyTenant, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<SpoPolicyCheckReport> CheckRetentionPoliciesCoreAsync(bool async, CancellationToken ct)
    {
        RefuseRemote("PersonalData.Policies.Check");
        RefuseNested("PersonalData.Policies.Check");
        RequirePersonalDataSystemSpace();
        var nested = Enter(CallKind.Read, "PersonalData.Policies.Check");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, async ? "PersonalData.Policies.CheckAsync" : "PersonalData.Policies.Check").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct).ConfigureAwait(false);
            return await PolicyStore.CheckAsync(async, model, connection, KeyTenant, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<SpoSubjectExport> ExportSubjectHandleAsync<T>(bool async, SpoKeyValue key, SpoSubjectExportOptions? options, CancellationToken ct)
        where T : SPOLiteObject
    {
        var content = await ExportSubjectCoreAsync<T>(async, key, options, null, ct).ConfigureAwait(false);
        return SubjectExporter.CreateHandle(key, content);
    }

    private async Task<SubjectExportContent> ExportSubjectCoreAsync<T>(
        bool async, SpoKeyValue key, SpoSubjectExportOptions? options, Stream? destination, CancellationToken ct)
        where T : SPOLiteObject
    {
        RefuseRemote("PersonalData.ExportSubject");
        RequirePersonalDataSystemSpace();
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).FullName ?? typeof(T).Name));
        var settings = options ?? new SpoSubjectExportOptions();
        if (settings.IncludeFiles && destination is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectExportNeedsStream, CoreMessages.ObjectSpaceSubjectExportNeedsStream);

        SubjectExportContent? built = null;
        await ReadSubjectSetAsync(async, info, key, settings.MaxRows, async (set, conn, tx, grants, token) =>
        {
            built = SubjectExporter.Build(set, model.TimeProvider.GetUtcNow(), AttributeRetentionSource.Instance, KeyTombstoneSubjectStateSource.Instance);
            var reads = settings.IncludeReads
                ? await SubjectExportAudit.ReadAsync(async, model, conn, KeyTenant, set, settings.MaxRows, token).ConfigureAwait(false)
                : null;
            var files = await ReadSubjectExportFilesAsync(async, set, built.State, grants, settings, token).ConfigureAwait(false);
            built = built with { ReadHistory = reads, Files = files };

            await RecordSubjectExportAuditAsync(async, set, conn, tx, token).ConfigureAwait(false);
            if (ExportAuditSink is { } observer)
                await observer.RecordExportAsync(async, conn, tx, set.Subject, key, SystemReason, built.Rows.Count, built.Links.Count,
                    built.References.Count, token).ConfigureAwait(false);
            if (destination is not null)
                await SubjectExportJsonWriter.WriteCoreAsync(async, destination, built, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return built!; // The hook constructs it before the snapshot can commit.
    }

    private async ValueTask RecordSubjectExportAuditAsync(
        bool async, SubjectSet set, ISpoConnection conn, ISpoTransaction tx, CancellationToken ct)
    {
        var entity = set.Subject.Metadata;
        var keyText = BoundData.RowKeyText(set.Key.ValueAt(0)!);
        await AuditWriter.WriteAdminEntryAsync(async, model, conn, tx, context, SystemReason, SpoAuditKind.PrivacyExport, entity.Id.Value,
            entity.ClrName, keyText, SystemReason, ct, subjectCompany: set.CompanyId).ConfigureAwait(false);

        if (model.AuditReadTable is null)
            return;
        // A privacy export records its reads in this transaction even when the ordinary read logger uses a background channel.
        var cap = model.AuditOptions.ReadKeyProbeLimit;
        var entries = new List<ReadAuditRecord>();
        foreach (var group in set.RelatedRows.Prepend(set.OwnRow).GroupBy(row => (row.Entity,
            CompanyId: row.Entity.Table.CompanyColumn is not null ? row.CompanyId : (model.CompanyMode ? context?.CurrentCompanyId : null))))
        {
            var metadata = group.Key.Entity.Metadata;
            if (model.ResolveAuditLevel(metadata) < SpoAuditLevel.Reads)
                continue;
            var keys = group.Take(cap).Select(row => BoundData.RowKeyText(row.Key.ValueAt(0)!)).ToArray();
            entries.Add(ReadAuditRecorder.Prepare(model, context, SystemReason, metadata.Id.Value, metadata.ClrName,
                "privacy-export", group.Count(), keys, group.Key.CompanyId, explicitCompany: true));
        }
        await RecordReadAuditBatchAsync(async, conn, tx, null, entries, ct).ConfigureAwait(false);
    }

    private async Task<SpoSubjectEraseResult> EraseSubjectCoreAsync<T>(bool async, SpoKeyValue key, string reason, CancellationToken ct)
        where T : SPOLiteObject
    {
        RefuseRemote("PersonalData.EraseSubject");
        RefuseNested("PersonalData.EraseSubject");
        RequirePersonalDataSystemSpace();
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).FullName ?? typeof(T).Name));
        if (!info.Metadata.IsDataSubject && !IsDerivedFromDataSubject(info))
            throw new ArgumentException("The class is not marked as a data subject.", typeof(T).Name);
        if (key.Count != 1 || key.ValueAt(0) is not { } rowKey)
            throw new ArgumentException("A data subject key has one non-null value.", nameof(key));
        if (info.KeyColumns.Count != 1)
            throw new ArgumentException("A data subject must have a single-column key.", typeof(T).Name);

        var nested = Enter(CallKind.Change, "PersonalData.EraseSubject");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, async ? "PersonalData.EraseSubjectAsync" : "PersonalData.EraseSubject").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);

            // Verify subject exists (ignoring global filters and soft delete) and capture its scoped row company.
            var companyId = await VerifySubjectAndReadCompanyAsync(async, info, rowKey, ct);
            var rootEntityId = RootOf(info.Metadata).Value;
            var subjectKeyText = BoundData.RowKeyText(rowKey);
            var hashClearing = HashClearing(info, rowKey);
            if (hashClearing.Count > 0 && connection is not IBulkConnection)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "provider"));

            Checkpoint(ct);
            SpoSubjectEraseResult? result = null;
            try
            {
                await RunWriteAsync(async, async transaction =>
                {
                    result = await SubjectEraser.EraseInTransactionAsync(
                        async,
                        model,
                        connection,
                        transaction,
                        () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints),
                        new SpoLockWait(block?.LockWait ?? model.LockWait), Context, SystemReason,
                        KeyTenant,
                        companyId,
                        info.Metadata,
                        rootEntityId,
                        rowKey,
                        subjectKeyText,
                        hashClearing,
                        cleaned,
                        holder => TraceAs(SpoTraceOperation.Update, holder),
                        EraseBeforeAuditHook,
                        ct);
                    return 0;
                }, ct);
            }
            finally
            {
                TenantKeyChain?.Evict(KeyTenant);
                model.SubjectStateCache.Invalidate(KeyTenant);
            }

            if (!result!.AlreadyErased)
                ForgetCleanTrackedAfterErase();

            return result;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<bool> RestrictSubjectCoreAsync<T>(bool async, SpoKeyValue key, string reason, CancellationToken ct)
        where T : SPOLiteObject
    {
        RefuseRemote("PersonalData.RestrictSubject");
        RefuseNested("PersonalData.RestrictSubject");
        RequirePersonalDataSystemSpace();
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).FullName ?? typeof(T).Name));
        if (!info.Metadata.IsDataSubject && !IsDerivedFromDataSubject(info))
            throw new ArgumentException("The class is not marked as a data subject.", typeof(T).Name);
        if (key.Count != 1 || key.ValueAt(0) is not { } rowKey)
            throw new ArgumentException("A data subject key has one non-null value.", nameof(key));
        if (info.KeyColumns.Count != 1)
            throw new ArgumentException("A data subject must have a single-column key.", typeof(T).Name);

        var nested = Enter(CallKind.Change, "PersonalData.RestrictSubject");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, async ? "PersonalData.RestrictSubjectAsync" : "PersonalData.RestrictSubject").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);

            var companyId = await VerifySubjectAndReadCompanyAsync(async, info, rowKey, ct);
            var rootEntityId = RootOf(info.Metadata).Value;
            var subjectKeyText = BoundData.RowKeyText(rowKey);

            Checkpoint(ct);
            var restricted = false;
            try
            {
                await RunWriteAsync(async, async transaction =>
                {
                    restricted = await SubjectRestriction.RestrictInTransactionAsync(
                        async, model, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints),
                        new SpoLockWait(block?.LockWait ?? model.LockWait), Context, SystemReason,
                        KeyTenant, companyId, info.Metadata, rootEntityId, subjectKeyText, cleaned, ct);
                    return 0;
                }, ct);
            }
            finally
            {
                model.SubjectStateCache.Invalidate(KeyTenant);
            }
            return restricted;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<bool> LiftRestrictionCoreAsync<T>(bool async, SpoKeyValue key, string reason, CancellationToken ct)
        where T : SPOLiteObject
    {
        RefuseRemote("PersonalData.LiftRestriction");
        RefuseNested("PersonalData.LiftRestriction");
        RequirePersonalDataSystemSpace();
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).FullName ?? typeof(T).Name));
        if (!info.Metadata.IsDataSubject && !IsDerivedFromDataSubject(info))
            throw new ArgumentException("The class is not marked as a data subject.", typeof(T).Name);
        if (key.Count != 1 || key.ValueAt(0) is not { } rowKey)
            throw new ArgumentException("A data subject key has one non-null value.", nameof(key));
        if (info.KeyColumns.Count != 1)
            throw new ArgumentException("A data subject must have a single-column key.", typeof(T).Name);

        var nested = Enter(CallKind.Change, "PersonalData.LiftRestriction");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, async ? "PersonalData.LiftRestrictionAsync" : "PersonalData.LiftRestriction").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);

            var companyId = await VerifySubjectAndReadCompanyAsync(async, info, rowKey, ct);
            var rootEntityId = RootOf(info.Metadata).Value;
            var subjectKeyText = BoundData.RowKeyText(rowKey);

            Checkpoint(ct);
            var lifted = false;
            try
            {
                await RunWriteAsync(async, async transaction =>
                {
                    lifted = await SubjectRestriction.LiftInTransactionAsync(
                        async, model, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints),
                        new SpoLockWait(block?.LockWait ?? model.LockWait), Context, SystemReason,
                        KeyTenant, companyId, info.Metadata, rootEntityId, subjectKeyText, cleaned, ct);
                    return 0;
                }, ct);
            }
            finally
            {
                model.SubjectStateCache.Invalidate(KeyTenant);
            }
            return lifted;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private async ValueTask<Guid> VerifySubjectAndReadCompanyAsync(bool async, EntityInfo info, object rowKey, CancellationToken ct)
    {
        var stored = RowScope.StoredOf(info.Table);
        var keyCol = info.Table.Columns[info.KeyColumns[0]].Name;
        var companyCol = stored.CompanyColumn;
        SpoPredicate keyPred = new SpoComparisonPredicate(keyCol, SpoComparisonOperator.Equal, rowKey);
        if (info.Table.TypeFilter is { } typeFilter)
            keyPred = new SpoAndPredicate(typeFilter, keyPred);
        var where = rowScope.Where(info.Table, keyPred, filtered: false);
        IReadOnlyList<string> cols = companyCol is not null ? [keyCol, companyCol] : [keyCol];
        var lookup = new SpoQuery(stored, where, [], null, 1) { Columns = cols };
        var rows = async
            ? await connection.QueryAsync(lookup, ct)
            : connection.Query(lookup);
        if (rows.Count == 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectNotFound, CoreMessages.ObjectSpaceSubjectNotFound(info.Metadata.ClrName));
        if (companyCol is null)
            return Guid.Empty;
        return rows[0][1] is Guid c && c != Guid.Empty ? c
            : throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(stored.Name));
    }

    private IDisposable BeginRestrictionOverride(string reason)
    {
        RefuseRemote("PersonalData.OverrideRestriction");
        RefuseNested("PersonalData.OverrideRestriction");
        RequirePersonalDataSystemSpace();
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var stack = restrictionOverrides.GetOrCreateValue(this);
        stack.Push(cleaned);
        return new RestrictionOverrideScope(stack);
    }

    private sealed class RestrictionOverrideScope(Stack<string> stack) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            if (stack.Count > 0)
                stack.Pop();
        }
    }

    private async Task<SpoExpiredReport> FindExpiredCoreAsync(bool async, DateOnly? asOf, CancellationToken ct)
    {
        RefuseRemote("PersonalData.FindExpired");
        RefuseNested("PersonalData.FindExpired");
        RequirePersonalDataSystemSpace();
        var nested = Enter(CallKind.Read, "PersonalData.FindExpired");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, async ? "PersonalData.FindExpiredAsync" : "PersonalData.FindExpired").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            return await RetentionSearch.FindExpiredAsync(async, model, rowScope, connection, KeyTenant, asOf, ct);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task<SpoRetentionEraseResult> EraseExpiredCoreAsync(bool async, IEnumerable<SpoExpiredItem> items, string reason, int batchSize, CancellationToken ct)
    {
        RefuseRemote("PersonalData.EraseExpired");
        RefuseNested("PersonalData.EraseExpired");
        RequirePersonalDataSystemSpace();
        if (batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be at least 1.");
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var list = items as IReadOnlyList<SpoExpiredItem> ?? [.. items];
        if (list.Count == 0)
            return new SpoRetentionEraseResult(0, 0, 0, []);

        var nested = Enter(CallKind.Change, "PersonalData.EraseExpired");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, async ? "PersonalData.EraseExpiredAsync" : "PersonalData.EraseExpired").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            if (connection is not IBulkConnection)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused("PersonalData", "provider"));

            var overrideReason = CurrentRestrictionOverrideReason;
            int totalErased = 0, totalSkippedChanged = 0, totalSkippedRestricted = 0;
            var skippedItems = new List<SpoExpiredItem>();
            // Only versions this erasure wrote can carry across its batches. An independent write still fails the SQL version check.
            var changedByThisRun = new Dictionary<(string Entity, Guid? Company, object Key), RetentionEraser.RowErasure>();

            for (var offset = 0; offset < list.Count; offset += batchSize)
            {
                ct.ThrowIfCancellationRequested();
                var count = Math.Min(batchSize, list.Count - offset);
                var batch = new SpoExpiredItem[count];
                for (var i = 0; i < count; i++)
                    batch[i] = list[offset + i];

                int batchErased = 0, batchSkippedChanged = 0, batchSkippedRestricted = 0;
                await RunWriteAsync(async, async transaction =>
                {
                    var restrictedRows = await ReadRestrictedForWriteAsync(async, transaction, ct);
                    var restrictedSet = new HashSet<(string Entity, string SubjectKey)>();
                    foreach (var r in restrictedRows)
                        restrictedSet.Add((model.FindEntity(r.EntityId)?.Metadata.ClrName ?? r.EntityId.ToString("D"), r.SubjectKey));
                    (batchErased, batchSkippedChanged, batchSkippedRestricted) = await RetentionEraser.EraseBatchInTransactionAsync(
                        async, model, rowScope, connection, transaction, Context, SystemReason,
                        KeyTenant, batch, restrictedSet, overrideReason, cleaned, skippedItems, changedByThisRun, ct);
                    return batchErased;
                }, ct);

                totalErased += batchErased;
                totalSkippedChanged += batchSkippedChanged;
                totalSkippedRestricted += batchSkippedRestricted;
            }

            return new SpoRetentionEraseResult(totalErased, totalSkippedChanged, totalSkippedRestricted, skippedItems);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private ValueTask<List<SubjectStateRow>> ReadRestrictedForWriteAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
        => SubjectStateStore.ReadRestrictedForWriteAsync(async, model, connection, transaction,
            () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), KeyTenant, new SpoLockWait(block?.LockWait ?? model.LockWait), ct);

    private void ForgetCleanTrackedAfterErase()
    {
        if (map is null || map.Count == 0)
            return;
        List<Tracked>? toForget = null;
        foreach (var tracked in map.Values)
        {
            if (!tracked.IsNew && !tracked.PendingDelete && !tracked.PendingRestore && !tracked.Entity.SpoHasChanges)
                (toForget ??= []).Add(tracked);
        }
        if (toForget is null)
            return;
        foreach (var tracked in toForget)
            Forget(tracked);
    }

    private async Task DestroySubjectKeyCoreAsync(SPOLiteObject subject, string reason, CancellationToken ct)
    {
        RefuseRemote("PersonalData.DestroySubjectKey");
        RefuseNested("PersonalData.DestroySubjectKey");
        // A system ObjectSpace limited to some companies or without a single tenant cannot promise complete results.
        RequirePersonalDataSystemSpace();
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        var chain = TenantKeyChain ?? throw new InvalidOperationException("Erasing a subject needs a tenant key provider.");
        var nested = Enter(CallKind.Change, "PersonalData.DestroySubjectKey");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, true, "PersonalData.DestroySubjectKeyAsync").ConfigureAwait(false);
            await EnsureOpenAsync(true, ct);
            var tracked = TrackedOf(subject);
            if (tracked.IsNew)
                throw new ArgumentException("The subject is not saved yet.", nameof(subject));
            var info = tracked.Info;
            if (!info.Metadata.IsDataSubject)
                throw new ArgumentException("The object is not of a class marked as a data subject.", nameof(subject));
            var rowKey = tracked.Key.ValueAt(0);
            var owner = KeyStore.Slot.Person(RootOf(info.Metadata), rowKey, Guid.Empty).Owner;
            var clearing = HashClearing(info, rowKey);
            if (clearing.Count > 0 && connection is not IBulkConnection)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "provider"));

            Checkpoint(ct);
            trace?.Set(SpoTraceOperation.Update, model.KeyTable!.Name);
            try
            {
                await RunWriteAsync(true, async transaction =>
                {
                    var destroyed = await chain.DestroyOwnerKeysAsync(true, connection, transaction,
                        () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), KeyTenant, KeyKind.Person, owner, cleaned, ct);
                    foreach (var (holder, command) in clearing)
                    {
                        Checkpoint(ct);
                        TraceAs(SpoTraceOperation.Update, holder);
                        await ((IBulkConnection)connection).ExecuteBulkAsync(transaction, command, ct);
                    }
                    if (destroyed > 0 && model.AuditTable is not null && model.ResolveAuditLevel(info.Metadata) >= SpoAuditLevel.Changes)
                    {
                        var company = info.Table.CompanyColumn is null ? Guid.Empty
                            : await VerifySubjectAndReadCompanyAsync(true, info, rowKey, ct).ConfigureAwait(false);
                        await AuditWriter.WriteSubjectKeyDestroyedAsync(model, connection, transaction, Context, SystemReason,
                            info.Metadata, BoundData.RowKeyText(rowKey), company == Guid.Empty ? null : company, destroyed,
                            cleaned, ct).ConfigureAwait(false);
                    }
                    return 0;
                }, ct);
            }
            finally
            {
                chain.Evict(KeyTenant);
            }
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <summary>Destroys every key of the tenant (see <see cref="ISpoKeyMaintenance.DestroyTenantKeysAsync"/>).</summary>
    internal async Task<int> DestroyTenantKeysAsync(string reason, CancellationToken ct)
    {
        var chain = TenantKeyChain ?? throw new InvalidOperationException("Key maintenance needs a tenant key provider.");
        var nested = Enter(CallKind.Change, "DestroyTenantKeys");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, true, "DestroyTenantKeysAsync").ConfigureAwait(false);
            await EnsureOpenAsync(true, ct);
            Checkpoint(ct);
            trace?.Set(SpoTraceOperation.Update, model.KeyTable!.Name);
            var destroyed = 0;
            try
            {
                await RunWriteAsync(true, async transaction =>
                {
                    destroyed = await chain.DestroyAllKeysAsync(true, connection, transaction,
                        () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), KeyTenant, reason, ct);
                    if (destroyed > 0 && AuditsKeyMaintenance)
                    {
                        var reasonText = FormattableString.Invariant($"keys_destroyed={destroyed} reason={reason}");
                        // No execution context puts tenant administration in the model-wide audit trail.
                        await AuditWriter.WriteAdminEntryAsync(true, model, connection, transaction, null, SystemReason,
                            SpoAuditKind.KeyDestroyed, null, null, KeyTenant.ToString("D"), reasonText, ct,
                            companyIndependent: true).ConfigureAwait(false);
                    }
                    return destroyed;
                }, ct);
            }
            finally
            {
                chain.Evict(KeyTenant);
            }
            return destroyed;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    // One statement per table (and path) that holds searchable personal values of the subject: the hash columns of the values that are not retained become NULL.
    private List<(EntityInfo Holder, BulkCommand Command)> HashClearing(EntityInfo subjectInfo, object rowKey)
    {
        var subjectRoot = RootOf(subjectInfo.Metadata);
        var groups = new Dictionary<(EntityInfo Holder, string Path), (IReadOnlyList<int> Path, List<BulkAssignment> Sets)>();
        foreach (var holder in model.ProtectedEntities)
        {
            foreach (var column in holder.Protected)
            {
                if (column.HashColumn is not { } hash || !column.Protection.IsPersonalData || column.Protection.Retain || column.SubjectPath is not { } path)
                    continue;
                if (PathTarget(holder, path) is not { } target || RootOf(target.Metadata) != subjectRoot)
                    continue;
                var key = (holder, string.Join(',', path));
                if (!groups.TryGetValue(key, out var group))
                    groups[key] = group = (path, []);
                group.Sets.Add(new BulkAssignment(hash, new BulkConstant(null)));
            }
        }
        var commands = new List<(EntityInfo, BulkCommand)>();
        foreach (var ((holder, _), (path, sets)) in groups)
        {
            var where = rowScope.Where(holder.Table, SubjectCondition(holder, path, 0, rowKey), filtered: false);
            commands.Add((holder, new BulkCommand(holder.Table.StoredTable ?? holder.Table, where, sets, [])));
        }
        return commands;
    }

    // The class a path of references from a holder ends at: the holder itself for an empty path.
    private EntityInfo? PathTarget(EntityInfo holder, IReadOnlyList<int> path)
    {
        var current = holder;
        foreach (var number in path)
        {
            var association = current.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1
                && a.ForeignKeyFieldNumbers[0] == number);
            if (association is null || model.FindEntity(association.TargetClrType) is not { } next)
                return null;
            current = next;
        }
        return current;
    }

    private void RequirePersonalDataSystemSpace()
    {
        if (!IsSystem
            || (model.CompanyMode && Context.ActiveCompanyIds.Count > 0)
            || (model.TenantMode && (Context is SpoExecutionContext { AllTenants: true } || Context.TenantId is null || Context.TenantId == Guid.Empty)))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, CoreMessages.ObjectSpacePersonalDataNeedsSystemSpace);
    }

    // The rows of the holder that belong to the subject: its own key, or the reference on the path equal to the key, through one subquery per further hop.
    private SpoPredicate SubjectCondition(EntityInfo holder, IReadOnlyList<int> path, int hop, object rowKey, bool filtered = false)
    {
        if (path.Count == 0)
            return new SpoComparisonPredicate(holder.Table.Columns[holder.KeyColumns[0]].Name, SpoComparisonOperator.Equal, rowKey);
        var foreignKey = holder.Table.Columns[holder.FindColumnByNumber(path[hop])].Name;
        if (hop == path.Count - 1)
            return new SpoComparisonPredicate(foreignKey, SpoComparisonOperator.Equal, rowKey);
        var next = PathTarget(holder, [path[hop]])!; // safe: the path was resolved already
        var nextCond = SubjectCondition(next, path, hop + 1, rowKey, filtered);
        if (next.Table.TypeFilter is { } typeFilter)
            nextCond = new SpoAndPredicate(typeFilter, nextCond);
        var inner = rowScope.Where(next.Table, nextCond, filtered: filtered);
        return new SpoSubqueryPredicate(foreignKey, RowScope.StoredOf(next.Table), next.Table.Columns[next.KeyColumns[0]].Name, inner);
    }
}
