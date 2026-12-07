using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SQLite.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>SQLite-only checks of the migration DDL (MG-05): the exact text, the version check and the raw-SQL parameter rules.</summary>
public sealed class MigrationExecutorTests
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static IReadOnlyList<SpoMigrationOperation> Operations(Action<SpoMigrationBuilder> up) => new Ops(up).GetOperations();

    private static string[] Render(Action<SpoMigrationBuilder> up, string? prefix = null)
    {
        var renderer = new SqliteMigrationRenderer(prefix);
        return [.. Operations(up).SelectMany(renderer.Render)];
    }

    private static SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) => new(name, type, nullable);

    [Fact]
    public void EachOperationRendersTheExpectedDdl()
    {
        var sql = Render(m => m
            .CreateTable("t", [Col("id", SpoStorageType.Guid), Col("n", SpoStorageType.String, true)], ["id"], [new(["n"], "u", ["name"])], [["n"]])
            .DropTable("t")
            .RenameTable("t", "u")
            .AddColumn("t", Col("c", SpoStorageType.Int32, true))
            .AddColumn("t", new("d", SpoStorageType.String, false) { DefaultValue = "it's" })
            .DropColumn("t", "c")
            .RenameColumn("t", "c", "e")
            .CreateIndex("t", "ix", ["a", "b"])
            .CreateUniqueIndex("t", "ux", ["a"])
            .DropIndex("t", "ix"), "p_");

        Assert.Equal(
            [
                "CREATE TABLE \"p_t\" (\"id\" BLOB NOT NULL, \"n\" TEXT, PRIMARY KEY (\"id\"), UNIQUE (\"n\"), CONSTRAINT \"fk_p_t_n\" FOREIGN KEY (\"n\") REFERENCES \"p_u\" (\"name\"))",
                "DROP TABLE \"p_t\"",
                "ALTER TABLE \"p_t\" RENAME TO \"p_u\"",
                "ALTER TABLE \"p_t\" ADD COLUMN \"c\" INTEGER",
                "ALTER TABLE \"p_t\" ADD COLUMN \"d\" TEXT NOT NULL DEFAULT 'it''s'",
                "ALTER TABLE \"p_t\" DROP COLUMN \"c\"",
                "ALTER TABLE \"p_t\" RENAME COLUMN \"c\" TO \"e\"",
                "CREATE INDEX \"ix\" ON \"p_t\" (\"a\", \"b\")",
                "CREATE UNIQUE INDEX \"ux\" ON \"p_t\" (\"a\")",
                "DROP INDEX \"ix\"",
            ],
            sql);
    }

    [Fact]
    public void AnAddedReferenceColumnRendersItsForeignKeyAndIsEnforced()
    {
        // P1.F5c.1b: the column of a reference added by a migration, with the application prefix on both tables.
        Assert.Equal(["ALTER TABLE \"p_t\" ADD COLUMN \"owner\" BLOB CONSTRAINT \"fk_p_t_owner\" REFERENCES \"p_o\" (\"id\")"],
            Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o", "id"), "p_"));

        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        Execute(connection, "CREATE TABLE \"o\" (\"id\" INTEGER NOT NULL, PRIMARY KEY (\"id\"))");
        Execute(connection, "CREATE TABLE \"t\" (\"id\" INTEGER NOT NULL, PRIMARY KEY (\"id\"))");
        Execute(connection, "INSERT INTO \"o\" (\"id\") VALUES (1)");
        Execute(connection, "INSERT INTO \"t\" (\"id\") VALUES (1)"); // an existing row gets NULL
        foreach (var sql in Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Int64, true), "o", "id").CreateIndex("t", "ix_t_owner", ["owner"])))
            Execute(connection, sql);

        Execute(connection, "UPDATE \"t\" SET \"owner\" = 1");
        Assert.Equal(19, Assert.Throws<SqliteException>(() => Execute(connection, "UPDATE \"t\" SET \"owner\" = 404")).SqliteErrorCode); // a foreign key violation
    }

    [Fact]
    public void AnAddedReferenceColumnThatIsNotNullableOrHasADefaultIsRefusedOnSqlite()
    {
        // SQLite adds a column with REFERENCES only when its default is NULL; anything else would fail in the database, so it is refused first.
        var required = Assert.Throws<SpoMigrationOperationException>(() =>
            Render(m => m.AddColumn("t", new SpoMigrationColumn("owner", SpoStorageType.Int64, false) { DefaultValue = 1L }, "o", "id")));
        Assert.Equal(("SPO1051", SpoMigrationOperationFailureKind.Refused), (required.Code, required.Kind));
        Assert.Equal(SpoMigrationOperationFailureKind.Refused, Assert.Throws<SpoMigrationOperationException>(() =>
            Render(m => m.AddColumn("t", new SpoMigrationColumn("owner", SpoStorageType.Int64, true) { DefaultValue = 1L }, "o", "id"))).Kind);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData(SpoStorageType.Boolean, true, "1")]
    [InlineData(SpoStorageType.Boolean, false, "0")]
    [InlineData(SpoStorageType.Int32, -3, "-3")]
    [InlineData(SpoStorageType.Int64, 9223372036854775807L, "9223372036854775807")]
    [InlineData(SpoStorageType.Double, 0.1, "0.1")]
    [InlineData(SpoStorageType.String, "", "''")]
    [InlineData(SpoStorageType.String, "a'b", "'a''b'")]
    public void DefaultLiteralsAreInvariantAndQuoted(SpoStorageType type, object value, string expected)
    {
        var sql = Assert.Single(Render(m => m.AddColumn("t", new SpoMigrationColumn("c", type, false) { DefaultValue = value })));
        Assert.EndsWith(" DEFAULT " + expected, sql);
    }

    [Fact]
    public void DefaultLiteralsFollowTheColumnsStoredFormat()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // a decimal comma must not leak into SQL
            var id = new Guid("00112233-4455-6677-8899-aabbccddeeff");
            var sql = Render(m => m
                .AddColumn("t", new("g1", SpoStorageType.Guid, false) { DefaultValue = id })
                .AddColumn("t", new("g2", SpoStorageType.Guid, false) { DefaultValue = id, Format = "TextLower" })
                .AddColumn("t", new("d1", SpoStorageType.DateTime, false) { DefaultValue = new DateTime(2026, 11, 6, 1, 2, 3, DateTimeKind.Utc) })
                .AddColumn("t", new("d2", SpoStorageType.DateTime, false) { DefaultValue = new DateTime(2026, 11, 6, 1, 2, 3, DateTimeKind.Utc), Format = "TextUtc" })
                .AddColumn("t", new("m1", SpoStorageType.Decimal, false) { DefaultValue = 12.5m, Format = "ScaledInteger", Precision = 10, Scale = 2 })
                .AddColumn("t", new("m2", SpoStorageType.Decimal, false) { DefaultValue = 12.5m, Precision = 10, Scale = 2 })
                .AddColumn("t", new("o1", SpoStorageType.DateOnly, false) { DefaultValue = new DateOnly(2026, 11, 6) })
                .AddColumn("t", new("o2", SpoStorageType.TimeOnly, false) { DefaultValue = new TimeOnly(13, 14, 15) })
                .AddColumn("t", new("e1", SpoStorageType.Int32, false) { DefaultValue = "inProgress", Format = "TextCamelCase" })
                .AddColumn("t", new("b1", SpoStorageType.Binary, false) { DefaultValue = new byte[] { 0xAB, 0x01 } }));
            Assert.EndsWith("\"g1\" BLOB NOT NULL DEFAULT X'00112233445566778899AABBCCDDEEFF'", sql[0]);
            Assert.EndsWith("\"g2\" TEXT NOT NULL DEFAULT '00112233-4455-6677-8899-aabbccddeeff'", sql[1]);
            Assert.EndsWith("\"d1\" INTEGER NOT NULL DEFAULT " + new DateTime(2026, 11, 6, 1, 2, 3, DateTimeKind.Utc).Ticks, sql[2]);
            Assert.Contains("\"d2\" TEXT NOT NULL DEFAULT '2026-11-06T01:02:03", sql[3]);
            Assert.EndsWith("\"m1\" INTEGER NOT NULL DEFAULT 1250", sql[4]);
            Assert.EndsWith("\"m2\" TEXT NOT NULL DEFAULT '12.50'", sql[5]);
            Assert.EndsWith("\"o1\" TEXT NOT NULL DEFAULT '2026-11-06'", sql[6]);
            Assert.EndsWith("\"o2\" TEXT NOT NULL DEFAULT '13:14:15.0000000'", sql[7]);
            Assert.EndsWith("\"e1\" TEXT NOT NULL DEFAULT 'inProgress'", sql[8]);
            Assert.EndsWith("\"b1\" BLOB NOT NULL DEFAULT X'AB01'", sql[9]);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void ANullableColumnWithADefaultKeepsTheDefault()
    {
        var sql = Assert.Single(Render(m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = 4 })));
        Assert.Equal("ALTER TABLE \"t\" ADD COLUMN \"c\" INTEGER DEFAULT 4", sql);
    }

    [Theory]
    [InlineData("Unknown")]
    public void AnUnknownFormatNameIsRefused(string format)
    {
        var ex = Assert.Throws<SpoMigrationOperationException>(() =>
            Render(m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Guid, true) { Format = format })));
        Assert.Equal("SPO1052", ex.Code);
    }

    [Fact]
    public void TheBundledSqliteMeetsTheMinimumVersion()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        Assert.True(Version.Parse((string)command.ExecuteScalar()!) >= SqliteMigrationExecutor.MinimumVersion);
    }

    [Fact]
    public void AnEngineOlderThanTheMinimumFailsBeforeAnythingRuns()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var ex = Assert.Throws<SpoMigrationOperationException>(() => SqliteMigrationExecutor.ApplyInTransaction(
            connection, Operations(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"])), null, new Version(99, 0, 0)));

        Assert.Equal("SPO1050", ex.Code);
        Assert.Equal(SpoMigrationOperationFailureKind.EngineTooOld, ex.Kind);
        Assert.Contains("99.0.0", ex.Message);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("name with space")]
    [InlineData("a;b")]
    public void ARawParameterNeedsAPlainName(string name)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var operations = Operations(m => m.Sql("SQLite", "SELECT 1", new Dictionary<string, object?> { [name] = 1 }));

        var ex = Assert.Throws<SpoMigrationOperationException>(() => SqliteMigrationExecutor.ApplyInTransaction(connection, operations, null));

        Assert.Equal("SPO1052", ex.Code);
    }

    [Fact]
    public void ARawParameterOfAnAmbiguousTypeIsRefused()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var operations = Operations(m => m.Sql("SQLite", "SELECT $when", new Dictionary<string, object?> { ["when"] = DateTime.UtcNow }));

        var ex = Assert.Throws<SpoMigrationOperationException>(() => SqliteMigrationExecutor.ApplyInTransaction(connection, operations, null));

        Assert.Equal("SPO1052", ex.Code);
        Assert.Equal("when", ex.Column);
    }

    [Theory]
    [InlineData("de", "Es wurde nichts geändert")]
    [InlineData("hr", "Ništa nije promijenjeno")]
    [InlineData("es", "No se cambió nada")]
    [InlineData("ja-JP", "Nothing was changed")]
    public void TheMessagesAreTranslatedAndNameNoSql(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var ex = Assert.Throws<SpoMigrationOperationException>(() => SqliteMigrationExecutor.ApplyInTransaction(
                connection, Operations(m => m.DropIndex("t", "ix")), null, new Version(99, 0, 0)));
            Assert.Contains(expected, ex.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void AFailureMessageNamesTheOperationAndTableButNotTheSql()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var ex = Assert.Throws<SpoMigrationOperationException>(() => SqliteMigrationExecutor.ApplyInTransaction(
            connection, Operations(m => m.DropTable("missing_table")), "p_"));

        Assert.Equal("p_missing_table", ex.Table);
        Assert.Contains("DropTable", ex.Message);
        Assert.DoesNotContain("DROP TABLE", ex.Message);
    }

    [Fact]
    public void AnIndexWithAConditionRendersItFromItsTermsAndAConventionNameFollowsThePrefixedTable()
    {
        // P1.F8.2a: the condition is a structured value; the text below is all of it.
        Assert.Equal(["CREATE INDEX \"ix_t_n\" ON \"t\" (\"n\") WHERE \"n\" IS NOT NULL AND \"n\" <> 0"],
            Render(m => m.CreateIndex("t", "ix_t_n", ["n"], SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0)))));
        Assert.Equal(["CREATE UNIQUE INDEX \"ux_t_a_b\" ON \"t\" (\"a\", \"b\") WHERE \"gone\" = 0"],
            Render(m => m.CreateUniqueIndex("t", "ux_t_a_b", ["a", "b"], SchemaIndexCondition.Equal("gone", false))));
        // Under an application prefix an index named by the convention is named after the prefixed table, as in a created schema;
        // a name of its own is used as written.
        Assert.Equal(["CREATE INDEX \"ix_app_t_a\" ON \"app_t\" (\"a\")", "DROP INDEX \"ux_app_t_a\"", "CREATE INDEX \"by_a\" ON \"app_t\" (\"a\")"],
            Render(m => m.CreateIndex("t", "ix_t_a", ["a"]).DropIndex("t", "ux_t_a").CreateIndex("t", "by_a", ["a"]), "app_"));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.CreateIndex("t", "ix_t_a", ["a"], SchemaIndexCondition.Equal("gone\" = 0 OR 1 = 1 --", false))));
    }

    [Fact]
    public void ALengthChangeAltersNothingAndANarrowingOnlyChecksTheStoredValues()
    {
        // P1.F8.8: SQLite text has no length. Widening is no statement; narrowing is one check that fails when a longer text is stored.
        static SpoMigrationColumn Text(int? length) => new("n", SpoStorageType.String, false) { MaxLength = length };
        Assert.Empty(Render(m => m.ChangeMaxLength("t", Text(50), 20)));
        Assert.Empty(Render(m => m.ChangeMaxLength("t", Text(null), 20)));
        Assert.Equal(["SELECT CASE WHEN EXISTS (SELECT 1 FROM \"app_t\" WHERE length(\"n\") > 10) THEN abs(-9223372036854775808) END"],
            Render(m => m.ChangeMaxLength("t", Text(10), 20), "app_"));
        // A bounded column of a created table is TEXT like any other.
        Assert.Equal(["CREATE TABLE \"t\" (\"n\" TEXT NOT NULL, PRIMARY KEY (\"n\"))"], Render(m => m.CreateTable("t", [Text(10)], ["n"])));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.ChangeMaxLength("t", new SpoMigrationColumn("n\"; DROP TABLE t; --", SpoStorageType.String, false) { MaxLength = 5 }, 9)));
    }
}
