using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class LostConnectionTests(SqlServerFixture fixture) : Shared.LostConnectionCases(fixture), IClassFixture<SqlServerFixture>
{
    // The driver's own reconnect of an idle connection is off: it would hide the loss from Frelis SPO.
    protected override ISpoProvider NamedProvider() => new SqlServerProvider(
        new SqlConnectionStringBuilder(Db.ConnectionString) { ApplicationName = Application, ConnectRetryCount = 0 }.ConnectionString,
        options => options.Schema = ((SqlServerDatabase)Db).Schema);

    protected override void EndSessions()
    {
        SqlServerDatabase.ExecuteOnMaster($"DECLARE @s nvarchar(max) = N''; SELECT @s += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';' "
            + $"FROM sys.dm_exec_sessions WHERE program_name = N'{Application}'; EXEC(@s);");
        Assert.True(SpinWait.SpinUntil(() => Convert.ToInt64(
            SqlServerDatabase.ScalarOnMaster($"SELECT count(*) FROM sys.dm_exec_sessions WHERE program_name = N'{Application}'"), CultureInfo.InvariantCulture) == 0,
            TimeSpan.FromSeconds(20)));
    }
}
