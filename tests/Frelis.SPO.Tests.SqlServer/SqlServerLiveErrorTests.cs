using System.Data;
using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Observed driver errors and their public mappings when an isolated test database is unavailable.</summary>
[Collection(SchemaChangeCollection.Name)]
public sealed class SqlServerLiveErrorTests(ITestOutputHelper output)
{
    private static readonly SpoSqlOptions RawRead = new() { AcceptNotEnforcedReadOnly = true };

    [ConformanceNightlyFact]
    public async Task EndingAnActiveStatementReportsTheDriverErrorAndAllowsAnotherRead()
    {
        using var database = new ProbeDatabase(output);
        using var factory = Factory(new SqlServerProvider(database.ConnectionString), SpoSchemaMode.CheckOnly);
        await using var space = factory.CreateObjectSpace();
        Assert.Equal(1, await ValueAsync(space));

        await using var blocker = new SqlConnection(database.SessionConnectionString("blocker"));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await blocker.OpenAsync(limit.Token);
        var blockerId = Assert.IsType<short>(await ScalarAsync(blocker, "SELECT @@SPID", limit.Token));
        await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(limit.Token);
        await using (var write = new SqlCommand("UPDATE dbo.[SpoLiveProbe] SET [Value] = 2 WHERE [Id] = 1", blocker, transaction))
            Assert.Equal(1, await write.ExecuteNonQueryAsync(limit.Token));

        var read = ValueAsync(space, limit.Token);
        using var watch = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await database.EndBlockedStatementAsync(blockerId, read, watch.Token);
        }
        catch
        {
            // Release the blocker and observe the outstanding read even when the expected wait was not found.
            await limit.CancelAsync();
            await transaction.RollbackAsync(CancellationToken.None);
            _ = await Record.ExceptionAsync(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
            throw;
        }

        var error = await Record.ExceptionAsync(() => read);
        RecordError("active-statement", error);
        var mapped = Assert.IsType<SpoTransientException>(error);
        Assert.Equal(("SPO1260", SpoTransientPhase.AfterSend), (mapped.Code, mapped.Phase));
        Assert.IsType<SqlException>(mapped.InnerException);

        await transaction.RollbackAsync(limit.Token);
        Assert.Equal(1, await ValueAsync(space, limit.Token));
    }

    [ConformanceNightlyFact]
    public async Task AnOfflineDatabaseRefusesFreshConnectionsAndRecoversWhenOnline()
    {
        using var database = new ProbeDatabase(output);
        database.ChangeMode("SET OFFLINE WITH ROLLBACK IMMEDIATE");
        var oldCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("OFFLINE", database.CatalogValue("state_desc"));
            var refusal = await CheckRefusedOpensAsync(database, "offline");
            Assert.Equal("OFFLINE", database.CatalogValue("state_desc"));
            var activation = Assert.IsType<SpoSqlServerActivationException>(refusal);
            Assert.Equal(SpoSqlServerActivationException.DatabaseMissingCode, activation.Code);
            Assert.Contains("could not be opened", activation.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CultureInfo.CurrentUICulture = oldCulture;
            database.ChangeMode("SET ONLINE");
        }
        await VerifyRecoveryAsync(database);
    }

    [ConformanceNightlyFact]
    public async Task ASecondSessionIsRefusedWhileAnOwnedSingleUserDatabaseIsOccupied()
    {
        using var database = new ProbeDatabase(output);
        database.ChangeMode("SET AUTO_UPDATE_STATISTICS_ASYNC OFF");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var holder = new SqlConnection(database.SessionConnectionString("holder"));
            await holder.OpenAsync(timeout.Token);
            var session = Assert.IsType<short>(await ScalarAsync(holder, "SELECT @@SPID", timeout.Token));
            // Enter single-user mode from the session already in the database, without a gap for another login.
            await database.EnterSingleUserAsync(holder, timeout.Token);
            Task VerifyHolder(CancellationToken cancellationToken) => database.VerifyHolderAsync(holder, session, cancellationToken);
            await VerifyHolder(timeout.Token);
            await CheckRefusedOpensAsync(database, "single-user", VerifyHolder);
        }
        finally
        {
            database.ChangeMode("SET MULTI_USER WITH ROLLBACK IMMEDIATE");
        }
        await VerifyRecoveryAsync(database);
    }

    [ConformanceNightlyFact]
    public async Task SnapshotIsolationOffHasADriverErrorAndAnExplicitActivationRefusal()
    {
        using var database = new ProbeDatabase(output);
        database.ChangeMode("SET ALLOW_SNAPSHOT_ISOLATION OFF");
        try
        {
            Assert.Equal("OFF", database.CatalogValue("snapshot_isolation_state_desc"));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using (var driver = new SqlConnection(database.SessionConnectionString("snapshot")))
            {
                await driver.OpenAsync(limit.Token);
                var native = await Record.ExceptionAsync(async () =>
                {
                    await using var transaction = (SqlTransaction)await driver.BeginTransactionAsync(IsolationLevel.Snapshot, limit.Token);
                    using var read = new SqlCommand("SELECT [Value] FROM dbo.[SpoLiveProbe] WHERE [Id] = 1", driver, transaction);
                    await read.ExecuteScalarAsync(limit.Token);
                });
                RecordError("snapshot-off/driver", native);
                Assert.IsType<SqlException>(native);
            }

            using var factory = Factory(new SqlServerProvider(database.ConnectionString), SpoSchemaMode.CheckOnly);
            var failure = await Record.ExceptionAsync(() => factory.ActivateAsync(limit.Token));
            RecordError("snapshot-off/activation", failure);
            var refusal = Assert.IsType<SpoSqlServerActivationException>(failure);
            Assert.Equal((SpoSqlServerActivationKind.SnapshotIsolationOff, "SPO1097"), (refusal.Kind, refusal.Code));
            Assert.Equal("OFF", database.CatalogValue("snapshot_isolation_state_desc"));
        }
        finally
        {
            database.ChangeMode("SET ALLOW_SNAPSHOT_ISOLATION ON");
        }
        await VerifyRecoveryAsync(database);
    }

    private async Task<Exception> CheckRefusedOpensAsync(ProbeDatabase database, string scenario, Func<CancellationToken, Task>? verifyHolder = null)
    {
        verifyHolder ??= _ => Task.CompletedTask;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var driver = new SqlConnection(database.SessionConnectionString("driver"));
        var native = await Record.ExceptionAsync(() => driver.OpenAsync(limit.Token));
        RecordError(scenario + "/driver", native);
        await verifyHolder(limit.Token);
        Assert.IsType<SqlException>(native);

        using var supplied = Factory(new SqlServerProvider(() => new SqlConnection(database.SessionConnectionString("supplied"))), SpoSchemaMode.CheckOnly);
        var suppliedFailure = await Record.ExceptionAsync(() => supplied.ActivateAsync(limit.Token));
        RecordError(scenario + "/factory-supplied", suppliedFailure);
        await verifyHolder(limit.Token);
        var suppliedRefusal = Assert.IsType<SpoModelException>(suppliedFailure);
        Assert.Equal(SpoModelException.DataLayerOpenFailed, suppliedRefusal.Code);
        Assert.True(suppliedRefusal.InnerException is SqlException or SpoTransientException);

        // A provider-owned source can interpret a login-time 4060 as a missing database. CheckOnly guarantees no creation.
        using var owned = Factory(new SqlServerProvider(database.SessionConnectionString("owned")), SpoSchemaMode.CheckOnly);
        var ownedFailure = await Record.ExceptionAsync(() => owned.ActivateAsync(limit.Token));
        RecordError(scenario + "/provider-owned", ownedFailure);
        await verifyHolder(limit.Token);
        if (ownedFailure is SpoSqlServerActivationException missing)
        {
            Assert.Equal((SpoSqlServerActivationKind.DatabaseMissing, "SPO1102"), (missing.Kind, missing.Code));
            return missing;
        }
        var openFailure = Assert.IsType<SpoModelException>(ownedFailure);
        Assert.Equal(SpoModelException.DataLayerOpenFailed, openFailure.Code);
        return openFailure;
    }

    private static async Task VerifyRecoveryAsync(ProbeDatabase database)
    {
        using var factory = Factory(new SqlServerProvider(database.ConnectionString), SpoSchemaMode.CheckOnly);
        await using var space = factory.CreateObjectSpace();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Assert.Equal(1, await ValueAsync(space, limit.Token));
    }

    private static ISpoObjectSpaceFactory Factory(SqlServerProvider provider, SpoSchemaMode mode) =>
        SpoDataLayers.Create(layers => layers.Default(new SpoModelBuilder().AddModule<CommitRetryModule>().Define(),
            provider, null, options => options.SchemaMode = mode));

    private static async Task<int> ValueAsync(ISpoObjectSpace space, CancellationToken cancellationToken = default)
    {
        var rows = await space.SqlQuery<int>($"SELECT [Value] FROM [dbo].[SpoLiveProbe] WITH (READCOMMITTEDLOCK) WHERE [Id] = {1}", RawRead)
            .ToListAsync(cancellationToken);
        return Assert.Single(rows);
    }

    private static async Task<object?> ScalarAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 5 };
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private void RecordError(string scenario, Exception? failure)
    {
        output.WriteLine($"{scenario}: {failure?.GetType().Name ?? "completed normally"}");
        for (var exception = failure; exception is not null; exception = exception.InnerException)
        {
            if (exception is SqlException sql)
                foreach (SqlError error in sql.Errors)
                    output.WriteLine($"  SQL {error.Number} class {error.Class} state {error.State}");
            else if (exception is SpoTransientException transient)
                output.WriteLine($"  {transient.Code} {transient.Phase}");
            else if (exception is SpoModelException model)
                output.WriteLine($"  {model.Code}");
            else if (exception is SpoSqlServerActivationException activation)
                output.WriteLine($"  {activation.Code} {activation.Kind}");
        }
    }

    private sealed class ProbeDatabase : IDisposable
    {
        private readonly ITestOutputHelper output;
        private readonly string quotedName;
        private readonly string application = "spo-live-errors-" + Guid.NewGuid().ToString("N");
        private readonly SqlConnection master;
        private int databaseId;

        public ProbeDatabase(ITestOutputHelper output)
        {
            this.output = output;
            Name = "spo_livefault_" + Guid.NewGuid().ToString("N");
            quotedName = SqlServerDatabaseCreator.Quote(Name);
            master = new SqlConnection(ConnectionFor("master", "admin"));
            try
            {
                master.Open();
                Assert.Equal("master", master.Database);
                output.WriteLine($"Isolated database: {Name}");
                ExecuteOnMaster("CREATE DATABASE " + quotedName + " COLLATE " + SqlServerActivationChecks.RequiredCollation);
                using (var identity = CatalogCommand("database_id"))
                    databaseId = Assert.IsType<int>(identity.ExecuteScalar());
                ChangeMode("SET ALLOW_SNAPSHOT_ISOLATION ON");
                ChangeMode("SET READ_COMMITTED_SNAPSHOT ON");
                using (var factory = Factory(new SqlServerProvider(ConnectionString), SpoSchemaMode.CreateOrCheck))
                    factory.Activate();
                using var connection = new SqlConnection(SessionConnectionString("seed"));
                connection.Open();
                using var seed = new SqlCommand("""
                    CREATE TABLE dbo.[SpoLiveProbe] ([Id] int NOT NULL PRIMARY KEY, [Value] int NOT NULL);
                    INSERT dbo.[SpoLiveProbe] VALUES (1, 1);
                    """, connection) { CommandTimeout = 8 };
                seed.ExecuteNonQuery();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string Name { get; }
        public string ConnectionString => ConnectionFor(Name, "");

        private string ConnectionFor(string database, string purpose) =>
            new SqlConnectionStringBuilder(SqlServerServer.RequireConnectionString())
            {
                InitialCatalog = database,
                ApplicationName = purpose.Length == 0 ? application : application + "-" + purpose,
                Pooling = false,
                ConnectRetryCount = 0,
                ConnectTimeout = 4,
            }.ConnectionString;

        public string SessionConnectionString(string purpose) => ConnectionFor(Name, purpose);

        public object? CatalogValue(string column)
        {
            using var command = CatalogCommand(column);
            return command.ExecuteScalar();
        }

        private SqlCommand CatalogCommand(string column)
        {
            Assert.Contains(column, new[] { "database_id", "state_desc", "user_access_desc", "snapshot_isolation_state_desc" });
            var command = new SqlCommand(
                $"SELECT [{column}] FROM sys.databases WHERE [name] = @database", master) { CommandTimeout = 8 };
            command.Parameters.Add(new SqlParameter("@database", SqlDbType.NVarChar, 128) { Value = Name });
            return command;
        }

        public async Task EnterSingleUserAsync(SqlConnection holder, CancellationToken cancellationToken)
        {
            Assert.Equal(Name, holder.Database);
            Assert.Equal(databaseId, Assert.IsType<int>(CatalogValue("database_id")));
            using var command = new SqlCommand("IF ISNULL(DB_ID(), 0) <> @database THROW 51000, 'Wrong database for this fixture.', 1; "
                + "ALTER DATABASE " + quotedName + " SET SINGLE_USER WITH ROLLBACK IMMEDIATE;", holder) { CommandTimeout = 8 };
            command.Parameters.Add(new SqlParameter("@database", SqlDbType.Int) { Value = databaseId });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public async Task VerifyHolderAsync(SqlConnection holder, short session, CancellationToken cancellationToken)
        {
            using var command = new SqlCommand("SELECT CONVERT(int, DB_ID()), DB_NAME(), @@SPID, CONVERT(nvarchar(32), DATABASEPROPERTYEX(DB_NAME(), 'UserAccess'))", holder)
            {
                CommandTimeout = 5,
            };
            await using var row = await command.ExecuteReaderAsync(cancellationToken);
            Assert.True(await row.ReadAsync(cancellationToken));
            Assert.Equal((databaseId, Name, session, "SINGLE_USER"), (row.GetInt32(0), row.GetString(1), row.GetInt16(2), row.GetString(3)));
        }

        public void ChangeMode(string change)
        {
            Assert.Equal(databaseId, Assert.IsType<int>(CatalogValue("database_id")));
            ExecuteOnMaster("ALTER DATABASE " + quotedName + " " + change);
        }

        private void ExecuteOnMaster(string sql)
        {
            using var command = new SqlCommand(sql, master) { CommandTimeout = 8 };
            command.ExecuteNonQuery();
        }

        public async Task EndBlockedStatementAsync(short blocker, Task read, CancellationToken cancellationToken)
        {
            using var command = new SqlCommand("""
                DECLARE @session smallint;
                SELECT @session = r.session_id
                FROM sys.dm_exec_requests r
                JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
                WHERE r.database_id = @database AND s.program_name = @application
                    AND r.blocking_session_id = @blocker AND r.wait_type LIKE N'LCK[_]M[_]%';
                IF @session IS NULL RETURN;
                DECLARE @kill nvarchar(32) = N'KILL ' + CONVERT(nvarchar(5), @session);
                EXEC(@kill);
                SELECT @session;
                """, master) { CommandTimeout = 5 };
            command.Parameters.Add(new SqlParameter("@database", SqlDbType.Int) { Value = databaseId });
            command.Parameters.Add(new SqlParameter("@application", SqlDbType.NVarChar, 128) { Value = application });
            command.Parameters.Add(new SqlParameter("@blocker", SqlDbType.SmallInt) { Value = blocker });
            while (await command.ExecuteScalarAsync(cancellationToken) is not short)
            {
                Assert.False(read.IsCompleted, "The statement must wait on the fixture's transaction before the server ends it.");
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }

        public void Dispose()
        {
            try
            {
                if (databaseId != 0)
                {
                    if (Equals(CatalogValue("state_desc"), "OFFLINE"))
                        ChangeMode("SET ONLINE");
                    ChangeMode("SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
                    ExecuteOnMaster("DROP DATABASE " + quotedName);
                    Assert.Null(CatalogValue("database_id"));
                    output.WriteLine($"Removed isolated database: {Name}");
                }
            }
            finally
            {
                master.Dispose();
            }
        }
    }
}
