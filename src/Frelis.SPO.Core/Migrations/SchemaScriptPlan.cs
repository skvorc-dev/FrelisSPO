using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Uses the migration runner's history rules to calculate the rows a script would write.</summary>
internal sealed record SchemaScriptPlan(
    IReadOnlyList<SchemaHistoryMigration> Pending,
    IReadOnlyList<(string Stream, long Version, string ModelHash)> Restamps,
    IReadOnlyList<SpoHistoryRow> RowsAfter)
{
    public static SchemaScriptPlan Upgrade(SchemaHistory history, IReadOnlyList<SpoHistoryRow> rows)
    {
        var pending = history.PlanUpgrade(rows);
        var projected = rows.Concat(pending.Select(migration => Row(history.RecordFor(migration, 0)))).ToArray();
        var restamps = pending.Count == 0 ? [] : history.Restamps(projected);
        foreach (var (stream, version, hash) in restamps)
        {
            var index = Array.FindIndex(projected, row => row.Stream == stream && row.Version == version);
            projected[index] = projected[index] with { ModelHash = hash };
        }
        history.RequireCurrent(true, true, projected);
        return new(pending, restamps, projected);
    }

    public static SpoHistoryRow Row(SchemaHistoryRecord record) => new(record.Stream, record.Version, record.ModelHash)
    {
        Kind = record.Kind,
        Checksum = record.Checksum,
    };
}
