using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private bool AuditsKeyMaintenance => model.AuditTable is not null
        && model.Entities.Any(entity => model.ResolveAuditLevel(entity) >= SpoAuditLevel.Changes);

    private ValueTask LockKeyAuditAsync(ISpoTransaction transaction, CancellationToken ct) =>
        connection is IAuditLockConnection locks
            ? locks.AcquireSealLockAsync(true, transaction, KeyTenant, ct)
            : ValueTask.CompletedTask;

    private static string RotationMarker(KeyKind kind, string phase) => $"key-rotation:{kind}:{phase}";

    private async ValueTask WriteRotationAuditAsync(ISpoTransaction transaction, string marker, string details,
        string? correlation, CancellationToken ct)
    {
        await AuditWriter.WriteAdminEntryAsync(true, model, connection, transaction, context, SystemReason,
            SpoAuditKind.KeyRotation, null, null, marker, $"{details} reason={SystemReason}", ct,
            companyIndependent: true, explicitCorrelation: correlation).ConfigureAwait(false);
    }

    private async Task<HashSet<string>> OpenDataRotationsAsync(KeyKind kind, CancellationToken ct)
    {
        var table = model.AuditTable!;
        var start = RotationMarker(kind, "started");
        var finish = RotationMarker(kind, "completed");
        SpoPredicate predicate = new SpoAndPredicate(
            new SpoAndPredicate(new SpoNullCheckPredicate(AuditTables.EntityId, true),
                new SpoComparisonPredicate(AuditTables.Kind, SpoComparisonOperator.Equal, (int)SpoAuditKind.KeyRotation)),
            new SpoOrPredicate(
                new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, start),
                new SpoComparisonPredicate(AuditTables.EntityKey, SpoComparisonOperator.Equal, finish)));
        if (model.TenantMode)
            predicate = new SpoAndPredicate(new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, KeyTenant), predicate);
        var query = new SpoQuery(table, predicate, [], null, null, [AuditTables.EntityKey, AuditTables.CorrelationId]);
        var rows = await connection.QueryAsync(query, ct).ConfigureAwait(false);
        var started = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row[1] is not string correlation)
                continue;
            (Equals(row[0], start) ? started : finished).Add(correlation);
        }
        started.ExceptWith(finished);
        return started;
    }

    private async Task CompleteDataRotationAuditAsync(KeyKind kind, IReadOnlySet<string> candidates, SpoKeyRotationResult result,
        CancellationToken ct)
    {
        await RunWriteAsync(true, async transaction =>
        {
            // The completion check and insert share the audit chain's transaction lock. Two resumes can finish the same scan.
            await LockKeyAuditAsync(transaction, ct).ConfigureAwait(false);
            var pending = await OpenDataRotationsAsync(kind, ct).ConfigureAwait(false);
            pending.IntersectWith(candidates);
            var marker = RotationMarker(kind, "completed");
            var details = FormattableString.Invariant($"operation=data kind={kind} phase=completed replaced={result.KeysReplaced} moved={result.ValuesMoved} erased={result.ValuesErased} contended={result.ContendedRetries} remaining={result.ValuesNotMoved}");
            foreach (var correlation in pending)
                await WriteRotationAuditAsync(transaction, marker, details, correlation, ct).ConfigureAwait(false);
            return pending.Count;
        }, ct).ConfigureAwait(false);
    }
}
