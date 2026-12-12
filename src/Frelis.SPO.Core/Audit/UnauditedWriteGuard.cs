using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Central fail-closed guard for write paths that cannot produce per-row audit entries (bulk statements and raw SQL writes;
/// D-92, card P1.F15.7).
/// </summary>
internal static class UnauditedWriteGuard
{
    /// <summary>
    /// Refuses a bulk statement or raw write with <see cref="SpoObjectSpaceException.UnauditedWriteRefused"/> (<c>SPO1383</c>) when any of
    /// <paramref name="targets"/> resolves to <see cref="SpoAuditLevel.Changes"/> or higher: neither path writes the per-row entries a commit writes.
    /// </summary>
    internal static void Refuse(SpoModel model, IEnumerable<EntityInfo> targets)
    {
        var audited = targets.Where(t => model.ResolveAuditLevel(t.Metadata) >= SpoAuditLevel.Changes).Select(static t => t.Table.Name).Distinct(StringComparer.Ordinal).ToList();
        if (audited.Count > 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused, CoreMessages.UnauditedWriteRefused(string.Join(", ", audited)));
    }

    /// <summary>
    /// Decides what a raw SQL write needs of the audit (D-92, card P1.F22.4), before any SQL runs. Returns the audited classes among
    /// <paramref name="targets"/> (empty: nothing to record). Refuses with <c>SPO1383</c> when there is no <paramref name="targets"/> and the model has any
    /// class at <see cref="SpoAuditLevel.Changes"/> or higher (the statement could change any of them), when an audited class is named and
    /// <paramref name="acceptUnaudited"/> is false, and when it is accepted without a reason.
    /// </summary>
    internal static IReadOnlyList<EntityInfo> PlanRawWrite(SpoModel model, IReadOnlyList<EntityInfo> targets, bool acceptUnaudited, string? reason)
    {
        if (targets.Count == 0)
        {
            var all = model.Entities.Select(e => model.FindEntity(e.Id.Value)).OfType<EntityInfo>().Where(e => !e.IsView && model.ResolveAuditLevel(e.Metadata) >= SpoAuditLevel.Changes)
                .Select(static e => e.Table.Name).Distinct(StringComparer.Ordinal).ToList();
            if (all.Count > 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused, CoreMessages.RawWriteTablesRequired(string.Join(", ", all)));
            return [];
        }

        var audited = targets.Where(t => model.ResolveAuditLevel(t.Metadata) >= SpoAuditLevel.Changes).DistinctBy(static t => t.Metadata.Id.Value).ToList();
        if (audited.Count == 0)
            return audited;
        if (!acceptUnaudited)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused,
                CoreMessages.RawWriteUnauditedRefused(string.Join(", ", audited.Select(static t => t.Table.Name).Distinct(StringComparer.Ordinal))));
        if (string.IsNullOrWhiteSpace(reason))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused, CoreMessages.RawWriteUnauditedNeedsReason());
        // The entry names the tables whole or the statement does not run: the reason column cuts a longer text, and a table cut from the list would have no barrier.
        var recorded = targets.Select(static t => t.Table.Name).Distinct(StringComparer.Ordinal).ToList();
        if (!AuditEntryBuilder.RawWriteTablesFit(recorded))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused, CoreMessages.RawWriteTablesTooMany(recorded.Count, AuditTables.ReasonLength));
        return audited;
    }

    /// <summary>
    /// Writes the one <see cref="SpoAuditKind.RawWrite"/> entry of an accepted unaudited raw write, in the statement's own <paramref name="transaction"/> so
    /// both stand or fall together. The entry is not scoped to the company of the call (it concerns the whole table, so a reader of any company must meet it): the tables, the rows affected, a hash of the statement text and the reason; never a value or a key.
    /// </summary>
    internal static ValueTask<Guid?> RecordRawWriteAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction transaction,
        ISpoExecutionContext? context,
        string? systemReason,
        IReadOnlyList<EntityInfo> audited,
        IReadOnlyList<EntityInfo> named,
        int rows,
        string hash,
        string? reason,
        CancellationToken cancellationToken) =>
        AuditWriter.WriteAdminEntryAsync(
            async,
            model,
            connection,
            transaction,
            context,
            systemReason,
            SpoAuditKind.RawWrite,
            audited[0].Metadata.Id.Value,
            audited[0].Metadata.ClrName,
            null,
            AuditEntryBuilder.RawWriteReason(named.Select(static t => t.Table.Name).Distinct(StringComparer.Ordinal).ToList(), rows, hash, reason),
            cancellationToken,
            companyIndependent: true);

    /// <summary>
    /// Refuses with <see cref="SpoObjectSpaceException.UnauditedWriteRefused"/> (<c>SPO1383</c>) when any target entity resolves
    /// to <see cref="SpoAuditLevel.Changes"/> or higher and <paramref name="acceptUnaudited"/> is false. When accepted, writes one
    /// <see cref="SpoAuditKind.SystemWork"/> audit entry naming the target tables and row count (never values).
    /// </summary>
    internal static async ValueTask CheckAndRecordAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? transaction,
        ISpoExecutionContext? context,
        string? systemReason,
        IReadOnlyList<EntityInfo> targets,
        bool acceptUnaudited,
        string operationLabel,
        long? affectedRows = null,
        CancellationToken cancellationToken = default)
    {
        if (targets.Count == 0)
            return;

        List<EntityInfo>? audited = null;
        for (var i = 0; i < targets.Count; i++)
        {
            if (model.ResolveAuditLevel(targets[i].Metadata) >= SpoAuditLevel.Changes)
                (audited ??= []).Add(targets[i]);
        }

        if (audited is null || audited.Count == 0)
            return;

        var tableNames = string.Join(", ", audited.Select(static t => t.Table.Name).Distinct(StringComparer.Ordinal));
        if (!acceptUnaudited)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnauditedWriteRefused, CoreMessages.UnauditedWriteRefused(tableNames));

        if (model.AuditTable is not { } auditTable)
            return;

        var reasonText = affectedRows is { } count
            ? $"{operationLabel} ({tableNames}, rows={count.ToString(CultureInfo.InvariantCulture)})"
            : $"{operationLabel} ({tableNames})";

        await AuditWriter.WriteAdminEntryAsync(
            async,
            model,
            connection,
            transaction,
            context,
            systemReason,
            SpoAuditKind.SystemWork,
            audited[0].Metadata.Id.Value,
            audited[0].Metadata.ClrName,
            null,
            reasonText,
            cancellationToken).ConfigureAwait(false);
    }
}
