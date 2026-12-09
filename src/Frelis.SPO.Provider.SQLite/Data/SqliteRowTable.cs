using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>A table bound for typed row access on SQLite (D-107): the slot binding for reads and inserts, and the insert statement text.</summary>
/// <remarks>
/// A row is read with all columns in schema order, so a slot's ordinal is its column's position; an insert names the parameter of column
/// <c>i</c> <c>$p{i}</c>, as <see cref="SqlRenderer.Insert"/> does. Immutable once built; UPDATE plans are cached by column set (P1.F6a.2).
/// </remarks>
internal sealed class SqliteRowTable : SpoRowTable
{
    private readonly SchemaColumn?[] _columns;
    private readonly int[] _noOrdinals;
    private readonly SqlRenderer _renderer;
    private readonly ConcurrentDictionary<SpoRowUpdateKey, SqliteRowUpdatePlan> _updates = new();
    private readonly ConcurrentDictionary<int, SqliteInsertBatchPlan> _batches = new();

    /// <summary>The most UPDATE plans kept per table. A table has one plan per set of changed columns, which can be very many for a wide table; past this number the cache starts again.</summary>
    internal const int MaxUpdatePlans = 256;

    /// <summary>The number of cached UPDATE plans; for the tests.</summary>
    internal int UpdatePlanCount => _updates.Count;

    public SqliteRowTable(SchemaTable table, IReadOnlyList<int> columnSlots, SqlRenderer renderer, Frelis.SPO.Core.Schema.ExistingColumnMap? existingColumns = null)
        : base(table, columnSlots, existingColumns)
    {
        var (columns, positions) = BySlot();
        _columns = columns;
        _noOrdinals = Enumerable.Repeat(-1, SlotCount).ToArray();
        _renderer = renderer;
        Binding = new SqliteRowBinding(table.Name, columns, positions,
            [.. positions.Select(p => p < 0 ? null : SqliteDialect.Instance.ParameterMarker(p))]);
        // The text does not depend on the values, only on the table; the values are written by slot into typed parameters.
        InsertText = renderer.Insert(table, [.. table.Columns.Select(_ => (object)DBNull.Value)]).Text;
    }

    /// <summary>Slot → column, ordinal (its schema position) and insert parameter name.</summary>
    public SqliteRowBinding Binding { get; }

    /// <summary>The INSERT statement of every column.</summary>
    public string InsertText { get; }

    /// <summary>The multi-row INSERT of <paramref name="rows"/> rows (card P1.F6.9) with the slot binding of each row, built once per row count; the counts are the few bucket sizes of a commit.</summary>
    public SqliteInsertBatchPlan InsertBatchPlan(int rows) => _batches.GetOrAdd(rows, static (count, self) => self.BuildBatch(count), this);

    private SqliteInsertBatchPlan BuildBatch(int rows)
    {
        var columnCount = Table.Columns.Count;
        var bindings = new SqliteRowBinding[rows];
        for (var r = 0; r < rows; r++)
        {
            var names = new string?[SlotCount];
            for (var slot = 0; slot < names.Length; slot++)
                if (Binding.Ordinals[slot] >= 0)
                    names[slot] = SqliteDialect.Instance.ParameterMarker((r * columnCount) + Binding.Ordinals[slot]);
            bindings[r] = new SqliteRowBinding(Table.Name, Binding.Columns, Binding.Ordinals, names);
        }
        return new SqliteInsertBatchPlan(_renderer.InsertMany(Table, rows), bindings);
    }

    /// <summary>The binding of an UPDATE that sets <paramref name="columns"/> (schema positions) in order: the k-th set column takes <c>$p{k}</c>.</summary>
    public SqliteRowBinding UpdateBinding(IReadOnlyList<int> columns)
    {
        var names = new string?[SlotCount];
        for (var k = 0; k < columns.Count; k++)
            names[ColumnSlots[columns[k]]] = SqliteDialect.Instance.ParameterMarker(k);
        return new SqliteRowBinding(Table.Name, _columns, _noOrdinals, names);
    }

    /// <summary>The rendered UPDATE statement, slot binding and WHERE parameter names for <paramref name="columns"/> and <paramref name="versionColumn"/>, built once per shape.</summary>
    /// <param name="key">The shape: the columns, the version column and the number of companies.</param>
    /// <param name="columns">The columns to set, by schema position.</param>
    /// <param name="versionColumn">The version column, or null.</param>
    /// <param name="keyed">A company-owned table's copy with the active companies (card P1.F6.3), whose condition follows the key; null for <see cref="SpoRowTable.Table"/>.
    /// Only the number of its companies shapes the text.</param>
    public SqliteRowUpdatePlan UpdatePlan(SpoRowUpdateKey key, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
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
            keyParameters[i] = SqliteDialect.Instance.ParameterMarker(columns.Count + i);
        // The company condition's parameters follow the key's, the version's follows them (the order the renderer adds them in).
        var companyParameters = new string[statement.Parameters.Count - columns.Count - keys.Length - (versionColumn is null ? 0 : 1)];
        for (var i = 0; i < companyParameters.Length; i++)
            companyParameters[i] = SqliteDialect.Instance.ParameterMarker(columns.Count + keys.Length + i);
        var versionParameter = versionColumn is not null
            ? SqliteDialect.Instance.ParameterMarker(columns.Count + PrimaryKeyColumns.Length + companyParameters.Length) : null;
        // Bounded: clearing only means the next saves render their statements again. A plan in use stays alive with its command.
        if (_updates.Count >= MaxUpdatePlans)
            _updates.Clear();
        return _updates.GetOrAdd(key, new SqliteRowUpdatePlan(text, binding, versionColumn, keyParameters, versionParameter, companyParameters));
    }
}

/// <summary>The rendered UPDATE statement and parameter bindings for one (table, column set, version column) shape on SQLite (P1.F6a.2).</summary>
internal sealed record SqliteRowUpdatePlan(
    string Text,
    SqliteRowBinding Binding,
    SchemaColumn? VersionColumn,
    string[] KeyParameters,
    string? VersionParameter,
    string[] CompanyParameters);

/// <summary>The multi-row INSERT statement of one table and row count, with the slot binding of each row (card P1.F6.9).</summary>
internal sealed record SqliteInsertBatchPlan(string Text, SqliteRowBinding[] Bindings);
