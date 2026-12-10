using Microsoft.Data.SqlClient;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

// Multi-row inserts (card P1.F6.9): one command per table and row count, kept for the transaction like the single-row insert.
internal sealed partial class SqlServerSpoTransaction
{
    private Dictionary<(SqlServerRowTable Table, int Rows), SqlServerPreparedInsertBatch>? _insertBatches;

    internal SqlServerPreparedInsertBatch GetInsertBatch(SqlServerRowTable table, int rows)
    {
        if (_insertBatches is not null && _insertBatches.TryGetValue((table, rows), out var cached))
            return cached;

        var plan = table.InsertBatchPlan(rows);
        var command = owner.RowCommand(Inner, plan.Text);
        var writers = new SqlServerRowWriter[rows];
        for (var r = 0; r < rows; r++)
            writers[r] = new SqlServerRowWriter(command, plan.Bindings[r]);
        PreparedCommandCount++;
        owner.LastSaveCommandCount++;
        var prepared = new SqlServerPreparedInsertBatch(command, writers);
        (_insertBatches ??= new(InsertBatchKeyComparer.Instance))[(table, rows)] = prepared;
        return prepared;
    }

    private Dictionary<SqlServerWriteBatchPlan, SqlServerPreparedWriteBatch>? _writeBatches;

    // Updates and deletes (card P1.F6.10): one command per plan, kept for the transaction; the plan is cached on the table, so it is found by reference.
    internal SqlServerPreparedWriteBatch GetWriteBatch(SqlServerWriteBatchPlan plan)
    {
        if (_writeBatches is not null && _writeBatches.TryGetValue(plan, out var cached))
            return cached;

        var rows = plan.Rows;
        var command = owner.RowCommand(Inner, plan.Text);
        var writers = new SqlServerRowWriter[plan.Bindings.Length];
        for (var r = 0; r < writers.Length; r++)
            writers[r] = new SqlServerRowWriter(command, plan.Bindings[r]);
        var keys = new SqlParameter[rows][];
        var versions = new SqlParameter?[rows];
        for (var r = 0; r < rows; r++)
        {
            keys[r] = new SqlParameter[plan.KeyCount];
            for (var k = 0; k < plan.KeyCount; k++)
            {
                keys[r][k] = new SqlParameter { ParameterName = SqlServerDialect.Marker((r * plan.Stride) + plan.ColumnCount + k) };
                command.Parameters.Add(keys[r][k]);
                ParameterField.Bind(keys[r][k], plan.KeyColumns[k]);
            }
            if (plan.VersionColumn is { } version)
            {
                versions[r] = new SqlParameter { ParameterName = SqlServerDialect.Marker((r * plan.Stride) + plan.ColumnCount + plan.KeyCount) };
                command.Parameters.Add(versions[r]!);
                ParameterField.Bind(versions[r]!, version);
            }
        }
        PreparedCommandCount++;
        owner.LastSaveCommandCount++;
        var prepared = new SqlServerPreparedWriteBatch(command, writers, keys, versions);
        (_writeBatches ??= new(ReferenceEqualityComparer.Instance))[plan] = prepared;
        return prepared;
    }

    private void DisposeInsertBatches()
    {
        if (_writeBatches is not null)
        {
            foreach (var entry in _writeBatches.Values)
                entry.Command.Dispose();
            _writeBatches.Clear();
        }
        if (_insertBatches is null)
            return;
        foreach (var entry in _insertBatches.Values)
            entry.Command.Dispose();
        _insertBatches.Clear();
    }

    // A table is compared by reference, as the other prepared commands are.
    private sealed class InsertBatchKeyComparer : IEqualityComparer<(SqlServerRowTable Table, int Rows)>
    {
        public static readonly InsertBatchKeyComparer Instance = new();

        public bool Equals((SqlServerRowTable Table, int Rows) x, (SqlServerRowTable Table, int Rows) y) => ReferenceEquals(x.Table, y.Table) && x.Rows == y.Rows;

        public int GetHashCode((SqlServerRowTable Table, int Rows) key) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Table), key.Rows);
    }
}

internal sealed record SqlServerPreparedWriteBatch(SqlCommand Command, SqlServerRowWriter[] Writers, SqlParameter[][] KeyParameters, SqlParameter?[] VersionParameters);

internal sealed record SqlServerPreparedInsertBatch(SqlCommand Command, SqlServerRowWriter[] Writers);
