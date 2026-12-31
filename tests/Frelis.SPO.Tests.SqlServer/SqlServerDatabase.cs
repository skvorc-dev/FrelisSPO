using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The database of one test: a schema of its own in a run database, or a separate database
/// when two providers must use the same schema name.
/// </summary>
public sealed partial class SqlServerDatabase : ProviderDatabase
{
    private readonly string _connectionString;
    private RunDatabase? _run;
    private string? _ownDatabase;

    public SqlServerDatabase()
    {
        _run = RentRunDatabase();
        DatabaseName = _run.Name;
        _connectionString = ConnectionStringFor(DatabaseName);
        Schema = "spo_" + Guid.NewGuid().ToString("N");
        try
        {
            CreateSchema(_connectionString, Schema);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // A second database of the model of another one: the same schema name in a database of its own.
    public SqlServerDatabase(SqlServerDatabase first)
    {
        ArgumentNullException.ThrowIfNull(first);
        DatabaseName = NewDatabaseName("run");
        _ownDatabase = DatabaseName;
        _connectionString = ConnectionStringFor(DatabaseName);
        Schema = first.Schema;
        try
        {
            CreateOwnedDatabase(DatabaseName);
            CreateSchema(_connectionString, Schema);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Setup only: the schema name is new, so a statement the server ended as a deadlock victim (1205) is safe to repeat. A test body is
    // never repeated after 1205 (see SchemaChangeCollection); a test that deadlocks has to be moved, not retried.
    private static void CreateSchema(string connectionString, string schema)
    {
        const int attempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Execute(connectionString, "CREATE SCHEMA [" + schema + "]");
                return;
            }
            catch (SqlException ex) when (ex.Number == 1205 && attempt < attempts)
            {
                Thread.Sleep(100 * attempt);
            }
        }
    }

    /// <summary>The schema of this test class.</summary>
    public string Schema { get; }

    /// <summary>The connection string of the run's database.</summary>
    public override string ConnectionString => _connectionString;

    /// <summary>The physical database containing this test's schema.</summary>
    public string DatabaseName { get; }

    /// <summary>A provider on the run's database with this class's schema.</summary>
    public SqlServerProvider CreateProvider(Action<SqlServerProviderOptions>? configure = null) =>
        new(_connectionString, options =>
        {
            options.Schema = Schema;
            configure?.Invoke(options);
        });

    // Raw SQL from a test: provider tests write qualified names; the shared suites write portable SQL with unqualified,
    // double-quoted table names, which are qualified here with this database's schema.
    public override void Execute(string sql) => Execute(_connectionString, Qualify(sql));

    public override object? Scalar(string sql) => Scalar(_connectionString, Qualify(sql));

    /// <summary>The server's connection string with another database name.</summary>
    public static string ConnectionStringFor(string database) =>
        new SqlConnectionStringBuilder(SqlServerServer.RequireConnectionString()) { InitialCatalog = database }.ConnectionString;

    /// <summary>A database name no other run or test uses.</summary>
    public static string NewDatabaseName(string kind) => "spo_" + kind + "_" + Guid.NewGuid().ToString("N")[..12];

    public static void Execute(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static object? Scalar(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    /// <summary>Runs a statement on the server's <c>master</c> database, without pooling.</summary>
    public static void ExecuteOnMaster(string sql) => Execute(MasterConnectionString(), sql);

    public static object? ScalarOnMaster(string sql) => Scalar(MasterConnectionString(), sql);

    /// <summary>Whether a database of that name exists on the server.</summary>
    public static bool Exists(string database) => ScalarOnMaster("SELECT DB_ID(N'" + database.Replace("'", "''", StringComparison.Ordinal) + "')") is not null;

    /// <summary>Drops a test database, whatever is still connected to it. Best effort: it is only a test database.</summary>
    public static void Drop(string database)
    {
        try
        {
            DropDatabase(database);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
        }
    }

    private static void DropDatabase(string database)
    {
        using (var probe = new SqlConnection(ConnectionStringFor(database)))
            SqlConnection.ClearPool(probe);

        using var connection = new SqlConnection(MasterConnectionString());
        connection.Open();
        using var command = connection.CreateCommand();
        var quoted = SqlServerDatabaseCreator.Quote(database);
        command.CommandText = $"IF DB_ID(@database) IS NOT NULL BEGIN ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {quoted}; END";
        command.Parameters.AddWithValue("@database", database);
        command.ExecuteNonQuery();
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _ownDatabase, null) is { } ownDatabase)
            DropOwnedDatabase(ownDatabase);
        if (Interlocked.Exchange(ref _run, null) is { } run)
            ReturnRunDatabase(run);
    }

    private static string MasterConnectionString() =>
        new SqlConnectionStringBuilder(SqlServerServer.RequireConnectionString()) { InitialCatalog = "master", Pooling = false }.ConnectionString;

    // Best-effort sweep of leftover run and scratch databases from killed or timed-out runs, using the server's clock so
    // sys.databases.create_date is compared in the same timezone. Younger databases stay untouched for concurrent runs.
    private static void DropLeftoverDatabases()
    {
        var candidates = new List<(string Name, DateTime CreatedAt)>();
        var serverNow = DateTime.MinValue;
        try
        {
            using var connection = new SqlConnection(MasterConnectionString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT [name], [create_date], GETDATE() FROM sys.databases " +
                "WHERE [database_id] > 4 AND ([name] LIKE N'spo[_]run[_]%' OR [name] LIKE N'spo[_]scratch[_]%')";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                candidates.Add((reader.GetString(0), reader.GetDateTime(1)));
                serverNow = reader.GetDateTime(2);
            }
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            return;
        }

        if (candidates.Count == 0)
            return;

        foreach (var database in LeftoverDatabaseCleanup.SelectByCreatedAt(candidates, serverNow))
            Drop(database);
    }
}
