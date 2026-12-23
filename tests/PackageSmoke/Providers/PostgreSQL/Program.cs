using Frelis.SPO.Provider.PostgreSQL;
using Npgsql;
using PackageProviders;

var connectionString = Environment.GetEnvironmentVariable("FRANKENSPO_PG");
if (string.IsNullOrWhiteSpace(connectionString))
{
    if (Environment.GetEnvironmentVariable("FRANKENSPO_PG_REQUIRED") == "1")
        throw new InvalidOperationException("FRANKENSPO_PG is required for the PostgreSQL package smoke.");
    Console.WriteLine("PostgreSQL package smoke skipped. FRANKENSPO_PG is unset.");
    return;
}

var prefix = $"pkg_{Guid.NewGuid():N}_";
await using var dataSource = NpgsqlDataSource.Create(connectionString);
try
{
    await ProviderSmoke.VerifyAsync(new PostgreSqlProvider(dataSource), prefix: prefix);
}
finally
{
    await using var connection = await dataSource.OpenConnectionAsync();
    using var builder = new NpgsqlCommandBuilder();
    await using var cleanup = connection.CreateCommand();
    cleanup.CommandText = "DROP TABLE IF EXISTS " + builder.QuoteIdentifier(prefix + ProviderSmoke.Table);
    await cleanup.ExecuteNonQueryAsync();
}
