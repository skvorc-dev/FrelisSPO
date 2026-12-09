using System.Collections.Concurrent;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>A table bound for typed row access on PostgreSQL (D-107): the slot binding for reads and inserts, and the insert statement text.</summary>
/// <remarks>
/// A row is read with all columns in schema order, so a slot's ordinal is its column's position; an insert names the parameter of column
/// <c>i</c> <c>@p{i}</c>, as <see cref="SqlRenderer.Insert"/> does. Immutable once built; UPDATE plans are cached by column set (P1.F6a.2).
/// </remarks>
internal sealed class PostgreSqlRowTable : SpoRowTable
{
    private readonly SchemaColumn?[] _columns;
    private readonly int[] _noOrdinals;
    private readonly SqlRenderer _renderer;
    private readonly ConcurrentDictionary<SpoRowUpdateKey, PostgreSqlRowUpdatePlan> _updates = new();
    private PostgreSqlInsertBatchPlan? _insertBatch;
    private readonly ConcurrentDictionary<SpoRowUpdateKey, PostgreSqlWriteBatchPlan> _writeBatches = new();

    /// <summary>The most UPDATE plans kept per table. A table has one plan per set of changed columns, which can be very many for a wide table; past this number the cache starts again.</summary>
    internal const int MaxUpdatePlans = 256;

    /// <summary>The number of cached UPDATE plans; for the tests.</summary>
    internal int UpdatePlanCount => _updates.Count;

    public PostgreSqlRowTable(SchemaTable table, IReadOnlyList<int> columnSlots, SqlRenderer renderer, Frelis.SPO.Core.Schema.ExistingColumnMap? existingColumns = null)
        : base(table, columnSlots, existingColumns)
    {
        var (columns, positions) = BySlot();
        _columns = columns;
        _noOrdinals = Enumerable.Repeat(-1, SlotCount).ToArray();
        _renderer = renderer;
        Binding = new PostgreSqlRowBinding(table.Name, columns, positions,
            [.. positions.Select(p => p < 0 ? null : PostgreSqlDialect.Instance.ParameterMarker(p))]);
        // The text does not depend on the values, only on the table; the values are written by slot into typed parameters.
        InsertText = renderer.Insert(table, [.. table.Columns.Select(_ => (object)DBNull.Value)]).Text;
    }

    /// <summary>Slot → column, ordinal (its schema position) and insert parameter name.</summary>
    public PostgreSqlRowBinding Binding { get; }

    /// <summary>The INSERT statement of every column.</summary>
    public string InsertText { get; }

    /// <summary>The one-statement batched INSERT of the table (card P1.F6.9); the text does not depend on the row count, so one plan serves every batch.</summary>
    public PostgreSqlInsertBatchPlan InsertBatchPlan() =>
        _insertBatch ??= new PostgreSqlInsertBatchPlan(PostgreSqlArrayStatements.Insert(Table), Table.Name, _columns, Binding.Ordinals, [.. Table.Columns]);

    /// <summary>The binding of an UPDATE that sets <paramref name="columns"/> (schema positions) in order: the k-th set column takes <c>@p{k}</c>.</summary>
    public PostgreSqlRowBinding UpdateBinding(IReadOnlyList<int> columns)
    {
        var names = new string?[SlotCount];
        for (var k = 0; k < columns.Count; k++)
            names[ColumnSlots[columns[k]]] = PostgreSqlDialect.Instance.ParameterMarker(k);
        return new PostgreSqlRowBinding(Table.Name, _columns, _noOrdinals, names);
    }

    /// <summary>The rendered UPDATE statement, slot binding and WHERE parameter names for <paramref name="columns"/> and <paramref name="versionColumn"/>, built once per shape.</summary>
    /// <param name="key">The shape: the columns, the version column and the number of companies.</param>
    /// <param name="columns">The columns to set, by schema position.</param>
    /// <param name="versionColumn">The version column, or null.</param>
    /// <param name="keyed">A company-owned table's copy with the active companies (card P1.F6.3), whose condition follows the key; null for <see cref="SpoRowTable.Table"/>.
    /// Only the number of its companies shapes the text.</param>
    public PostgreSqlRowUpdatePlan UpdatePlan(SpoRowUpdateKey key, IReadOnlyList<int> columns, SchemaColumn? versionColumn, SchemaTable? keyed = null)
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
            keyParameters[i] = PostgreSqlDialect.Instance.ParameterMarker(columns.Count + i);
        // The company condition's parameter follows the key's, the version's follows it (the order the renderer adds them in).
        var companyParameters = new string[statement.Parameters.Count - columns.Count - keys.Length - (versionColumn is null ? 0 : 1)];
        for (var i = 0; i < companyParameters.Length; i++)
            companyParameters[i] = PostgreSqlDialect.Instance.ParameterMarker(columns.Count + keys.Length + i);
        var versionParameter = versionColumn is not null
            ? PostgreSqlDialect.Instance.ParameterMarker(columns.Count + PrimaryKeyColumns.Length + companyParameters.Length) : null;
        // Bounded: clearing only means the next saves render their statements again. A plan in use stays alive with its command.
        if (_updates.Count >= MaxUpdatePlans)
            _updates.Clear();
        return _updates.GetOrAdd(key, new PostgreSqlRowUpdatePlan(text, binding, versionColumn, keyParameters, versionParameter, companyParameters));
    }

    /// <summary>The one-statement batched UPDATE of one shape (card P1.F6.10); the text does not depend on the row count, so one plan serves every batch.</summary>
    public PostgreSqlWriteBatchPlan UpdateBatchPlan(SpoRowUpdateKey key, IReadOnlyList<int> columns, SchemaColumn? versionColumn)
    {
        if (_writeBatches.TryGetValue(key, out var cached))
            return cached;
        var changes = new SchemaColumn[columns.Count];
        var slotBuffers = new int[SlotCount];
        Array.Fill(slotBuffers, -1);
        for (var i = 0; i < changes.Length; i++)
        {
            changes[i] = Table.Columns[columns[i]];
            slotBuffers[ColumnSlots[columns[i]]] = i;
        }
        var text = PostgreSqlArrayStatements.Update(Table, changes, PrimaryKeyColumns, versionColumn);
        if (_writeBatches.Count >= MaxUpdatePlans)
            _writeBatches.Clear();
        return _writeBatches.GetOrAdd(key, new PostgreSqlWriteBatchPlan(text, Table.Name, _columns, slotBuffers, [.. changes, .. PrimaryKeyColumns, .. versionColumn is null ? [] : new[] { versionColumn }], changes.Length, PrimaryKeyColumns.Length, versionColumn is not null));
    }

    /// <summary>The one-statement batched DELETE of one shape (card P1.F6.10).</summary>
    public PostgreSqlWriteBatchPlan DeleteBatchPlan(SchemaColumn? versionColumn)
    {
        // A delete has no changed columns: the update key's mask is empty, and the version column's name tells the shapes apart.
        var key = new SpoRowUpdateKey(new SpoColumnMask([]), "delete:" + versionColumn?.Name);
        if (_writeBatches.TryGetValue(key, out var cached))
            return cached;
        var text = PostgreSqlArrayStatements.Delete(Table, PrimaryKeyColumns, versionColumn);
        if (_writeBatches.Count >= MaxUpdatePlans)
            _writeBatches.Clear();
        return _writeBatches.GetOrAdd(key, new PostgreSqlWriteBatchPlan(text, Table.Name, _columns, [], [.. PrimaryKeyColumns, .. versionColumn is null ? [] : new[] { versionColumn }], 0, PrimaryKeyColumns.Length, versionColumn is not null));
    }
}

/// <summary>The rendered UPDATE statement and parameter bindings for one (table, column set, version column) shape on PostgreSQL (P1.F6a.2).</summary>
internal sealed record PostgreSqlRowUpdatePlan(
    string Text,
    PostgreSqlRowBinding Binding,
    SchemaColumn? VersionColumn,
    string[] KeyParameters,
    string? VersionParameter,
    string[] CompanyParameters);

/// <summary>The one-statement batched INSERT of one table (card P1.F6.9): the text, the slot-to-array map, and the columns of the array parameters.</summary>
internal sealed record PostgreSqlInsertBatchPlan(string Text, string TableName, SchemaColumn?[] SlotColumns, int[] SlotBuffers, SchemaColumn[] ParameterColumns);

/// <summary>The one-statement batched UPDATE or DELETE of one shape (card P1.F6.10): the text, the slot-to-array map, and the columns of the array parameters (changes, keys, expected version).</summary>
internal sealed record PostgreSqlWriteBatchPlan(string Text, string TableName, SchemaColumn?[] SlotColumns, int[] SlotBuffers, SchemaColumn[] ParameterColumns, int ChangeCount, int KeyCount, bool HasVersion);
