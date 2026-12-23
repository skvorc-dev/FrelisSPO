using Frelis.SPO.Provider.SqlServer;
using Microsoft.Data.SqlClient;
using PackageProviders;

var connectionString = Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL");
if (string.IsNullOrWhiteSpace(connectionString))
{
    if (Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL_REQUIRED") == "1")
        throw new InvalidOperationException("FRANKENSPO_MSSQL is required for the SQL Server package smoke.");
    Console.WriteLine("SQL Server package smoke skipped. FRANKENSPO_MSSQL is unset.");
    return;
}

var prefix = $"pkg_{Guid.NewGuid():N}_";
try
{
    await ProviderSmoke.VerifyAsync(new SqlServerProvider(connectionString), prefix: prefix);
}
finally
{
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
    using var builder = new SqlCommandBuilder();
    await using var cleanup = connection.CreateCommand();
    cleanup.CommandText = "DROP TABLE IF EXISTS " + builder.QuoteIdentifier(prefix + ProviderSmoke.Table);
    await cleanup.ExecuteNonQueryAsync();
}
