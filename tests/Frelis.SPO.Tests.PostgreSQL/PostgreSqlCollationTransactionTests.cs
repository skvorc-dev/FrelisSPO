using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// The collations of an empty schema are committed in a transaction of their own (card P1.F9.13): <c>CREATE COLLATION</c> holds one lock of
/// the whole database until its transaction ends, so inside the schema creation it would make every other schema wait for all the tables.
/// </summary>
public sealed class PostgreSqlCollationTransactionTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private const string CollationsOfTheSchema = "SELECT count(*) FROM pg_collation WHERE collnamespace = to_regnamespace(current_schema())";

    private static SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<CollationConformanceModule>();

    private static SpoModel Model(ISpoProvider provider) => Builder().Build(provider);

    /// <summary>Runs an action once, when the first table of a schema creation has been created and its transaction is still open.</summary>
    private sealed class AfterFirstTable(Action action) : ISpoTrace
    {
        private bool done;

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
        }

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
            if (done || !command.Sql.StartsWith("CREATE TABLE", StringComparison.Ordinal))
                return;
            done = true;
            action();
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
        }
    }

    private static long Collations(PostgreSqlDatabase database) =>
        Convert.ToInt64(database.Scalar(CollationsOfTheSchema), CultureInfo.InvariantCulture);

    private static void Create(PostgreSqlDatabase database, SpoModel model)
    {
        using var connection = database.DataSource.OpenConnection();
        using (var timeout = connection.CreateCommand())
        {
            timeout.CommandText = "SET lock_timeout = '3s'";
            timeout.ExecuteNonQuery();
        }
        PostgreSqlSchemaInitializer.EnsureSchema(connection, model.Schema, SpoSchemaMode.CreateOrCheck);
    }

    [ConformanceFact]
    public void ASecondSchemaIsCreatedWhileTheFirstStillCreatesItsTables()
    {
        using var other = new PostgreSqlDatabase();
        var second = Model(other.CreateProvider());
        Exception? failure = null;
        var ran = false;
        // The trace swallows what its implementation throws, so the failure is kept for the assert.
        var trace = new AfterFirstTable(() => failure = Record.Exception(() =>
        {
            Create(other, second);
            ran = true;
        }));

        using (var space = Open(Builder().UseTrace(trace).Build(NewProvider())))
            _ = space.Query<CcWord>().ToList();

        Assert.Null(failure);
        Assert.True(ran, "the second schema was not created inside the first one's transaction");
        Assert.Equal(Db.Scalar(CollationsOfTheSchema), other.Scalar(CollationsOfTheSchema));
    }

    [ConformanceFact]
    public async Task TwoCreatorsOfOneEmptySchemaBothSucceed()
    {
        var database = (PostgreSqlDatabase)Db;
        var model = Model(NewProvider());

        await Task.WhenAll(Task.Run(() => Create(database, model)), Task.Run(() => Create(database, model)));

        Assert.True(Collations(database) > 0);
    }

    [ConformanceFact]
    public async Task AFirstMigrationRunCommitsTheCollationsBeforeItsLongTransaction()
    {
        var model = Builder().UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider());
        var database = (PostgreSqlDatabase)Db;
        // A connection of the test's own, unlocked by hand: a pooled one keeps a session lock until it is used again.
        await using var holder = await database.DataSource.OpenConnectionAsync();
        var key = PostgreSqlMigrationRunner.LockKey(holder, null, "spo_migrations");
        await using var hold = holder.CreateCommand();
        hold.CommandText = $"SELECT pg_advisory_lock({key})";
        await hold.ExecuteNonQueryAsync();

        var run = Task.Run(() => Db.ApplyMigrations(model));
        // The run now waits for its lock (at most the five seconds of lock_timeout); the collations are already there.
        var limit = DateTime.UtcNow.AddSeconds(4);
        while (Collations(database) == 0 && DateTime.UtcNow < limit)
            await Task.Delay(20);
        var before = Collations(database);
        var waiting = !run.IsCompleted;
        hold.CommandText = $"SELECT pg_advisory_unlock({key})";
        await hold.ExecuteNonQueryAsync();
        await run;

        Assert.True(before > 0, "no collation was committed while the run waited for its lock");
        Assert.True(waiting, "the run did not wait for the lock");
    }
}
