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
