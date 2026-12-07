using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.ObjectSpace;

// D-118 (1), D-135, card P1.F20.3a: the legacy delete marker. The property IsDeleted stays a bool; its column is a nullable integer that
// Core writes (NULL, or the value of the commit) and the provider reads as "not NULL".
internal sealed partial class SpoObjectSpace
{
    // One random positive integer per commit, so the objects one commit deletes carry one value: what an owner's cascade is found by (D-83).
    private int CommitMarker => commitMarker ??= NewMarker();

    private static int NewMarker() => Random.Shared.Next(1, int.MaxValue);

    // The value of the marker column for what the object's IsDeleted says.
    private object? MarkerValue(object? isDeleted) => isDeleted is true ? CommitMarker : null;

    // The marker values the rows of these objects hold now, past the conversion to a bool: the owner and what it owned in one commit share one.
    private async Task<Dictionary<Tracked, int>> StoredMarkersAsync(bool async, EntityInfo info, IReadOnlyList<Tracked> objects, CancellationToken ct)
    {
        var found = new Dictionary<Tracked, int>();
        // A hierarchy keeps its system columns on the root's table (D-84).
        var table = info.Levels is { } levels ? levels[0].Table : info.Table;
        var column = info.Levels is { } chain ? Array.IndexOf(chain[0].Columns, info.IsDeletedColumn) : info.IsDeletedColumn;
        var raw = table.WithRawDeleteMarker();
        var key = table.PrimaryKey[^1];
        foreach (var batch in objects.Chunk(MarkerBatch))
        {
            var byKey = batch.ToDictionary(static t => t.Key.ValueAt(0));
            var query = new SpoQuery(raw, new SpoKeyInPredicate([key], [.. batch.Select(static t => (IReadOnlyList<object>)[t.Key.ValueAt(0)])]), [], null, null,
                [key, raw.Columns[column].Name]);
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            var rows = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
            foreach (var row in rows)
                if (row[1] is int value && byKey.TryGetValue(row[0]!, out var tracked))
                    found[tracked] = value;
        }
        return found;
    }

    private const int MarkerBatch = 500;
}
