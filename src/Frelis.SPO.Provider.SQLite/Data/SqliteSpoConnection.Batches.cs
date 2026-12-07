using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.SQLite.Data;

// Multi-row inserts (card P1.F6.9).
internal sealed partial class SqliteSpoConnection
{
    public ValueTask InsertManyAsync(bool async, ISpoTransaction transaction, SpoRowTable rows, int count, Action<ISpoRowWriter, int> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(write);
        var prepared = ((SqliteSpoTransaction)transaction).GetInsertBatch((SqliteRowTable)rows, count);
        // Every value is converted while it is written, so a rejected value throws before the statement runs.
        for (var r = 0; r < count; r++)
        {
            var writer = prepared.Writers[r];
            writer.BeginRow();
            write(writer, r);
            writer.EndRow();
        }
        ExecuteWrite(prepared.Command);
        return ValueTask.CompletedTask;
    }
}
