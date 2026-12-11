using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SQLite.Migrations;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The SQLite table rebuild behind a column default must keep what it cannot rewrite, or refuse before any rows are copied (P1.CR.5).</summary>
public sealed class ExistingDatabaseRebuildReviewTests
{
    private static SpoMigrationColumn Score(string expression) => new("y", SpoStorageType.Int32, true)
    {
        ColumnDefault = new SpoColumnDefaultExpressions(expression, null, null),
    };

    private static void Change(SqliteDatabase db, string expression = "2")
    {
        using var native = new SqliteConnection(db.ConnectionString);
        native.Open();
        var alter = new SpoMigrationBuilder().ChangeColumnDefault("t", Score(expression));
        SqliteMigrationExecutor.ApplyInTransaction(native, alter.Operations, null);
    }

    private static void Refused(SqliteDatabase db)
    {
        var before = db.Scalar("SELECT sql FROM sqlite_master WHERE name = 't'");
        var error = Assert.Throws<SpoMigrationOperationException>(() => Change(db));
        Assert.Equal(SpoMigrationOperationFailureKind.TableNotConvertible, error.Kind);
        Assert.Equal(before, db.Scalar("SELECT sql FROM sqlite_master WHERE name = 't'"));
    }

    [Fact]
    public void ConflictPolicyOfAUniqueConstraintIsRefusedNotDropped()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id TEXT NOT NULL PRIMARY KEY, x INTEGER UNIQUE ON CONFLICT IGNORE, y INTEGER DEFAULT 1)""");
        Refused(db);
    }

    [Fact]
    public void DescendingPrimaryKeyIsRefusedBeforeRowsAreCopied()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id INTEGER PRIMARY KEY DESC, y INTEGER DEFAULT 1); INSERT INTO t (id, y) VALUES (NULL, 7)""");
        Refused(db);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM t WHERE id IS NULL"));
    }

    [Fact]
    public void PartialIndexPredicateAfterANewlineSurvivesTheRebuild()
    {
        using var db = new SqliteDatabase();
        db.Execute("CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, amount INTEGER, y INTEGER DEFAULT 1);\n"
            + "CREATE UNIQUE INDEX ux ON t(amount)\nWHERE amount > 0");
        Change(db);
        db.Execute("INSERT INTO t (id, amount) VALUES (1, -1)");
        db.Execute("INSERT INTO t (id, amount) VALUES (2, -1)");
        var sql = (string)db.Scalar("SELECT sql FROM sqlite_master WHERE name = 'ux'")!;
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ViewThatReadsTheTableSurvivesADefaultChange()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, y INTEGER DEFAULT 1); INSERT INTO t (id) VALUES (1); CREATE VIEW v AS SELECT id, y FROM t""");
        Change(db);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM v"));
        db.Execute("INSERT INTO t (id) VALUES (2)");
        Assert.Equal(2L, db.Scalar("SELECT y FROM v WHERE id = 2"));
    }

    [Fact]
    public void ViewNamedWithASpaceDoesNotStopARebuild()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, y INTEGER DEFAULT 1); INSERT INTO t (id) VALUES (1); CREATE VIEW "my view" AS SELECT id, y FROM t""");
        Change(db);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM \"my view\""));
    }

    [Fact]
    public void ViewThatNamesAnIndexSurvivesADefaultChange()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, y INTEGER DEFAULT 1); CREATE INDEX ix_t_id ON t(id); INSERT INTO t (id) VALUES (1); CREATE VIEW v AS SELECT id FROM t INDEXED BY ix_t_id""");
        Change(db);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM v"));
    }

    [Fact]
    public void ViewThatReadsTheTableSurvivesADefaultedAddition()
    {
        using var db = new SqliteDatabase();
        db.Execute("""CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY); INSERT INTO t (id) VALUES (1); CREATE VIEW v AS SELECT id FROM t""");
        using var native = new SqliteConnection(db.ConnectionString);
        native.Open();
        var add = new SpoMigrationBuilder().AddColumn("t", Score("2"));
        SqliteMigrationExecutor.ApplyInTransaction(native, add.Operations, null);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM v"));
        Assert.Equal(2L, db.Scalar("SELECT y FROM t WHERE id = 1"));
    }

    private static void Apply(SqliteDatabase db, Action<SpoMigrationBuilder> build)
    {
        using var native = new SqliteConnection(db.ConnectionString);
        native.Open();
        var builder = new SpoMigrationBuilder();
        build(builder);
        SqliteMigrationExecutor.ApplyInTransaction(native, builder.Operations, null);
    }

    [Fact]
    public void ViewOnARemovedTenantColumnRefusesTheSwitchAndChangesNothing()
    {
        using var db = new SqliteDatabase();
        var tenant = Guid.CreateVersion7();
        db.Execute($"CREATE TABLE t (TenantId TEXT NOT NULL, id INTEGER NOT NULL, PRIMARY KEY (TenantId, id)); INSERT INTO t VALUES ('{tenant:D}', 1); CREATE VIEW v AS SELECT TenantId, id FROM t");
        var before = db.Scalar("SELECT sql FROM sqlite_master WHERE name = 't'");

        var error = Assert.Throws<SpoMigrationOperationException>(() => Apply(db, m => m.DisableTenantMode("TenantId", ["t"])));

        Assert.Equal(SpoMigrationOperationFailureKind.TableNotConvertible, error.Kind);
        Assert.Equal(before, db.Scalar("SELECT sql FROM sqlite_master WHERE name = 't'"));
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM v"));
    }

    [Fact]
    public void TriggerOnTheTableRefusesTheTenantSwitchAndKeepsTheTrigger()
    {
        using var db = new SqliteDatabase();
        db.Execute("CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY); CREATE TABLE log (n INTEGER); CREATE TRIGGER tr AFTER INSERT ON t BEGIN INSERT INTO log VALUES (new.id); END");

        var error = Assert.Throws<SpoMigrationOperationException>(() => Apply(db, m => m.EnableTenantMode(Guid.CreateVersion7(), "TenantId", ["t"])));

        Assert.Equal(SpoMigrationOperationFailureKind.TableNotConvertible, error.Kind);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'tr'"));
    }

    [Fact]
    public void PlainIndexWithWhereInItsNameSurvivesTheRebuild()
    {
        using var db = new SqliteDatabase();
        db.Execute("CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, amount INTEGER, y INTEGER DEFAULT 1); CREATE INDEX ix_somewhere ON t(amount)");
        Change(db);
        Assert.Equal(1L, db.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'ix_somewhere'"));
    }

    [Fact]
    public void CommentThatHidesTheRealPredicateIsRefusedNotMisread()
    {
        using var db = new SqliteDatabase();
        db.Execute("CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, amount INTEGER, y INTEGER DEFAULT 1);\n"
            + "CREATE UNIQUE INDEX ux ON t(amount /*)\nWHERE 0 = 1 -- */) WHERE amount > 0");
        Refused(db);
        db.Execute("INSERT INTO t (id, amount) VALUES (1, 5)");
        Assert.ThrowsAny<Exception>(() => db.Execute("INSERT INTO t (id, amount) VALUES (2, 5)"));
    }
}
