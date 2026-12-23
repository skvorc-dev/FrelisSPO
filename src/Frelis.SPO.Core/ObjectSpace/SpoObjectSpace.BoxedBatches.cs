using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

// Batched inserts for the rest (card P1.F6.9b, D-96): the rows of hierarchy classes (level by level) and of link tables have no generated row
// code, so their values are boxed. They are written into the same multi-row statements through the connection's typed writer, one value at a
// time by the column's storage type, so the statement text, the bucket sizes and the failure handling are those of card P1.F6.9.
internal sealed partial class SpoObjectSpace
{
    private Dictionary<SchemaTable, SpoRowTable>? boxedTables;
    private Dictionary<EntityInfo, bool>? levelsBatchable;
    private Action<ISpoRowWriter, int>? boxedWriter;
    private SpoRowTable? boxedTable;
    private IReadOnlyList<object?>[]? boxedRows;

    /// <summary>Whether every column of the table can be written from a boxed value by the typed writer: a text enum needs its type, which a boxed value lacks.</summary>
    private static bool CanWriteBoxed(SchemaTable stored)
    {
        foreach (var column in stored.Columns)
            if (column.EnumFormat is SpoEnumFormat.TextCamelCase or SpoEnumFormat.TextPascalCase)
                return false;
        return true;
    }

    // Whether a run of objects of this hierarchy class goes in multi-row statements: the connection has typed rows and every level's table can be written boxed.
    private bool LevelsBatchable(EntityInfo info)
    {
        if (rowConnection is null || info.Levels is not { } levels)
            return false;
        levelsBatchable ??= [];
        if (!levelsBatchable.TryGetValue(info, out var batchable))
        {
            batchable = true;
            foreach (var level in levels)
                batchable &= CanWriteBoxed(RowScope.StoredOf(level.Table));
            levelsBatchable[info] = batchable;
        }
        return batchable;
    }

    // The table bound with one slot per column, in schema order, so a boxed row is written value by value.
    private SpoRowTable BoxedRowsFor(SchemaTable stored)
    {
        boxedTables ??= [];
        if (!boxedTables.TryGetValue(stored, out var rows))
            boxedTables[stored] = rows = rowConnection!.BindRows(stored, [.. Enumerable.Range(0, stored.Columns.Count)]);
        return rows;
    }

    private int LevelsCap(IReadOnlyList<EntityInfo.StorageLevel> levels)
    {
        var cap = int.MaxValue;
        foreach (var level in levels)
            cap = Math.Min(cap, BatchCap(BoxedRowsFor(RowScope.StoredOf(level.Table))));
        return cap;
    }

    // The objects of the run from first, size of them: the root rows in one statement, then the rows of each own table, as the one-by-one write orders
    // them for each object (root first, then down the chain); an object's own-table row never goes before its root row.
    private async ValueTask InsertLevelsManyAsync(bool async, ISpoTransaction transaction, EntityInfo info, IReadOnlyList<EntityInfo.StorageLevel> levels,
        List<Tracked> run, int first, int size, CancellationToken ct)
    {
        var values = new object?[size][];
        var companies = new Guid?[size];
        for (var i = 0; i < size; i++)
        {
            var entity = run[first + i].Entity;
            values[i] = BoxedInsertValues(info, entity);
            companies[i] = await StampedCompanyAsync(async, info, entity, ct);
        }
        for (var l = 0; l < levels.Count; l++)
        {
            var level = levels[l];
            var batch = new IReadOnlyList<object?>[size];
            for (var i = 0; i < size; i++)
            {
                var row = new object?[level.Columns.Length];
                for (var j = 0; j < row.Length; j++)
                    row[j] = j == level.TypeColumn ? info.TypeValue : level.Columns[j] >= 0 ? values[i][level.Columns[j]] : null;
                batch[i] = rowScope.Stamp(level.Table, row, companies[i]);
            }
            TraceAs(SpoTraceOperation.Insert, info);
            try
            {
                await InsertBoxedManyAsync(async, transaction, BoxedRowsFor(RowScope.StoredOf(level.Table)), batch, ct);
            }
            catch (Exception ex) when (NoteClass(ex, info))
            {
                throw;
            }
        }
    }

    private async ValueTask InsertBoxedManyAsync(bool async, ISpoTransaction transaction, SpoRowTable table, IReadOnlyList<object?>[] batch, CancellationToken ct)
    {
        boxedTable = table;
        boxedRows = batch;
        try
        {
            await rowConnection!.InsertManyAsync(async, transaction, table, batch.Length, boxedWriter ??= WriteBoxedRow, ct);
        }
        finally
        {
            boxedTable = null;
            boxedRows = null;
        }
    }

    private void WriteBoxedRow(ISpoRowWriter writer, int index)
    {
        var columns = boxedTable!.Table.Columns;
        var row = boxedRows![index];
        for (var slot = 0; slot < columns.Count; slot++)
            WriteBoxedValue(writer, slot, columns[slot], row[slot]);
    }

    // The same storage types, and the same casts, as the providers' converters of a boxed value (a value of the wrong type fails the same way).
    private static void WriteBoxedValue(ISpoRowWriter writer, int slot, SchemaColumn column, object? value)
    {
        if (value is null)
        {
            writer.WriteNull(slot);
            return;
        }
        switch (column.StorageType)
        {
            case SpoStorageType.Boolean: writer.WriteBoolean(slot, (bool)value); break;
            case SpoStorageType.Int32: writer.WriteInt32(slot, (int)value); break;
            case SpoStorageType.Int64: writer.WriteInt64(slot, (long)value); break;
            case SpoStorageType.Decimal: writer.WriteDecimal(slot, (decimal)value); break;
            case SpoStorageType.Double: writer.WriteDouble(slot, (double)value); break;
            case SpoStorageType.String: writer.WriteString(slot, (string)value); break;
            case SpoStorageType.Guid: writer.WriteGuid(slot, (Guid)value); break;
            case SpoStorageType.DateTime: writer.WriteDateTime(slot, (DateTime)value); break;
            case SpoStorageType.DateTimeOffset: writer.WriteDateTimeOffset(slot, (DateTimeOffset)value); break;
            case SpoStorageType.Binary: writer.WriteBytes(slot, (byte[])value); break;
            case SpoStorageType.DateOnly: writer.WriteDateOnly(slot, (DateOnly)value); break;
            case SpoStorageType.TimeOnly: writer.WriteTimeOnly(slot, (TimeOnly)value); break;
            default: throw new ArgumentOutOfRangeException(nameof(column));
        }
    }

    // ---- Link rows

    private bool LinksBatchable(SchemaTable link) =>
        rowConnection is not null && BatchSize > 1 && CanWriteBoxed(RowScope.StoredOf(link));

    /// <summary>An added link of a commit: the change and the stamped row it writes.</summary>
    private readonly record struct LinkInsert(LinkChangeSet.Change Change, object First, object Second, Guid? Company);

    // The added links of one link table that came one after the other: statements of the bucket sizes, each behind its own savepoint like a run of
    // objects. The changes of a statement count as written once it ran.
    private async ValueTask InsertLinkRunAsync(bool async, ISpoTransaction transaction, List<LinkInsert> run, List<LinkChangeSet.Change> written, List<AuditWriter.LinkItem>? audited, CancellationToken ct)
    {
        var link = run[0].Change.Link;
        var rows = BoxedRowsFor(RowScope.StoredOf(link.Table));
        var cap = BatchCap(rows);
        var done = 0;
        while (done < run.Count)
        {
            var size = BatchSizeFor(run.Count - done, cap);
            var first = done;
            Checkpoint(ct); // a statement boundary (D-81)
            if (size == 1)
                await InsertLinkOneAsync(async, transaction, run[first], ct);
            else
            {
                try
                {
                    await RunBatchAsync(async, transaction, SpoTraceOperation.Insert, null, link.Table.Name, link.AssociationName, size,
                        () => InsertLinksManyAsync(async, transaction, rows, run, first, size, ct),
                        i => InsertLinkOneAsync(async, transaction, run[first + i], ct),
                        static _ => null, ct);
                }
                catch (Exception ex) when (MapViolation(ex, null) is { } violation)
                {
                    throw violation;
                }
            }
            for (var i = 0; i < size; i++)
            {
                var inserted = run[first + i];
                written.Add(inserted.Change);
                AuditWrittenLink(audited, inserted.Change, inserted.First, inserted.Second, inserted.Company);
            }
            done += size;
        }
    }

    private async ValueTask InsertLinkOneAsync(bool async, ISpoTransaction transaction, LinkInsert insert, CancellationToken ct)
    {
        try
        {
            trace?.Set(SpoTraceOperation.Insert, insert.Change.Link.AssociationName);
            if (async)
                await rowScope.InsertAsync(connection, transaction, insert.Change.Link.Table, [insert.First, insert.Second], insert.Company, ct);
            else
                rowScope.Insert(connection, transaction, insert.Change.Link.Table, [insert.First, insert.Second], insert.Company);
        }
        catch (Exception ex) when (MapViolation(ex, null) is { } violation)
        {
            throw violation;
        }
    }

    private async ValueTask InsertLinksManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, List<LinkInsert> run, int first, int size, CancellationToken ct)
    {
        var batch = new IReadOnlyList<object?>[size];
        for (var i = 0; i < size; i++)
        {
            var insert = run[first + i];
            batch[i] = rowScope.Stamp(insert.Change.Link.Table, [insert.First, insert.Second], insert.Company);
        }
        trace?.Set(SpoTraceOperation.Insert, run[first].Change.Link.AssociationName);
        await InsertBoxedManyAsync(async, transaction, rows, batch, ct);
    }
}
