using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Data;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Updating can both change the schema and read the catalog. Keep it apart from other schema-changing tests.
[Collection(SchemaChangeCollection.Name)]
public sealed class UpdateScriptTests(SqlServerFixture fixture) : Conformance.UpdateScriptTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override async Task ObserveConcurrentUpdateAsync(ISpoObjectSpace lockHolder, Task contender)
    {
        using var limit = new CancellationTokenSource(ConcurrentUpdateLimit);
        var connection = (SqlServerSpoConnection)((SpoObjectSpace)lockHolder).RowConnection!;
        using var session = new SqlCommand("SELECT @@SPID", connection.Connection, connection.CurrentInner);
        var holder = Convert.ToInt16(await session.ExecuteScalarAsync(limit.Token), CultureInfo.InvariantCulture);

        await using var watcher = new SqlConnection(Db.ConnectionString);
        await watcher.OpenAsync(limit.Token);
        using var wait = watcher.CreateCommand();
        wait.CommandText = "SELECT count(*) FROM sys.dm_exec_requests r " +
            "JOIN sys.dm_tran_locks l ON l.request_session_id = r.session_id " +
            "WHERE r.blocking_session_id = @holder AND l.resource_type = N'APPLICATION' " +
            "AND l.resource_database_id = DB_ID() AND l.request_status = N'WAIT'";
        wait.Parameters.Add(new SqlParameter("@holder", SqlDbType.SmallInt) { Value = holder });

        while (Convert.ToInt32(await wait.ExecuteScalarAsync(limit.Token), CultureInfo.InvariantCulture) == 0)
        {
            Assert.False(contender.IsCompleted, contender.Exception?.ToString() ?? "the second update did not wait for the first");
            await Task.WhenAny(contender, Task.Delay(10, limit.Token));
        }
    }
}
