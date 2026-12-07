using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The SQL Server provider against a real server (card P1.F12.1): a connection and a transaction, the activation checks on databases
/// that have one setting wrong, the creation of a missing database, an application-owned connection factory.
/// </summary>
public sealed class SqlServerActivationTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>, IDisposable
{
    private readonly Lazy<SqlServerDatabase> _database = new(fixture.CreateDatabase);
    private readonly List<string> _scratch = [];

    private SqlServerDatabase Db => _database.Value;

    public void Dispose()
    {
        foreach (var name in _scratch)
            SqlServerDatabase.Drop(name);
        if (_database.IsValueCreated)
            _database.Value.Dispose();
    }

    private static SqlServerSpoConnection Open(SqlServerProvider provider) => (SqlServerSpoConnection)((ISpoProvider)provider).Open();

    private static void Exec(SqlServerSpoConnection connection, string sql)
    {
        using var command = connection.Connection.CreateCommand();
        command.Transaction = connection.CurrentInner;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Value(SqlServerSpoConnection connection, string sql)
    {
        using var command = connection.Connection.CreateCommand();
        command.Transaction = connection.CurrentInner;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // A database made by hand with one thing different from what FrankenSPO needs; dropped after the test.
    private string Scratch(string collation, bool snapshot, bool readCommittedSnapshot, int? compatibilityLevel = null)
    {
        var name = SqlServerDatabase.NewDatabaseName("scratch");
        _scratch.Add(name);
        SqlServerDatabase.ExecuteOnMaster($"CREATE DATABASE [{name}] COLLATE {collation}");
        if (snapshot)
            SqlServerDatabase.ExecuteOnMaster($"ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON");
        if (readCommittedSnapshot)
            SqlServerDatabase.ExecuteOnMaster($"ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON");
        if (compatibilityLevel is { } level)
            SqlServerDatabase.ExecuteOnMaster($"ALTER DATABASE [{name}] SET COMPATIBILITY_LEVEL = {level}");
        return name;
    }

    private static SpoSqlServerActivationException OpenRefused(string database) =>
        Assert.Throws<SpoSqlServerActivationException>(() => Open(new SqlServerProvider(SqlServerDatabase.ConnectionStringFor(database))).Dispose());

    [ConformanceFact]
    public void AConnectionOpensAndATrivialStatementRunsThroughTheProvider()
    {
        using var connection = Open(Db.CreateProvider());

        Assert.False(connection.DatabaseMissing);
        Assert.Equal(1, Value(connection, "SELECT 1"));
        Assert.Equal(SqlServerDatabase.RunDatabaseName, Value(connection, "SELECT DB_NAME()"));
        Assert.Equal(Db.Schema, connection.Schema);
    }

    [ConformanceFact]
    public void TheDatabaseTheProviderCreatesHasTheBinaryCollationAndBothSnapshotSettings()
    {
        using var connection = Open(Db.CreateProvider());

        var facts = SqlServerActivationChecks.ReadFacts(connection.Connection, null);

        Assert.Equal("Latin1_General_100_BIN2", facts.Collation);
        Assert.True(facts.ReadCommittedSnapshot);
        Assert.Equal(1, facts.SnapshotIsolationState);
        Assert.True(facts.CompatibilityLevel >= 160);
        SqlServerActivationChecks.Check(facts);
    }

    [ConformanceFact]
    public void ATransactionCommitsRollsBackAndRollsBackWhenItIsDisposed()
    {
        using var connection = Open(Db.CreateProvider());
        var table = $"[{Db.Schema}].[tx]";
        Exec(connection, $"CREATE TABLE {table} ([id] int NOT NULL PRIMARY KEY)");

        using (var transaction = connection.BeginTransaction())
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (1)");
            // Read committed, on row versions: the level the provider opens its transactions with.
            Assert.Equal((short)2, Value(connection, "SELECT transaction_isolation_level FROM sys.dm_exec_sessions WHERE session_id = @@SPID"));
            transaction.Commit();
        }
        using (connection.BeginTransaction())
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (2)");
        }
        using (var transaction = connection.BeginTransaction())
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (3)");
            transaction.Rollback();
        }

        Assert.Equal(1, Value(connection, $"SELECT COUNT(*) FROM {table}"));
        Assert.Null(connection.CurrentInner);
    }

    [ConformanceFact]
    public async Task TheAsyncTransactionBehavesTheSame()
    {
        await using var connection = Open(Db.CreateProvider());
        var table = $"[{Db.Schema}].[tx_async]";
        Exec(connection, $"CREATE TABLE {table} ([id] int NOT NULL PRIMARY KEY)");

        await using (var transaction = await connection.BeginTransactionAsync(CancellationToken.None))
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (1)");
            await transaction.CommitAsync(CancellationToken.None);
        }
        await using (await connection.BeginTransactionAsync(CancellationToken.None))
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (2)");
        }
        await using (var transaction = await connection.BeginTransactionAsync(CancellationToken.None))
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (3)");
            await transaction.RollbackAsync(CancellationToken.None);
        }

        Assert.Equal(1, Value(connection, $"SELECT COUNT(*) FROM {table}"));
    }

    [ConformanceFact]
    public void OnTheApplicationsTransactionACommitIsASavepointAndNothingOfItsIsClosed()
    {
        var provider = Db.CreateProvider();
        var table = $"[{Db.Schema}].[app_tx]";
        Db.Execute($"CREATE TABLE {table} ([id] int NOT NULL PRIMARY KEY)");
        using var application = new SqlConnection(Db.ConnectionString);
        application.Open();
        using var applicationTransaction = application.BeginTransaction();

        provider.PrepareApplicationConnection(application, applicationTransaction);
        using (var connection = new SqlServerSpoConnection(provider, application) { OwnsConnection = false, ApplicationTransaction = applicationTransaction })
        {
            Exec(connection, $"INSERT INTO {table} ([id]) VALUES (1)");
            using (connection.BeginTransaction())
            {
                Exec(connection, $"INSERT INTO {table} ([id]) VALUES (2)"); // rolled back to the savepoint
            }
            using (var kept = connection.BeginTransaction())
            {
                Exec(connection, $"INSERT INTO {table} ([id]) VALUES (3)");
                kept.Commit();
            }
        }

        // The wrapper is gone; the application's connection and transaction are still its own.
        Assert.Equal(System.Data.ConnectionState.Open, application.State);
        applicationTransaction.Commit();
        Assert.Equal(4, Db.Scalar($"SELECT SUM([id]) FROM {table}"));
    }

    [ConformanceFact]
    public void AMissingDatabaseIsCreatedInCreateOrCheckAndRefusedInTheCheckingModes()
    {
        var name = SqlServerDatabase.NewDatabaseName("new");
        _scratch.Add(name);
        var provider = new SqlServerProvider(SqlServerDatabase.ConnectionStringFor(name));
        using var connection = Open(provider);

        Assert.True(connection.DatabaseMissing);
        foreach (var mode in new[] { SpoSchemaMode.CheckOnly, SpoSchemaMode.RequireCurrent })
        {
            var ex = Assert.Throws<SpoSqlServerActivationException>(() => connection.EnsureDatabase(mode));
            Assert.Equal((SpoSqlServerActivationKind.DatabaseMissing, "SPO1102"), (ex.Kind, ex.Code));
        }
        Assert.Equal("SPO1102", Assert.Throws<SpoSqlServerActivationException>(() => connection.Connection).Code);
        Assert.False(SqlServerDatabase.Exists(name));

        connection.EnsureDatabase(SpoSchemaMode.CreateOrCheck);

        Assert.False(connection.DatabaseMissing);
        Assert.True(SqlServerDatabase.Exists(name));
        Assert.Equal(name, Value(connection, "SELECT DB_NAME()"));
        SqlServerActivationChecks.Check(SqlServerActivationChecks.ReadFacts(connection.Connection, null));
    }

    [ConformanceFact]
    public void AModelSqlServerCannotStoreCreatesNoDatabase()
    {
        var name = SqlServerDatabase.NewDatabaseName("new");
        _scratch.Add(name);
        using var connection = Open(new SqlServerProvider(SqlServerDatabase.ConnectionStringFor(name)));
        var model = new SchemaModel([new SchemaTable("Invoice",
            [new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false), new SchemaColumn("Total", SpoStorageType.Decimal, IsNullable: false)], ["Id"])]);

        var ex = Assert.Throws<SpoSqlServerActivationException>(() => connection.EnsureSchema(model, SpoSchemaMode.CreateOrCheck));

        Assert.Equal("SPO1103", ex.Code);
        Assert.False(SqlServerDatabase.Exists(name));
    }

    [ConformanceFact]
    public void AnExistingDatabaseWithAnotherCollationIsRefusedAndNotChanged()
    {
        var name = Scratch("Latin1_General_100_CI_AS", snapshot: true, readCommittedSnapshot: true);

        var ex = OpenRefused(name);

        Assert.Equal((SpoSqlServerActivationKind.DatabaseCollation, "SPO1101"), (ex.Kind, ex.Code));
        Assert.Contains("Latin1_General_100_CI_AS", ex.Message, StringComparison.Ordinal);
        Assert.Equal("Latin1_General_100_CI_AS", SqlServerDatabase.ScalarOnMaster($"SELECT collation_name FROM sys.databases WHERE name = N'{name}'"));
    }

    [ConformanceFact]
    public void ADatabaseWithoutReadCommittedSnapshotIsRefusedAndNotChanged()
    {
        var name = Scratch(SqlServerActivationChecks.RequiredCollation, snapshot: true, readCommittedSnapshot: false);

        var ex = OpenRefused(name);

        Assert.Equal((SpoSqlServerActivationKind.ReadCommittedSnapshotOff, "SPO1096"), (ex.Kind, ex.Code));
        Assert.Equal(false, SqlServerDatabase.ScalarOnMaster($"SELECT is_read_committed_snapshot_on FROM sys.databases WHERE name = N'{name}'"));
    }

    [ConformanceFact]
    public void ADatabaseWithoutSnapshotIsolationIsRefusedAndNotChanged()
    {
        var name = Scratch(SqlServerActivationChecks.RequiredCollation, snapshot: false, readCommittedSnapshot: true);

        var ex = OpenRefused(name);

        Assert.Equal((SpoSqlServerActivationKind.SnapshotIsolationOff, "SPO1097"), (ex.Kind, ex.Code));
        Assert.Equal((byte)0, SqlServerDatabase.ScalarOnMaster($"SELECT snapshot_isolation_state FROM sys.databases WHERE name = N'{name}'"));
    }

    [ConformanceFact]
    public void ADatabaseWithALowerCompatibilityLevelIsRefused()
    {
        var name = Scratch(SqlServerActivationChecks.RequiredCollation, snapshot: true, readCommittedSnapshot: true, compatibilityLevel: 150);

        var ex = OpenRefused(name);

        Assert.Equal((SpoSqlServerActivationKind.CompatibilityLevelTooLow, "SPO1098"), (ex.Kind, ex.Code));
        Assert.Contains("150", ex.Message, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData("SET ANSI_WARNINGS OFF", "ANSI_WARNINGS")]
    [InlineData("SET ANSI_PADDING OFF", "ANSI_PADDING")]
    [InlineData("SET ANSI_NULLS OFF", "ANSI_NULLS")]
    [InlineData("SET QUOTED_IDENTIFIER OFF", "QUOTED_IDENTIFIER")]
    [InlineData("SET CONCAT_NULL_YIELDS_NULL OFF", "CONCAT_NULL_YIELDS_NULL")]
    [InlineData("SET NUMERIC_ROUNDABORT ON", "NUMERIC_ROUNDABORT")]
    public void ASessionOptionChangedInTheHookIsRefusedAndNamed(string statement, string option)
    {
        var provider = Db.CreateProvider(o => o.OnConnectionOpened(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = statement;
            command.ExecuteNonQuery();
        }));

        var ex = Assert.Throws<SpoSqlServerActivationException>(() => Open(provider).Dispose());

        Assert.Equal((SpoSqlServerActivationKind.SessionOption, "SPO1099"), (ex.Kind, ex.Code));
        Assert.Contains(option, ex.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ASessionOptionChangedOnAnApplicationConnectionIsRefused()
    {
        var provider = Db.CreateProvider();
        using var application = new SqlConnection(Db.ConnectionString);
        application.Open();
        using (var command = application.CreateCommand())
        {
            command.CommandText = "SET ANSI_NULLS OFF";
            command.ExecuteNonQuery();
        }

        var ex = Assert.Throws<SpoSqlServerActivationException>(() => provider.PrepareApplicationConnection(application, null));

        Assert.Equal("SPO1099", ex.Code);
        Assert.Equal(System.Data.ConnectionState.Open, application.State);
    }

    [ConformanceFact]
    public void TheHookRunsOnEveryOpenedConnectionAndItsFailureIsSpo1023()
    {
        var calls = 0;
        var provider = Db.CreateProvider(o => o.OnConnectionOpened(_ => calls++));
        Open(provider).Dispose();
        Open(provider).Dispose();
        Assert.Equal(2, calls);

        var failing = Db.CreateProvider(o => o.OnConnectionOpened(_ => throw new InvalidOperationException("hook")));
        var ex = Assert.Throws<SpoSqlServerActivationException>(() => Open(failing).Dispose());

        Assert.Equal((SpoSqlServerActivationKind.ConnectionHook, "SPO1023"), (ex.Kind, ex.Code));
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [ConformanceFact]
    public void AnApplicationOwnedConnectionFactoryIsUsedAsItIs()
    {
        const string marker = "spo-factory-test";
        var calls = 0;
        var connectionString = new SqlConnectionStringBuilder(Db.ConnectionString) { ApplicationName = marker }.ConnectionString;
        var provider = new SqlServerProvider(() =>
        {
            calls++;
            return new SqlConnection(connectionString);
        });

        using (var connection = Open(provider))
        {
            Assert.Equal(marker, Value(connection, "SELECT APP_NAME()"));
            Assert.Equal("dbo", connection.Schema);
        }
        using (var connection = Open(provider))
        {
            Assert.Equal(1, Value(connection, "SELECT 1"));
        }

        Assert.Equal(2, calls);
    }

    [ConformanceFact]
    public void AMissingDatabaseIsNeverCreatedThroughAConnectionFactory()
    {
        var name = SqlServerDatabase.NewDatabaseName("new");
        _scratch.Add(name);
        var provider = new SqlServerProvider(() => new SqlConnection(SqlServerDatabase.ConnectionStringFor(name)));

        // The driver's own error reaches the caller: the factory is the application's, and so is its database.
        Assert.Throws<SqlException>(() => Open(provider).Dispose());

        Assert.False(SqlServerDatabase.Exists(name));
    }

    [ConformanceFact]
    public void AConnectionFactoryWithMultipleActiveResultSetsIsRefusedAtTheFirstOpen()
    {
        var connectionString = new SqlConnectionStringBuilder(Db.ConnectionString) { MultipleActiveResultSets = true }.ConnectionString;
        var provider = new SqlServerProvider(() => new SqlConnection(connectionString));

        var ex = Assert.Throws<SpoSqlServerActivationException>(() => Open(provider).Dispose());

        Assert.Equal("SPO1100", ex.Code);
    }
}
