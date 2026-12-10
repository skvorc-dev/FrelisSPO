using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>A table bound for typed row access on SQL Server (D-107): the slot binding for reads and inserts, and the insert statement text.</summary>
/// <remarks>
/// A row is read with all columns in schema order, so a slot's ordinal is its column's position; an insert names the parameter of column
/// <c>i</c> <c>@p{i}</c>, as <see cref="SqlRenderer.Insert"/> does. Immutable once built; UPDATE plans are cached by column set (P1.F6a.2).
/// </remarks>
internal sealed class SqlServerRowTable : SpoRowTable
{
    private readonly SchemaColumn?[] _columns;
    private readonly int[] _noOrdinals;
    private readonly int[] _textLengths;
    private readonly SqlRenderer _renderer;
    private readonly ConcurrentDictionary<SpoRowUpdateKey, SqlServerRowUpdatePlan> _updates = new();
    private readonly ConcurrentDictionary<int, SqlServerInsertBatchPlan> _batches = new();
    private readonly ConcurrentDictionary<(SpoRowUpdateKey Key, int Rows), SqlServerWriteBatchPlan> _writeBatches = new();

    /// <summary>The most UPDATE plans kept per table. A table has one plan per set of changed columns, which can be very many for a wide table; past this number the cache starts again.</summary>
    internal const int MaxUpdatePlans = 256;

    /// <summary>The number of cached UPDATE plans; for the tests.</summary>
    internal int UpdatePlanCount => _updates.Count;

    public SqlServerRowTable(SchemaTable table, IReadOnlyList<int> columnSlots, SqlRenderer renderer, Frelis.SPO.Core.Schema.ExistingColumnMap? existingColumns = null)
        : base(table, columnSlots, existingColumns)
    {
        var (columns, positions) = BySlot();
        _columns = columns;
        _noOrdinals = Enumerable.Repeat(-1, SlotCount).ToArray();
        _renderer = renderer;
        // The declared text length of each slot's column: the parameters carry the column's size, never the value's.
        _textLengths = [.. columns.Select(c => c is null ? 0 : SqlServerParameters.TextLength(table, c))];
        Binding = new SqlServerRowBinding(table.Name, columns, positions,
            [.. positions.Select(p => p < 0 ? null : SqlServerDialect.Marker(p))], _textLengths);
        // The text does not depend on the values, only on the table; the values are written by slot into typed parameters.
        InsertText = renderer.Insert(table, [.. table.Columns.Select(_ => (object)DBNull.Value)]).Text;
    }

    /// <summary>Slot → column, ordinal (its schema position) and insert parameter name.</summary>
    public SqlServerRowBinding Binding { get; }

    /// <summary>The INSERT statement of every column.</summary>
    public string InsertText { get; }

    /// <summary>The multi-row INSERT of <paramref name="rows"/> rows (card P1.F6.9) with the slot binding of each row, built once per row count; the counts are the few bucket sizes of a commit.</summary>
    public SqlServerInsertBatchPlan InsertBatchPlan(int rows) => _batches.GetOrAdd(rows, static (count, self) => self.BuildBatch(count), this);

    private SqlServerInsertBatchPlan BuildBatch(int rows)
    {
        var columnCount = Table.Columns.Count;
        var bindings = new SqlServerRowBinding[rows];
        for (var r = 0; r < rows; r++)
        {
            var names = new string?[SlotCount];
            for (var slot = 0; slot < names.Length; slot++)
                if (Binding.Ordinals[slot] >= 0)
                    names[slot] = SqlServerDialect.Marker((r * columnCount) + Binding.Ordinals[slot]);
            bindings[r] = new SqlServerRowBinding(Table.Name, Binding.Columns, Binding.Ordinals, names, Binding.TextLengths);
        }
        return new SqlServerInsertBatchPlan(_renderer.InsertMany(Table, rows), bindings);
    }

    /// <summary>The binding of an UPDATE that sets <paramref name="columns"/> (schema positions) in order: the k-th set column takes <c>@p{k}</c>.</summary>
    public SqlServerRowBinding UpdateBinding(IReadOnlyList<int> columns)
    {
        var names = new string?[SlotCount];
        for (var k = 0; k < columns.Count; k++)
            names[ColumnSlots[columns[k]]] = SqlServerDialect.Marker(k);
        return new SqlServerRowBinding(Table.Name, _columns, _noOrdinals, names, _textLengths);
    }

    /// <summary>The rendered UPDATE statement, slot binding and WHERE parameter names for <paramref name="columns"/> and <paramref name="versionColumn"/>, built once per shape.</summary>
    /// <param name="key">The shape: the columns, the version column and the number of companies.</param>
    /// <param name="columns">The columns to set, by schema position.</param>
    /// <param name="versionColumn">The version column, or null.</param>
    /// <param name="keyed">A company-owned table's copy with the active companies (card P1.F6.3), whose condition follows the key; null for <see cref="SpoRowTable.Table"/>.
    /// Only the number of its companies shapes the text.</param>
    public SqlServerRowUpdatePlan UpdatePlan(SpoRowUpdateKey key, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
    {
        if (_updates.TryGetValue(key, out var cached))
            return cached;

        var changes = new (SchemaColumn Column, object Value)[columns.Count];
        for (var i = 0; i < changes.Length; i++)
            changes[i] = (Table.Columns[columns[i]], DBNull.Value);

        var keys = new (SchemaColumn Column, object Value)[PrimaryKeyColumns.Length];
        for (var i = 0; i < keys.Length; i++)
            keys[i] = (PrimaryKeyColumns[i], DBNull.Value);

        (SchemaColumn, object)? version = versionColumn is { } vc ? (vc, DBNull.Value) : null;
        var statement = _renderer.Update(keyed ?? Table, changes, keys, version);
        var text = statement.Text;
        var binding = UpdateBinding(columns);
        var keyParameters = new string[PrimaryKeyColumns.Length];
        for (var i = 0; i < keyParameters.Length; i++)
            keyParameters[i] = SqlServerDialect.Marker(columns.Count + i);
        // The company condition's parameters follow the key's, the version's follows them (the order the renderer adds them in).
        var companyParameters = new string[statement.Parameters.Count - columns.Count - keys.Length - (versionColumn is null ? 0 : 1)];
        for (var i = 0; i < companyParameters.Length; i++)
            companyParameters[i] = SqlServerDialect.Marker(columns.Count + keys.Length + i);
        var versionParameter = versionColumn is not null ? SqlServerDialect.Marker(columns.Count + PrimaryKeyColumns.Length + companyParameters.Length) : null;
        // Bounded: clearing only means the next saves render their statements again. A plan in use stays alive with its command.
        if (_updates.Count >= MaxUpdatePlans)
            _updates.Clear();
        return _updates.GetOrAdd(key, new SqlServerRowUpdatePlan(text, binding, versionColumn, keyParameters, versionParameter, companyParameters));
    }

    /// <summary>
    /// The text of <paramref name="rows"/> single-row UPDATE statements of one shape, joined by semicolons, with the slot binding and the key and version
    /// parameter names of each (card P1.F6.10). Statement <c>s</c> names its parameters from <c>s * stride</c> on, so the batch has no name twice.
    /// </summary>
    public SqlServerWriteBatchPlan UpdateBatchPlan(SpoRowUpdateKey key, IReadOnlyList<int> columns, SchemaColumn? versionColumn, int rows)
    {
        if (_writeBatches.TryGetValue((key, rows), out var cached))
            return cached;
        var changes = new SchemaColumn[columns.Count];
        for (var i = 0; i < changes.Length; i++)
            changes[i] = Table.Columns[columns[i]];
        var texts = _renderer.UpdateMany(Table, changes, PrimaryKeyColumns, versionColumn, rows);
        var stride = columns.Count + PrimaryKeyColumns.Length + (versionColumn is null ? 0 : 1);
        var bindings = new SqlServerRowBinding[rows];
        for (var r = 0; r < rows; r++)
        {
            var names = new string?[SlotCount];
            for (var k = 0; k < columns.Count; k++)
                names[ColumnSlots[columns[k]]] = SqlServerDialect.Marker((r * stride) + k);
            bindings[r] = new SqlServerRowBinding(Table.Name, _columns, _noOrdinals, names, _textLengths);
        }
        if (_writeBatches.Count >= MaxUpdatePlans)
            _writeBatches.Clear();
        return _writeBatches.GetOrAdd((key, rows), new SqlServerWriteBatchPlan(string.Join(";\n", texts.Select(static x => x + ";\nSELECT @@ROWCOUNT")), rows, bindings, columns.Count, stride, PrimaryKeyColumns, versionColumn));
    }

    /// <summary>The text of <paramref name="rows"/> single-row DELETE statements of one shape, joined by semicolons (card P1.F6.10).</summary>
    public SqlServerWriteBatchPlan DeleteBatchPlan(SchemaColumn? versionColumn, int rows)
    {
        // A delete has no changed columns: the update key's mask is empty, and the version column's name tells the shapes apart.
        var key = new SpoRowUpdateKey(new SpoColumnMask([]), "delete:" + versionColumn?.Name);
        if (_writeBatches.TryGetValue((key, rows), out var cached))
            return cached;
        var texts = _renderer.DeleteMany(Table, PrimaryKeyColumns, versionColumn, rows);
        var stride = PrimaryKeyColumns.Length + (versionColumn is null ? 0 : 1);
        if (_writeBatches.Count >= MaxUpdatePlans)
            _writeBatches.Clear();
        return _writeBatches.GetOrAdd((key, rows), new SqlServerWriteBatchPlan(string.Join(";\n", texts.Select(static x => x + ";\nSELECT @@ROWCOUNT")), rows, [], 0, stride, PrimaryKeyColumns, versionColumn));
    }
}

/// <summary>The rendered UPDATE statement and parameter bindings for one (table, column set, version column) shape on SQL Server (P1.F6a.2).</summary>
internal sealed record SqlServerRowUpdatePlan(
    string Text,
    SqlServerRowBinding Binding,
    SchemaColumn? VersionColumn,
    string[] KeyParameters,
    string? VersionParameter,
    string[] CompanyParameters);

/// <summary>The multi-row INSERT statement of one table and row count, with the slot binding of each row (card P1.F6.9).</summary>
internal sealed record SqlServerInsertBatchPlan(string Text, SqlServerRowBinding[] Bindings);

/// <summary>The batch of single-row UPDATE or DELETE statements of one shape and row count (card P1.F6.10): the text, the slot binding of each statement, and where each statement's key and version parameters start.</summary>
internal sealed record SqlServerWriteBatchPlan(string Text, int Rows, SqlServerRowBinding[] Bindings, int ColumnCount, int Stride,
    SchemaColumn[] KeyColumns, SchemaColumn? VersionColumn)
{
    public int KeyCount => KeyColumns.Length;
}
