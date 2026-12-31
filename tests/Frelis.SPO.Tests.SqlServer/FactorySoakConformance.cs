using System.Data;
using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class FactorySoakTests(SqlServerFixture fixture, ITestOutputHelper output)
    : global::Frelis.SPO.Tests.Security.FactorySoakTests(fixture, output), IClassFixture<SqlServerFixture>
{
    private readonly string application = $"spo-soak-{Guid.NewGuid():N}";
    private readonly ConnectionTally checkedOut = new();

    private sealed class PoolLease(string connectionString) : IDisposable
    {
        public void Dispose()
        {
            using var connection = new SqlConnection(connectionString);
            SqlConnection.ClearPool(connection);
        }
    }

    protected override (ISpoProvider Provider, IDisposable? Lease) ExtendedProvider()
    {
        var settings = new SqlConnectionStringBuilder(Db.ConnectionString) { ApplicationName = application, Pooling = true };
        var database = (SqlServerDatabase)Db;
        var provider = new SqlServerProvider(settings.ConnectionString, options =>
        {
            options.Schema = database.Schema;
            options.OnConnectionOpened(checkedOut.Follow);
        });
        return (provider, new PoolLease(settings.ConnectionString));
    }

    protected override (int Open, int CheckedOut) SoakConnections(ISpoProvider provider) =>
        (OpenConnections(provider), checkedOut.Open);

    protected override int OpenConnections(ISpoProvider provider)
    {
        using var probe = new SqlConnection(Db.ConnectionString);
        probe.Open();
        using var command = probe.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE database_id = DB_ID() AND program_name = @application";
        command.Parameters.Add("@application", SqlDbType.NVarChar, 128).Value = application;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
