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
    private readonly record struct DatabaseRead(SPOLiteObject Entity, EntityInfo Info, int[] Columns, object?[] Before, ulong[]? Marks)
    {
        // What this read changed, to announce once the commit stands (card P1.CR.2).
        public List<(SPOLiteObject Entity, string Property)> Changed { get; } = [];
    }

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
        var read = new DatabaseRead(entity, info, columns, before, marks);
        reads.Add(read);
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
            StoreDatabaseValues(entity, info, [.. parts.Select(c => c.Index)], row, read.Changed);
        }
    }

    // The values go through the metadata setters, which store a system write: no change bit. PropertyChanged is not raised here but listed
    // in changed: a handler that sets another property during the commit would lose that change to the commit's own accept (card P1.CR.2).
    private static void StoreDatabaseValues(SPOLiteObject entity, EntityInfo info, int[] columns, IReadOnlyList<object?> values,
        List<(SPOLiteObject Entity, string Property)> changed)
    {
        var stored = new object?[info.Table.Columns.Count];
        var skipped = new bool[stored.Length];
        Array.Fill(skipped, true);
        for (var j = 0; j < columns.Length; j++)
            (stored[columns[j]], skipped[columns[j]]) = (values[j], false);
        var previous = SPOLiteObject.SpoSwapReadBackSink(changed);
        try
        {
            info.WriteValues(entity, stored, skipped);
        }
        finally
        {
            SPOLiteObject.SpoSwapReadBackSink(previous);
        }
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

    // Restores silently: the events wait in the caller's list until the call state is reset (RaiseRestoredReadBackEvents), so a handler that
    // throws can neither stop the restore half way nor leave the ObjectSpace marked as in a call.
    private static void RestoreDatabaseReads(List<DatabaseRead> reads, ref List<(SPOLiteObject Entity, string Property)>? restored)
    {
        for (var i = reads.Count - 1; i >= 0; i--)
        {
            var read = reads[i];
            StoreDatabaseValues(read.Entity, read.Info, read.Columns, read.Before, restored ??= []);
            read.Entity.SpoSetNotGranted(read.Marks);
        }
    }

    // The commit stands: tell about the values it read back. A change a handler makes now is a normal pending change, and a handler
    // that throws does not stop the others: the failures join the other after-commit failures (D-124).
    private static void RaiseReadBackEvents(List<DatabaseRead>? reads, ref List<Exception>? failures)
    {
        if (reads is null)
            return;
        foreach (var read in reads)
            foreach (var (entity, property) in read.Changed)
                try
                {
                    entity.SpoRaiseReadBack(property);
                }
#pragma warning disable CA1031 // the commit stands; see above
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(ex);
                }
    }

    // After a failure the original exception is the one that matters, so a handler's exception does not replace it.
    private static void RaiseRestoredReadBackEvents(List<(SPOLiteObject Entity, string Property)>? restored)
    {
        if (restored is null)
            return;
        foreach (var (entity, property) in restored)
            try
            {
                entity.SpoRaiseReadBack(property);
            }
#pragma warning disable CA1031 // see above: one handler's failure neither replaces the original one nor skips the other notifications
            catch (Exception)
#pragma warning restore CA1031
            {
            }
    }
}
