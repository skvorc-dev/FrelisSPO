using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>Stored processing state of a data subject in <c>spo_subject_state</c> (D-94, card P1.F17.2).</summary>
internal enum SubjectStateKind
{
    /// <summary>Per-tenant version counter sentinel row (entity_id = Guid.Empty, subject_key = "").</summary>
    VersionSentinel = 0,

    /// <summary>Subject processing is restricted; writes to the subject's rows are blocked.</summary>
    Restricted = 1,

    /// <summary>Subject personal data has been erased.</summary>
    Erased = 2,
}

/// <summary>One row read from <c>spo_subject_state</c>.</summary>
internal sealed record SubjectStateRow(
    Guid TenantId,
    Guid CompanyId,
    Guid EntityId,
    string SubjectKey,
    SubjectStateKind State,
    DateTime ChangedAtUtc,
    string? ChangedBy,
    string Reason,
    long StateVersion);

/// <summary>
/// Tenant-isolated store for <c>spo_subject_state</c> and the per-tenant <c>state_version</c> counter (D-94, card P1.F17.2).
/// </summary>
internal static class SubjectStateStore
{
    private const string SentinelReason = "state-version";

    /// <summary>Reads the per-tenant <c>state_version</c> counter (0 when no subject has ever been restricted or erased).</summary>
    internal static async ValueTask<long> ReadStateVersionAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (model.SubjectStateTable is not { } table)
            return 0;

        var key = VersionKey(tenantId);
        var row = async
            ? await connection.ReadRowAsync(table, key, cancellationToken).ConfigureAwait(false)
            : connection.ReadRow(table, key);
        return row is null ? 0 : VersionOf(row);
    }

    /// <summary>Holds the tenant's processing state stable through a bulk write or one retention batch.</summary>
    internal static async ValueTask<List<SubjectStateRow>> ReadRestrictedForWriteAsync(bool async, SpoModel model,
        ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId, SpoLockWait wait,
        CancellationToken ct)
    {
        if (model.SubjectStateTable is null)
            return [];
        if (!RowLocks(model, connection).WriteTransactionSerializesWriters)
            await LockVersionAsync(async, model, connection, transaction, savepoint, tenantId, SpoLockMode.Shared, wait, ct).ConfigureAwait(false);
        return await ReadTenantStatesAsync(async, model, connection, tenantId, SubjectStateKind.Restricted, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Orders write locks: security version, tenant subject-state version, intermediate subject rows, then data rows.
    /// A state writer takes the update lock before deciding and updates this row before it changes the subject's own row.
    /// </summary>
    internal static async ValueTask<long> LockVersionAsync(bool async, SpoModel model, ISpoConnection connection,
        ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId, SpoLockMode mode, SpoLockWait wait, CancellationToken ct)
    {
        var table = StateTable(model);
        var locks = RowLocks(model, connection);
        var key = VersionKey(tenantId);
        if (await ReadLockedAsync().ConfigureAwait(false) is { } current)
            return VersionOf(current);

        // The first write may also be the first restriction. Create a version-zero row in this transaction so even an empty tenant is guarded.
        var point = savepoint();
        var values = new object?[] { tenantId, Guid.Empty, Guid.Empty, string.Empty, (int)SubjectStateKind.VersionSentinel,
            TruncateToMicroseconds(model.TimeProvider.GetUtcNow().UtcDateTime), null, SentinelReason, 0L };
        if (async)
            await transaction.CreateSavepointAsync(point, ct).ConfigureAwait(false);
        else
            transaction.CreateSavepoint(point);
        try
        {
            if (async)
                await connection.InsertAsync(transaction, table, values, ct).ConfigureAwait(false);
            else
                connection.Insert(transaction, table, values);
        }
        catch (Exception failure) when (failure is SpoUniqueViolationException
            || (connection as ISqlDialectProvider)?.Dialect.MapConstraintViolation(failure, table.Name) is SpoUniqueViolationException)
        {
            if (async)
                await transaction.RollbackToSavepointAsync(point, CancellationToken.None).ConfigureAwait(false);
            else
                transaction.RollbackToSavepoint(point);
            if (await ReadLockedAsync().ConfigureAwait(false) is { } winner)
                return VersionOf(winner);
            // A snapshot predating the winning insert needs a new transaction.
            throw new SpoSerializationException(failure);
        }
        if (async)
            await transaction.ReleaseSavepointAsync(point, CancellationToken.None).ConfigureAwait(false);
        else
            transaction.ReleaseSavepoint(point);
        return 0;

        ValueTask<IReadOnlyList<object?>?> ReadLockedAsync() => async
            ? new(locks.ReadRowLockedAsync(table, key, mode, wait, ct))
            : ValueTask.FromResult(locks.ReadRowLocked(table, key, mode, wait));
    }

    private static IRowLockConnection RowLocks(SpoModel model, ISpoConnection connection) =>
        connection as IRowLockConnection ?? throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);

    private static SchemaTable StateTable(SpoModel model) => model.SubjectStateTable
        ?? throw new InvalidOperationException("The model has no personal data tables.");

    private static SpoKeyValue VersionKey(Guid tenantId) => new([tenantId, Guid.Empty, Guid.Empty, string.Empty]);

    private static long VersionOf(IReadOnlyList<object?> row) =>
        Convert.ToInt64(row[8]!, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Reads the stored state of a single subject in <paramref name="tenantId"/>, or null when unrestricted and not erased.</summary>
    internal static async ValueTask<SubjectStateRow?> ReadStateAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        Guid companyId,
        Guid rootEntityId,
        string subjectKey,
        CancellationToken cancellationToken)
    {
        if (model.SubjectStateTable is not { } table)
            return null;

        var key = new SpoKeyValue([tenantId, companyId, rootEntityId, subjectKey]);
        var row = async
            ? await connection.ReadRowAsync(table, key, cancellationToken).ConfigureAwait(false)
            : connection.ReadRow(table, key);
        if (row is null)
            return null;
        return ToRow(row);
    }

    /// <summary>Finds the stored state of a subject in <paramref name="tenantId"/> regardless of company.</summary>
    internal static async ValueTask<SubjectStateRow?> FindStateBySubjectAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        Guid rootEntityId,
        string subjectKey,
        CancellationToken cancellationToken)
    {
        if (model.SubjectStateTable is not { } table)
            return null;

        SpoPredicate where = new SpoAndPredicate(
            new SpoComparisonPredicate(PersonalDataTables.TenantId, SpoComparisonOperator.Equal, tenantId),
            new SpoAndPredicate(
                new SpoComparisonPredicate(PersonalDataTables.EntityId, SpoComparisonOperator.Equal, rootEntityId),
                new SpoComparisonPredicate(PersonalDataTables.SubjectKey, SpoComparisonOperator.Equal, subjectKey)));

        var query = new SpoQuery(table, where, [], null, 1);
        var rows = async
            ? await connection.QueryAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Query(query);
        return rows.Count == 0 ? null : ToRow(rows[0]);
    }

    /// <summary>Reads all non-sentinel subject state rows for <paramref name="tenantId"/>, optionally filtered by state.</summary>
    internal static async ValueTask<List<SubjectStateRow>> ReadTenantStatesAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        SubjectStateKind? filterState,
        CancellationToken cancellationToken)
    {
        if (model.SubjectStateTable is not { } table)
            return [];

        SpoPredicate statePred = filterState is { } kind
            ? new SpoComparisonPredicate(PersonalDataTables.State, SpoComparisonOperator.Equal, (int)kind)
            : new SpoComparisonPredicate(PersonalDataTables.State, SpoComparisonOperator.NotEqual, (int)SubjectStateKind.VersionSentinel);
        SpoPredicate where = new SpoAndPredicate(
            new SpoComparisonPredicate(PersonalDataTables.TenantId, SpoComparisonOperator.Equal, tenantId),
            statePred);

        var query = new SpoQuery(table, where, [], null, null);
        var rows = async
            ? await connection.QueryAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Query(query);
        var list = new List<SubjectStateRow>(rows.Count);
        foreach (var row in rows)
            list.Add(ToRow(row));
        return list;
    }

    /// <summary>Upserts a subject's state (<see cref="SubjectStateKind.Restricted"/> or <see cref="SubjectStateKind.Erased"/>) and bumps the tenant's <c>state_version</c> in <paramref name="transaction"/>.</summary>
    internal static async ValueTask<long> SetStateAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        Guid tenantId,
        Guid companyId,
        Guid rootEntityId,
        string subjectKey,
        SubjectStateKind state,
        long version,
        DateTime changedAtUtc,
        string? changedBy,
        string reason,
        CancellationToken cancellationToken)
    {
        if (state is not (SubjectStateKind.Restricted or SubjectStateKind.Erased))
            throw new ArgumentOutOfRangeException(nameof(state));
        var table = StateTable(model);
        var ts = TruncateToMicroseconds(changedAtUtc);
        var nextVersion = await BumpVersionAsync(async, connection, transaction, table, tenantId, version, ts, changedBy, cancellationToken).ConfigureAwait(false);
        var key = new SpoKeyValue([tenantId, companyId, rootEntityId, subjectKey]);
        var existing = async
            ? await connection.ReadRowAsync(table, key, cancellationToken).ConfigureAwait(false)
            : connection.ReadRow(table, key);

        if (existing is null)
        {
            object?[] values =
            [
                tenantId,
                companyId,
                rootEntityId,
                subjectKey,
                (int)state,
                ts,
                changedBy,
                reason,
                nextVersion,
            ];
            if (async)
                await connection.InsertAsync(transaction, table, values, cancellationToken).ConfigureAwait(false);
            else
                connection.Insert(transaction, table, values);
        }
        else
        {
            SpoColumnValue[] changes =
            [
                new(PersonalDataTables.State, (int)state),
                new(PersonalDataTables.ChangedAt, ts),
                new(PersonalDataTables.ChangedBy, changedBy),
                new(PersonalDataTables.Reason, reason),
                new(PersonalDataTables.StateVersion, nextVersion),
            ];
            if (async)
                await connection.UpdateAsync(transaction, table, key, changes, null, null, cancellationToken).ConfigureAwait(false);
            else
                connection.Update(transaction, table, key, changes, null, null);
        }
        return nextVersion;
    }

    /// <summary>Lifts a restriction by deleting the row (only when currently Restricted) and bumping <c>state_version</c>.</summary>
    internal static async ValueTask LiftRestrictionAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        Guid tenantId,
        Guid companyId,
        Guid rootEntityId,
        string subjectKey,
        long version,
        DateTime changedAtUtc,
        string? changedBy,
        CancellationToken cancellationToken)
    {
        var table = StateTable(model);
        var ts = TruncateToMicroseconds(changedAtUtc);
        await BumpVersionAsync(async, connection, transaction, table, tenantId, version, ts, changedBy, cancellationToken).ConfigureAwait(false);
        var key = new SpoKeyValue([tenantId, companyId, rootEntityId, subjectKey]);
        if (async)
            await connection.DeleteAsync(transaction, table, key, null, null, cancellationToken).ConfigureAwait(false);
        else
            connection.Delete(transaction, table, key, null, null);
    }

    private static async ValueTask<long> BumpVersionAsync(
        bool async,
        ISpoConnection connection,
        ISpoTransaction transaction,
        SchemaTable table,
        Guid tenantId,
        long version,
        DateTime ts,
        string? actor,
        CancellationToken cancellationToken)
    {
        var sentinelKey = VersionKey(tenantId);
        var next = checked(version + 1L);
        SpoColumnValue[] changes =
        [
            new(PersonalDataTables.ChangedAt, ts),
            new(PersonalDataTables.ChangedBy, actor),
            new(PersonalDataTables.StateVersion, next),
        ];
        if (async)
            await connection.UpdateAsync(transaction, table, sentinelKey, changes, null, null, cancellationToken).ConfigureAwait(false);
        else
            connection.Update(transaction, table, sentinelKey, changes, null, null);
        return next;
    }

    private static SubjectStateRow ToRow(IReadOnlyList<object?> r) => new(
        (Guid)r[0]!,
        (Guid)r[1]!,
        (Guid)r[2]!,
        (string)r[3]!,
        (SubjectStateKind)Convert.ToInt32(r[4]!, System.Globalization.CultureInfo.InvariantCulture),
        (DateTime)r[5]!,
        r[6] as string,
        (string)r[7]!,
        Convert.ToInt64(r[8]!, System.Globalization.CultureInfo.InvariantCulture));

    private static DateTime TruncateToMicroseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);
}

/// <summary>
/// Per-tenant snapshot of <c>spo_subject_state</c> cached on <see cref="SpoModel"/> (D-94, card P1.F17.4b).
/// While a tenant's cached <c>state_version</c> shows no restricted or erased subjects, commits pay zero extra statements.
/// </summary>
internal sealed class SubjectStateCache(TimeProvider clock, TimeSpan? checkInterval = null)
{
    private readonly TimeSpan interval = checkInterval ?? TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<Guid, Snapshot> byTenant = new();

    internal sealed record Snapshot(
        long Version,
        IReadOnlyList<SubjectStateRow> Restricted,
        IReadOnlyList<SubjectStateRow> Erased,
        DateTimeOffset CheckedAt);

    internal void Invalidate(Guid tenantId) => byTenant.TryRemove(tenantId, out _);

    internal async ValueTask<Snapshot> GetAsync(bool async, SpoModel model, ISpoConnection connection, Guid tenantId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (byTenant.TryGetValue(tenantId, out var cached) && (now - cached.CheckedAt) < interval)
            return cached;

        var version = await SubjectStateStore.ReadStateVersionAsync(async, model, connection, tenantId, ct).ConfigureAwait(false);
        if (cached is not null && cached.Version == version)
        {
            var refreshed = cached with { CheckedAt = now };
            byTenant[tenantId] = refreshed;
            return refreshed;
        }

        if (version == 0)
        {
            var empty = new Snapshot(0, [], [], now);
            byTenant[tenantId] = empty;
            return empty;
        }

        var all = await SubjectStateStore.ReadTenantStatesAsync(async, model, connection, tenantId, null, ct).ConfigureAwait(false);
        var restricted = new List<SubjectStateRow>();
        var erased = new List<SubjectStateRow>();
        foreach (var row in all)
        {
            if (row.State == SubjectStateKind.Restricted)
                restricted.Add(row);
            else if (row.State == SubjectStateKind.Erased)
                erased.Add(row);
        }
        var snap = new Snapshot(version, restricted, erased, now);
        byTenant[tenantId] = snap;
        return snap;
    }
}
