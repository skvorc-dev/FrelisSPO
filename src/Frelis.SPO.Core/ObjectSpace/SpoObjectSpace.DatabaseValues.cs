using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// D-118 (1), D-135, card P1.F20.6: columns the database fills. No statement writes them; after the statement that wrote a row, a
// SELECT by key in the same transaction reads them back, so a value an AFTER trigger set is the one the object gets.
internal sealed partial class SpoObjectSpace
{
    private readonly record struct DatabaseRead(SPOLiteObject Entity, EntityInfo Info, int[] Columns, object?[] Before, ulong[]? Marks);

    private async Task ReadDatabaseValuesAsync(bool async, EntityInfo info, Tracked tracked, bool inserted, List<DatabaseRead> reads, CancellationToken ct)
    {
        var entity = tracked.Entity;
        var filled = info.DatabaseColumns.Where(c => inserted || info.PropertyAt(c).DatabaseValue == SpoDatabaseValueOn.InsertOrUpdate).ToArray();
        if (filled.Length == 0)
            return;
        var slots = info.Slots(entity);
        var denied = rowScope.Grants?.Of(info) is { WithholdsReads: true } answer ? answer.ReadDenied : null;
        // A column the context may not read is left out, and stays unread on the object, as after a read.
        var columns = filled.Where(c => denied?[c] != true && !(slots[c] >= 0 && entity.SpoIsNotGranted(slots[c]))).ToArray();
        var marks = entity.SpoNotGrantedBits();
        if (inserted && denied is not null)
            MarkNotGranted(entity, marks, filled.Where(c => denied[c]).Select(c => slots[c]));
        var before = columns.Select(c => info.ValueOf(entity, c)).ToArray();
        reads.Add(new DatabaseRead(entity, info, columns, before, marks));
        if (columns.Length == 0)
            return;

        var byTable = columns.Select(column => (Index: column, Stored: info.StoredColumn(column))).GroupBy(c => c.Stored.Table);
        foreach (var group in byTable)
        {
            var table = group.Key;
            var parts = group.ToArray();
            // The final physical key column is the entity's Id. RowScope adds the tenant and company restrictions.
            var key = table.PrimaryKey[^1];
            var query = new SpoQuery(table, new SpoKeyInPredicate([key], [[tracked.Key.ValueAt(0)]]), [], null, null,
                [.. parts.Select(c => c.Stored.Column)]);
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Query, info);
            var scoped = rowScope.Unfiltered(query);
            var rows = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
            if (rows.Count == 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
            var row = rows[0];
            for (var i = 0; i < parts.Length; i++)
            {
                var property = info.PropertyAt(parts[i].Index);
                if (row[i] is null && !property.IsNullable)
                    throw SpoValueException.RequiredValueNull(table.Name, parts[i].Stored.Column, info.Metadata.ClrName, property.ClrName);
            }
            StoreDatabaseValues(entity, info, [.. parts.Select(c => c.Index)], row);
        }
    }

    // The values go through the metadata setters, which store a system write: no change bit, PropertyChanged raised.
    private static void StoreDatabaseValues(SPOLiteObject entity, EntityInfo info, int[] columns, IReadOnlyList<object?> values)
    {
        var stored = new object?[info.Table.Columns.Count];
        var skipped = new bool[stored.Length];
        Array.Fill(skipped, true);
        for (var j = 0; j < columns.Length; j++)
            (stored[columns[j]], skipped[columns[j]]) = (values[j], false);
        info.WriteValues(entity, stored, skipped);
    }

    private static void MarkNotGranted(SPOLiteObject entity, ulong[]? current, IEnumerable<int> slots)
    {
        var added = slots.Where(static s => s >= 0).ToArray();
        if (added.Length == 0)
            return;
        var bits = new ulong[Math.Max(current?.Length ?? 0, (added.Max() >> 6) + 1)];
        current?.CopyTo(bits, 0);
        foreach (var slot in added)
        {
            bits[slot >> 6] |= 1UL << (slot & 63);
            // The remote answer carries the withheld number, so its client can also leave the field unloaded.
            entity.SpoMarkServer(slot);
        }
        entity.SpoSetNotGranted(bits);
    }

    private static void RestoreDatabaseReads(List<DatabaseRead> reads)
    {
        for (var i = reads.Count - 1; i >= 0; i--)
        {
            var read = reads[i];
            StoreDatabaseValues(read.Entity, read.Info, read.Columns, read.Before);
            read.Entity.SpoSetNotGranted(read.Marks);
        }
    }
}
