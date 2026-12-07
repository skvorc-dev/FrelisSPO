using Npgsql;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// One throwaway database for one test of the schema change counter: event triggers belong to a whole database, so these tests cannot
/// share the database the other suites run in. The database is dropped afterwards.
/// </summary>
public sealed class PostgreSqlCounterDatabase : IDisposable
{
    private readonly string _name = PostgreSqlDatabase.NewDatabaseName("counter");
    private readonly string _admin;

    public PostgreSqlCounterDatabase()
    {
        _admin = PostgreSqlServer.ConnectionString ?? throw new InvalidOperationException(PostgreSqlServer.Problem);
        PostgreSqlDatabase.EnsureLeftoverDatabasesDropped(_admin);
        ExecuteOn(_admin, $"CREATE DATABASE \"{_name}\"");
        DataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_admin) { Database = _name, Pooling = false }.ConnectionString);
    }

    /// <summary>The administrator's script, as shipped in <c>docs/sql</c>.</summary>
    public static string Script { get; } = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sql", "postgresql-schema-change-counter.sql"));

    public NpgsqlDataSource DataSource { get; }

    public void InstallCounter() => Execute(Script);

    public void Execute(string sql)
    {
        using var command = DataSource.CreateCommand(sql);
        command.ExecuteNonQuery();
    }

    public object? Scalar(string sql)
    {
        using var command = DataSource.CreateCommand(sql);
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    public void Dispose()
    {
        DataSource.Dispose();
        ExecuteOn(_admin, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
    }

    private static void ExecuteOn(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
