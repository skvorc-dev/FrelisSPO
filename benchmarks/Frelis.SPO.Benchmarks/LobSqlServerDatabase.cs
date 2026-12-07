using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Benchmarks;

/// <summary>
/// A SQL Server database of one benchmark run (card P1.F12.14) on the server that <c>FRANKENSPO_MSSQL</c> names: the first open of the data
/// layer creates it with the settings the provider requires (<c>CreateOrCheck</c>), and it is dropped afterwards. The login must be allowed to
/// create databases.
/// </summary>
internal sealed class LobSqlServerDatabase : IDisposable
{
    private readonly string server;
    private readonly string name = "spo_bench_" + Guid.NewGuid().ToString("N");

    public LobSqlServerDatabase()
    {
        server = Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL") is { Length: > 0 } configured
            ? configured
            : throw new InvalidOperationException("FRANKENSPO_MSSQL is not set; the SQL Server benchmarks are filtered out without it.");
        ConnectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString;
    }

    public string ConnectionString { get; }

    public void Dispose()
    {
        SqlConnection.ClearAllPools();
        using var connection = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString);
        connection.Open();
        using var drop = connection.CreateCommand();
        // Safe: the name is a constant prefix and the digits of a new Guid.
        drop.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
        drop.ExecuteNonQuery();
    }
}
