using Npgsql;
using NpgsqlTypes;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

// Batched inserts (card P1.F6.9): one command over array parameters per table, kept for the transaction like the single-row insert.
internal sealed partial class PostgreSqlSpoTransaction
{
    private Dictionary<PostgreSqlRowTable, PostgreSqlPreparedInsertBatch>? _insertBatches;

    internal PostgreSqlPreparedInsertBatch GetInsertBatch(PostgreSqlRowTable table)
    {
        if (_insertBatches is not null && _insertBatches.TryGetValue(table, out var cached))
            return cached;

        var plan = table.InsertBatchPlan();
        var (command, writer, buffers) = PrepareArrayBatch(plan.Text, plan.TableName, plan.SlotColumns, plan.SlotBuffers, plan.ParameterColumns);
        var prepared = new PostgreSqlPreparedInsertBatch(command, writer, buffers);
        (_insertBatches ??= new(ReferenceEqualityComparer.Instance))[table] = prepared;
        return prepared;
    }

    private Dictionary<PostgreSqlWriteBatchPlan, PostgreSqlPreparedWriteBatch>? _writeBatches;

    // Updates and deletes (card P1.F6.10): one command per plan, kept for the transaction; the plan is cached on the table, so it is found by reference.
    internal PostgreSqlPreparedWriteBatch GetWriteBatch(PostgreSqlWriteBatchPlan plan)
    {
        if (_writeBatches is not null && _writeBatches.TryGetValue(plan, out var cached))
            return cached;

        var (command, writer, buffers) = PrepareArrayBatch(plan.Text, plan.TableName, plan.SlotColumns, plan.SlotBuffers, plan.ParameterColumns);
        var prepared = new PostgreSqlPreparedWriteBatch(command, writer, buffers, plan.ChangeCount, plan.KeyCount);
        (_writeBatches ??= new(ReferenceEqualityComparer.Instance))[plan] = prepared;
        return prepared;
    }

    private (NpgsqlCommand Command, PostgreSqlArrayRowWriter Writer, PostgreSqlArrayBuffer[] Buffers) PrepareArrayBatch(
        string text, string tableName, Frelis.SPO.Abstractions.Schema.SchemaColumn?[] slotColumns, int[] slotBuffers,
        Frelis.SPO.Abstractions.Schema.SchemaColumn[] parameterColumns)
    {
        var command = owner.RowCommand(Inner, text);
        var buffers = new PostgreSqlArrayBuffer[parameterColumns.Length];
        for (var i = 0; i < buffers.Length; i++)
        {
            var column = parameterColumns[i];
            buffers[i] = PostgreSqlArrayBuffer.Create(column);
            var parameter = new NpgsqlParameter
            {
                ParameterName = PostgreSqlDialect.Instance.ParameterMarker(i),
                NpgsqlDbType = NpgsqlDbType.Array | PostgreSqlArrayBuffer.BaseType(column),
            };
            command.Parameters.Add(parameter);
            ParameterField.Bind(parameter, column);
        }
        var bySlot = new PostgreSqlArrayBuffer?[slotBuffers.Length];
        for (var slot = 0; slot < bySlot.Length; slot++)
            bySlot[slot] = slotBuffers[slot] >= 0 ? buffers[slotBuffers[slot]] : null;
        var writer = new PostgreSqlArrayRowWriter(tableName, slotColumns, bySlot);
        PreparedCommandCount++;
        owner.LastSaveCommandCount++;
        return (command, writer, buffers);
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
}

/// <summary>The command of a batched write with the array buffer behind each of its parameters; the buffers are refilled for every run.</summary>
internal sealed record PostgreSqlPreparedWriteBatch(NpgsqlCommand Command, PostgreSqlArrayRowWriter Writer, PostgreSqlArrayBuffer[] Buffers, int ChangeCount, int KeyCount)
{
    /// <summary>Empties every buffer for the next run.</summary>
    public void Reset()
    {
        foreach (var buffer in Buffers)
            buffer.Clear();
    }

    /// <summary>Hands the filled lists to the parameters and checks they have one length: <c>unnest</c> would pad a shorter array with NULL.</summary>
    public void Seal(int count)
    {
        for (var i = 0; i < Buffers.Length; i++)
        {
            if (Buffers[i].Count != count)
                throw new InvalidOperationException($"A batched write array holds {Buffers[i].Count} value(s) for {count} row(s).");
            Command.Parameters[i].Value = Buffers[i].Values;
        }
    }
}

/// <summary>The command of a batched insert with the array buffer behind each of its column parameters; the buffers are refilled for every run.</summary>
internal sealed record PostgreSqlPreparedInsertBatch(NpgsqlCommand Command, PostgreSqlArrayRowWriter Writer, PostgreSqlArrayBuffer[] Buffers)
{
    /// <summary>Empties every buffer for the next run.</summary>
    public void Reset()
    {
        foreach (var buffer in Buffers)
            buffer.Clear();
    }

    /// <summary>Hands the filled lists to the parameters and checks they have one length: <c>unnest</c> would pad a shorter array with NULL.</summary>
    public void Seal(int count)
    {
        for (var i = 0; i < Buffers.Length; i++)
        {
            if (Buffers[i].Count != count)
                throw new InvalidOperationException($"A batched insert array holds {Buffers[i].Count} value(s) for {count} row(s).");
            Command.Parameters[i].Value = Buffers[i].Values;
        }
    }
}
