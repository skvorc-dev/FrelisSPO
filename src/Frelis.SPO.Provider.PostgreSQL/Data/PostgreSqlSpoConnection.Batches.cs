using Npgsql;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

// Batched inserts (card P1.F6.9): one statement over array parameters per batch, one round trip.
internal sealed partial class PostgreSqlSpoConnection
{
    public async ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, int count, Action<ISpoRowWriter, int> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (PostgreSqlRowTable)rows;
        var prepared = ((PostgreSqlSpoTransaction)transaction).GetInsertBatch(bound);
        prepared.Reset();
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        var writer = prepared.Writer;
        for (var r = 0; r < count; r++)
        {
            writer.BeginRow(r);
            write(writer, r);
            writer.EndRow();
        }
        prepared.Seal(count);
        var traced = Trace?.Start(prepared.Command);
        try
        {
            var affected = async ? await prepared.Command.ExecuteNonQueryAsync(cancellationToken) : prepared.Command.ExecuteNonQuery();
            traced?.Finish(affected);
        }
        catch (Exception ex) when (SpoTraceCommand.Failed(traced, ex))
        {
            throw; // never reached: the filter only reports and lets the exception pass
        }
        catch (PostgresException ex) when (PostgreSqlDialect.MapKeyTooLong(ex, bound.Table) is { } tooLong)
        {
            throw tooLong;
        }
    }
}
