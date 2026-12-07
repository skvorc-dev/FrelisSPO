using Npgsql;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

// Batched updates and deletes (card P1.F6.10): one statement over array parameters per batch, one round trip, the matched rows returned by position.
internal sealed partial class PostgreSqlSpoConnection
{
    public bool BatchesWrites => true;

    public async ValueTask UpdateManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, IReadOnlyList<int> columns, int count,
        Action<ISpoRowWriter, int> write, string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (PostgreSqlRowTable)rows;
        var version = VersionOf(bound, versionColumn);
        var plan = bound.UpdateBatchPlan(new SpoRowUpdateKey(new SpoColumnMask(columns), versionColumn), columns, version);
        var prepared = ((PostgreSqlSpoTransaction)transaction).GetWriteBatch(plan);
        prepared.Reset();
        BindKeys(bound, prepared, keys, version, expectedVersions, count);
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        var writer = prepared.Writer;
        for (var r = 0; r < count; r++)
        {
            writer.BeginRow(r);
            write(writer, r);
            writer.EndRow();
        }
        prepared.Seal(count);
        await RunBatchAsync(async, prepared.Command, count, affected, cancellationToken);
    }

    public async ValueTask DeleteManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, int count,
        string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bound = (PostgreSqlRowTable)rows;
        var version = VersionOf(bound, versionColumn);
        var prepared = ((PostgreSqlSpoTransaction)transaction).GetWriteBatch(bound.DeleteBatchPlan(version));
        prepared.Reset();
        BindKeys(bound, prepared, keys, version, expectedVersions, count);
        prepared.Seal(count);
        await RunBatchAsync(async, prepared.Command, count, affected, cancellationToken);
    }

    private static Frelis.SPO.Abstractions.Schema.SchemaColumn? VersionOf(PostgreSqlRowTable bound, string? versionColumn) =>
        versionColumn is null ? null : bound.FindColumn(versionColumn)
            ?? throw new ArgumentException(Resources.PostgreSqlMessages.UnknownColumn(bound.Table.Name, versionColumn), nameof(versionColumn));

    private static void BindKeys(PostgreSqlRowTable bound, PostgreSqlPreparedWriteBatch prepared, SpoKeyValue[] keys, Frelis.SPO.Abstractions.Schema.SchemaColumn? version, long[]? expectedVersions, int count)
    {
        var keyColumns = bound.PrimaryKeyColumns;
        var table = bound.Table;
        for (var r = 0; r < count; r++)
        {
            var key = keys[r];
            if (key.Count != keyColumns.Length)
                throw new ArgumentException(Resources.PostgreSqlMessages.KeyValueCountMismatch(table.Name, keyColumns.Length, key.Count), nameof(keys));
            for (var i = 0; i < keyColumns.Length; i++)
                prepared.Buffers[prepared.ChangeCount + i].SetBoxed(r, PostgreSqlValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name));
            if (version is not null)
                prepared.Buffers[prepared.ChangeCount + keyColumns.Length].SetBoxed(r, PostgreSqlValueConverter.ToStored(version, expectedVersions![r], table.Name));
        }
    }

    // The rows the statement changed: it returns the 1-based input position of each matched row, in no defined order. A row that is not returned
    // was not changed (a version conflict or a missing row); the caller names it by position.
    private async ValueTask RunBatchAsync(bool async, NpgsqlCommand command, int count, int[] affected, CancellationToken cancellationToken)
    {
        var traced = Trace?.Start(command);
        try
        {
            Array.Clear(affected, 0, count);
            var total = 0;
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                while (async ? await reader.ReadAsync(cancellationToken) : reader.Read())
                {
                    var position = reader.GetInt64(0) - 1;
                    if ((ulong)position >= (ulong)count || affected[position] != 0)
                        throw new InvalidOperationException("A batched statement returned an unknown or repeated row position.");
                    affected[position] = 1;
                    total++;
                }
            }
            finally
            {
                if (async) await reader.DisposeAsync();
                else reader.Dispose();
            }
            traced?.Finish(total);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
    }
}
