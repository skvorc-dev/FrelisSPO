using Microsoft.Data.Sqlite;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.SQLite.Data;

// Multi-row inserts (card P1.F6.9): one command per table and row count, kept for the transaction like the single-row insert.
internal sealed partial class SqliteSpoTransaction
{
    private Dictionary<(SqliteRowTable Table, int Rows), SqlitePreparedInsertBatch>? _insertBatches;

    internal SqlitePreparedInsertBatch GetInsertBatch(SqliteRowTable table, int rows)
    {
        _insertBatches ??= owner.Pooled?.InsertBatches ?? new(InsertBatchKeyComparer.Instance);
        if (_insertBatches.TryGetValue((table, rows), out var cached))
        {
            cached.Command.Transaction = Inner;
            return cached;
        }

        var plan = table.InsertBatchPlan(rows);
        var command = owner.RowCommand(Inner, plan.Text);
        var writers = new SqliteRowWriter[rows];
        for (var r = 0; r < rows; r++)
            writers[r] = new SqliteRowWriter(command, plan.Bindings[r]);
        PreparedCommandCount++;
        owner.LastSaveCommandCount++;
        var prepared = new SqlitePreparedInsertBatch(command, writers);
        _insertBatches[(table, rows)] = prepared;
        return prepared;
    }

    private void DisposeInsertBatches()
    {
        if (_insertBatches is null)
            return;
        foreach (var entry in _insertBatches.Values)
            entry.Command.Dispose();
        _insertBatches.Clear();
    }

    // A table is compared by reference, as the other prepared commands are.
    internal sealed class InsertBatchKeyComparer : IEqualityComparer<(SqliteRowTable Table, int Rows)>
    {
        public static readonly InsertBatchKeyComparer Instance = new();

        public bool Equals((SqliteRowTable Table, int Rows) x, (SqliteRowTable Table, int Rows) y) => ReferenceEquals(x.Table, y.Table) && x.Rows == y.Rows;

        public int GetHashCode((SqliteRowTable Table, int Rows) key) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(key.Table), key.Rows);
    }
}

internal sealed record SqlitePreparedInsertBatch(SqliteCommand Command, SqliteRowWriter[] Writers);
