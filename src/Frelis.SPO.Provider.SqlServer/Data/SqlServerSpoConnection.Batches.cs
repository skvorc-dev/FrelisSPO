using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Provider.SqlServer.Data;

// Multi-row inserts (card P1.F6.9).
internal sealed partial class SqlServerSpoConnection
{
    public async ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, int count, Action<ISpoRowWriter, int> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var bound = (SqlServerRowTable)rows;
        var prepared = ((SqlServerSpoTransaction)transaction).GetInsertBatch(bound, count);
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        for (var r = 0; r < count; r++)
        {
            var writer = prepared.Writers[r];
            writer.BeginRow();
            write(writer, r);
            writer.EndRow();
        }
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
    }
}
