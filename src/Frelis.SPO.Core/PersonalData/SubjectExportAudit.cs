using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

internal sealed record ExportReadHistory(IReadOnlyList<SpoAuditReadEntry> Entries, bool Truncated);

/// <summary>Reads the audit history of the subject set by recorded entity and key, inside the export snapshot.</summary>
internal static class SubjectExportAudit
{
    // Stay below the parameter limits of each provider even with the tenant, entity and limit parameters.
    private const int KeysPerQuery = 256;

    public static async ValueTask<ExportReadHistory?> ReadAsync(
        bool async, SpoModel model, ISpoConnection connection, Guid tenantId, SubjectSet set, int maxRows, CancellationToken ct)
    {
        if (model.AuditReadTable is not { } reads || model.AuditReadKeyTable is not { } readKeys)
            return null;

        var keysByEntity = ReadKeysByEntity(model, set);
        var order = new SpoOrdering[] { new(AuditTables.OccurredAt, true), new(AuditTables.Id, true) };
        var firstOmitted = maxRows + 1;
        var history = new SortedSet<SpoAuditReadEntry>(Comparer<SpoAuditReadEntry>.Create(CompareRecentFirst));
        foreach (var (entityId, keys) in keysByEntity)
        {
            foreach (var batch in keys.Chunk(KeysPerQuery))
            {
                ct.ThrowIfCancellationRequested();
                SpoPredicate keyFilter = new SpoAndPredicate(
                    new SpoComparisonPredicate(AuditTables.EntityId, SpoComparisonOperator.Equal, entityId),
                    new SpoKeyInPredicate([AuditTables.EntityKey], [.. batch.Select(static key => (IReadOnlyList<object>)[key])]));
                SpoPredicate filter;
                if (model.TenantMode)
                {
                    var tenant = new SpoComparisonPredicate(AuditTables.TenantId, SpoComparisonOperator.Equal, tenantId);
                    keyFilter = new SpoAndPredicate(tenant, keyFilter);
                    filter = new SpoAndPredicate(tenant, new SpoSubqueryPredicate(AuditTables.Id, readKeys, AuditTables.ReadId, keyFilter));
                }
                else
                    filter = new SpoSubqueryPredicate(AuditTables.Id, readKeys, AuditTables.ReadId, keyFilter);
                var query = new SpoQuery(reads, filter, order, null, firstOmitted);
                var rows = async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);
                foreach (var row in rows)
                {
                    history.Add(AuditReader.ReadAuditReadEntry(reads, model.CompanyMode, row));
                    if (history.Count > firstOmitted)
                        history.Remove(history.Max!);
                }
            }
        }
        return new ExportReadHistory(history.Take(maxRows).ToArray(), history.Count > maxRows);
    }

    private static Dictionary<Guid, HashSet<string>> ReadKeysByEntity(SpoModel model, SubjectSet set)
    {
        var result = new Dictionary<Guid, HashSet<string>>();
        Add(set.OwnRow);
        foreach (var row in set.RelatedRows)
            Add(row);
        return result;

        void Add(SetRow row)
        {
            var key = BoundData.RowKeyText(row.Key.ValueAt(0)!);
            // A read against a base class is recorded with that class's id, even when it returns a derived object.
            for (EntityInfo? entity = row.Entity; entity is not null;)
            {
                var id = entity.Metadata.Id.Value;
                if (!result.TryGetValue(id, out var keys))
                    result[id] = keys = new HashSet<string>(StringComparer.Ordinal);
                keys.Add(key);
                entity = entity.Metadata.Hierarchy is { } hierarchy ? model.FindEntity(hierarchy.ParentId.Value) : null;
            }
        }
    }

    private static int CompareRecentFirst(SpoAuditReadEntry left, SpoAuditReadEntry right)
    {
        var byTime = right.OccurredAtUtc.CompareTo(left.OccurredAtUtc);
        return byTime != 0 ? byTime : right.Id.CompareTo(left.Id);
    }
}
