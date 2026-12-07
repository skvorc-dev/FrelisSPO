using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Provider.SqlServer.Data;

// Batched updates and deletes (card P1.F6.10): single-row statements in one command, one round trip, with the row count of each statement.
internal sealed partial class SqlServerSpoConnection
{
    public bool BatchesWrites => true;

    public async ValueTask UpdateManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, IReadOnlyList<int> columns, int count,
        Action<ISpoRowWriter, int> write, string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (SqlServerRowTable)rows;
        var version = VersionOf(bound, versionColumn);
        var plan = bound.UpdateBatchPlan(new SpoRowUpdateKey(new SpoColumnMask(columns), versionColumn), columns, version, count);
        var prepared = ((SqlServerSpoTransaction)transaction).GetWriteBatch(plan);
        BindKeys(bound, prepared, keys, version, expectedVersions, count);
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        for (var r = 0; r < count; r++)
        {
            var writer = prepared.Writers[r];
            writer.BeginRow();
            write(writer, r);
            writer.EndRow();
        }
        await RunBatchAsync(async, prepared.Command, count, affected, cancellationToken);
    }

    public async ValueTask DeleteManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, SpoKeyValue[] keys, int count,
        string? versionColumn, long[]? expectedVersions, int[] affected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bound = (SqlServerRowTable)rows;
        var version = VersionOf(bound, versionColumn);
        var prepared = ((SqlServerSpoTransaction)transaction).GetWriteBatch(bound.DeleteBatchPlan(version, count));
        BindKeys(bound, prepared, keys, version, expectedVersions, count);
        await RunBatchAsync(async, prepared.Command, count, affected, cancellationToken);
    }

    private static Frelis.SPO.Abstractions.Schema.SchemaColumn? VersionOf(SqlServerRowTable bound, string? versionColumn) =>
        versionColumn is null ? null : bound.FindColumn(versionColumn)
            ?? throw new ArgumentException(Resources.SqlServerMessages.UnknownColumn(bound.Table.Name, versionColumn), nameof(versionColumn));

    private static void BindKeys(SqlServerRowTable bound, SqlServerPreparedWriteBatch prepared, SpoKeyValue[] keys, Frelis.SPO.Abstractions.Schema.SchemaColumn? version, long[]? expectedVersions, int count)
    {
        var keyColumns = bound.PrimaryKeyColumns;
        var table = bound.Table;
        for (var r = 0; r < count; r++)
        {
            var key = keys[r];
            if (key.Count != keyColumns.Length)
                throw new ArgumentException(Resources.SqlServerMessages.KeyValueCountMismatch(table.Name, keyColumns.Length, key.Count), nameof(keys));
            for (var i = 0; i < keyColumns.Length; i++)
                prepared.KeyParameters[r][i].Value = SqlServerValueConverter.ToStored(keyColumns[i], key.ValueAt(i), table.Name);
            if (version is not null)
                prepared.VersionParameters[r]!.Value = SqlServerValueConverter.ToStored(version, expectedVersions![r], table.Name);
        }
    }

    // The rows each statement changed: every statement is followed by SELECT @@ROWCOUNT, so the reader holds one result of one number per statement.
    private async ValueTask RunBatchAsync(bool async, SqlCommand command, int count, int[] affected, CancellationToken cancellationToken)
    {
        var traced = Trace?.Start(command);
        try
        {
            var total = 0;
            var reader = async ? await command.ExecuteReaderAsync(cancellationToken) : command.ExecuteReader();
            try
            {
                for (var s = 0; s < count; s++)
                {
                    if (!(async ? await reader.ReadAsync(cancellationToken) : reader.Read()))
                        throw new InvalidOperationException("A batched statement returned no row count.");
                    affected[s] = reader.GetInt32(0);
                    total += affected[s];
                    if (async) await reader.NextResultAsync(cancellationToken);
                    else reader.NextResult();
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
