using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// PostgreSQL-only behaviour of the migration operations: the session settings the executor sets, the lock timeout, and the
// injection cases of PostgreSQL's own quoting (MG-06). The shared cases are in MigrationOperationTests.
public sealed class PostgreSqlMigrationOperationTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) => new(name, type, nullable);

    private NpgsqlDataSource DataSource => ((PostgreSqlDatabase)Db).DataSource;

    private void Apply(Action<SpoMigrationBuilder> up) => Db.ApplyOperations(new Ops(up).GetOperations());

    [ConformanceFact]
    public void ADefaultWithBackslashesIsStoredVerbatimEvenWhenTheSessionTurnsStandardStringsOff()
    {
        // A session that reads backslashes as escapes must not change what a migration stores: the executor sets the setting for its transaction.
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");
        const string text = @"a\b\'c\n";
        using (var connection = DataSource.OpenConnection())
        {
            using (var set = connection.CreateCommand())
            {
                set.CommandText = "SET standard_conforming_strings = off";
                set.ExecuteNonQuery();
            }
            Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlMigrationExecutor.ApplyInTransaction(connection,
                new Ops(m => m.AddColumn("t", new SpoMigrationColumn("note", SpoStorageType.String, false) { DefaultValue = text })).GetOperations(), null);
        }

        Assert.Equal(text, Db.Scalar("SELECT \"note\" FROM \"t\""));
    }

    [ConformanceTheory]
    [InlineData("$$; DROP TABLE victim; $$")]
    [InlineData("$tag$ x $tag$")]
    [InlineData("'::text || 'x")]
    [InlineData("E'\\x41'")]
    [InlineData("U&'\\0041'")]
    public void AHostileDefaultWithPostgreSqlQuotingStaysData(string hostile)
    {
        Apply(m => m.CreateTable("victim", [Col("id", SpoStorageType.Int64)], ["id"]).CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");
        Apply(m => m.AddColumn("t", new SpoMigrationColumn("note", SpoStorageType.String, false) { DefaultValue = hostile }));

        Assert.Equal(hostile, Db.Scalar("SELECT \"note\" FROM \"t\""));
        Assert.Contains("victim", Db.TableNames());
    }

    [ConformanceFact]
    public void AMigrationThatWaitsForALockGivesUpAtTheLockTimeoutWithACode()
    {
        Apply(m => m.CreateTable("busy", [Col("id", SpoStorageType.Int64)], ["id"]));
        using var holder = DataSource.OpenConnection();
        using var transaction = holder.BeginTransaction();
        using (var lockCommand = holder.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "LOCK TABLE \"busy\" IN ACCESS EXCLUSIVE MODE";
            lockCommand.ExecuteNonQuery();
        }

        using var migrating = DataSource.OpenConnection();
        var ex = Assert.Throws<SpoMigrationOperationException>(() =>
            Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlMigrationExecutor.ApplyInTransaction(migrating,
                new Ops(m => m.AddColumn("busy", Col("late", SpoStorageType.String, true))).GetOperations(), null, TimeSpan.FromMilliseconds(200)));

        Assert.Equal(SpoMigrationOperationFailureKind.OperationFailed, ex.Kind);
        // lock_not_available: the server gave up waiting, not some other failure.
        Assert.Equal("55P03", Assert.IsType<PostgresException>(ex.InnerException).SqlState);
        transaction.Rollback();
        Assert.Equal(["id"], Db.ColumnNames("busy"));
    }

    [ConformanceFact]
    public void ADecimalWithItsSizeIsCreatedAsNumericOfThatPrecisionAndScale()
    {
        Apply(m => m.CreateTable("money", [Col("id", SpoStorageType.Int64), new SpoMigrationColumn("amount", SpoStorageType.Decimal, false) { Precision = 10, Scale = 2 }], ["id"]));

        var row = Db.Rows("SELECT numeric_precision, numeric_scale FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'money' AND column_name = 'amount'")[0];
        Assert.Equal(10, Convert.ToInt32(row[0]));
        Assert.Equal(2, Convert.ToInt32(row[1]));
    }
}
