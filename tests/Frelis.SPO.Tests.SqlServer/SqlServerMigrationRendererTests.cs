using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The Transact-SQL a migration operation becomes (card P1.F12.6); rendering needs no server.</summary>
public sealed class SqlServerMigrationRendererTests
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) => new(name, type, nullable);

    private static IReadOnlyList<string> Render(Action<SpoMigrationBuilder> up, string? prefix = null)
    {
        var renderer = new SqlServerMigrationRenderer(new SqlServerDialect("dbo"), prefix);
        return [.. new Ops(up).GetOperations().SelectMany(renderer.Render)];
    }

    private static IReadOnlyList<string> ForeignKeys(Action<SpoMigrationBuilder> up, string? prefix = null)
    {
        var renderer = new SqlServerMigrationRenderer(new SqlServerDialect("dbo"), prefix);
        return [.. new Ops(up).GetOperations().SelectMany(renderer.RenderForeignKeys)];
    }

    [Fact]
    public void ScriptedOperationsThatDeclareVariablesRunInTheirOwnBatches()
    {
        var statements = Render(m =>
        {
            m.CreateUniqueIndex("t", "ux_t_a", ["a"]);
            m.CreateUniqueIndex("t", "ux_t_b", ["b"]);
        });
        Assert.Equal(2, statements.Count);
        Assert.All(statements, statement => Assert.True(SqlServerMigrationRunner.NeedsOwnBatch(statement)));
        var sql = SqlServerMigrationRunner.ScriptSql(new SqlServerDialect("dbo"));
        Assert.All(statements, statement =>
            Assert.StartsWith("EXEC sys.sp_executesql N'DECLARE @spo_filter", sql.DataStatement(statement), StringComparison.Ordinal));
        Assert.False(SqlServerMigrationRunner.NeedsOwnBatch("ALTER TABLE [t] ADD [x] int"));
    }

    [Theory]
    [InlineData(null, false, "nvarchar(450)")]
    [InlineData("TenantId", false, "nvarchar(442)")]
    [InlineData("TenantId", true, "nvarchar(434)")]
    public void ATextKeyOfATableCreatedInTenantModeHasTheLengthOfTheModelsOwnTable(string? tenantColumn, bool companyMode, string expected)
    {
        // Card P1.F10.21: the schema check after a migration compares the column with the model's table, which is 442 or 434 in these modes.
        var renderer = new SqlServerMigrationRenderer(new SqlServerDialect("dbo"), null) { TenantColumn = tenantColumn, CompanyMode = companyMode };
        var columns = tenantColumn is null
            ? new[] { Col("Id", SpoStorageType.String) }
            : [Col(tenantColumn, SpoStorageType.Guid), Col("Id", SpoStorageType.String)];
        var keys = tenantColumn is null ? new[] { "Id" } : [tenantColumn, "Id"];
        var sql = string.Join("\n", new Ops(m => m.CreateTable("TnLabel", columns, keys)).GetOperations().SelectMany(renderer.Render));

        Assert.Contains("[Id] " + expected, sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollatedColumnGetsItsNativeCollation()
    {
        // D-154, card P1.F18.20: the column of a declared collation gets the provider's native collation.
        var collated = Col("name", SpoStorageType.String, true) with { Collation = "hr-HR" };
        var added = string.Join("\n", Render(m => m.AddColumn("t", collated)));
        var created = string.Join("\n", Render(m => m.CreateTable("t", [Col("Id", SpoStorageType.Int32), collated with { CollationIgnoresCase = true }], ["Id"])));

        Assert.Contains("[name] nvarchar(max) COLLATE Croatian_100_CS_AS_SC NULL", added, StringComparison.Ordinal);
        Assert.Contains("COLLATE Croatian_100_CI_AS_SC", created, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollationTheProviderCannotProvideIsRefused()
    {
        var collated = Col("name", SpoStorageType.String, true) with { Collation = "ja-JP" };
        foreach (var up in new Action<SpoMigrationBuilder>[] { m => m.AddColumn("t", collated), m => m.CreateTable("t", [Col("Id", SpoStorageType.Int32), collated], ["Id"]) })
        {
            var error = Assert.Throws<SpoMigrationOperationException>(() => Render(up));
            Assert.Equal((SpoMigrationOperationFailureKind.Refused, "name"), (error.Kind, error.Column));
        }
    }

    [Fact]
    public void ACreatedTableIsTheTableTheModelWouldCreateAndItsForeignKeysComeAfterwards()
    {
        void Up(SpoMigrationBuilder m) => m.CreateTable("Order",
            [Col("Id", SpoStorageType.Int64), Col("CustomerCode", SpoStorageType.String), Col("ParentId", SpoStorageType.Int64, true), Col("Note", SpoStorageType.String, true)],
            ["Id"],
            [new SpoMigrationForeignKey(["CustomerCode"], "Customer", ["Code"]), new SpoMigrationForeignKey(["ParentId"], "Order", ["Id"])],
            [["CustomerCode", "ParentId"]]);

        // The reference column has the bounded length of a key; the reference to another table is not inline, the self-reference is.
        Assert.Equal(
            ["CREATE TABLE [dbo].[app_Order] ([Id] bigint NOT NULL, [CustomerCode] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL, [ParentId] bigint NULL, " +
             "[Note] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, CONSTRAINT [pk_app_Order] PRIMARY KEY CLUSTERED ([Id]), " +
             "CONSTRAINT [fk_app_Order_ParentId] FOREIGN KEY ([ParentId]) REFERENCES [dbo].[app_Order] ([Id])); " +
             "CREATE UNIQUE INDEX [ux_app_Order_CustomerCode_ParentId] ON [dbo].[app_Order] ([CustomerCode], [ParentId]) WHERE [ParentId] IS NOT NULL"],
            Render(Up, "app_"));
        Assert.Equal(
            ["ALTER TABLE [dbo].[app_Order] ADD CONSTRAINT [fk_app_Order_CustomerCode] FOREIGN KEY ([CustomerCode]) REFERENCES [dbo].[app_Customer] ([Code])"],
            ForeignKeys(Up, "app_"));
    }

    [Fact]
    public void AnAddedReferenceColumnCarriesItsNamedForeignKeyAndTheBoundedTextOfAKeyColumn()
    {
        // P1.F5c.1b: the column of a reference added by a migration. The referenced table exists, so the key is part of the statement.
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [owner] uniqueidentifier NULL CONSTRAINT [fk_t_owner] FOREIGN KEY REFERENCES [dbo].[o] ([Id])"],
            Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o", "Id")));
        // A text reference is a foreign-key column: bounded, as CREATE TABLE makes it, so it can be indexed. The prefix applies to both tables.
        Assert.Equal(["ALTER TABLE [dbo].[app_t] ADD [region] nvarchar(450) COLLATE Latin1_General_100_BIN2 NULL CONSTRAINT [fk_app_t_region] FOREIGN KEY REFERENCES [dbo].[app_region] ([Id])"],
            Render(m => m.AddColumn("t", Col("region", SpoStorageType.String, true), "region", "Id"), "app_"));
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [rank] int NOT NULL CONSTRAINT [df_t_rank] DEFAULT 7 CONSTRAINT [fk_t_rank] FOREIGN KEY REFERENCES [dbo].[r] ([Id])"],
            Render(m => m.AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, false) { DefaultValue = 7 }, "r", "Id")));
        // The key of an added column is not one of a created table: nothing is left for the pass that adds those afterwards.
        Assert.Empty(ForeignKeys(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o", "Id")));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o]; DROP TABLE [t", "Id")));
    }

    [Fact]
    public void AnAddedColumnHasANamedDefaultThatAlsoFillsExistingRowsOfANullableColumn()
    {
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [note] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL"],
            Render(m => m.AddColumn("t", Col("note", SpoStorageType.String, true))));
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [rank] int NOT NULL CONSTRAINT [df_t_rank] DEFAULT 7"],
            Render(m => m.AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, false) { DefaultValue = 7 })));
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [rank] int NULL CONSTRAINT [df_t_rank] DEFAULT 7 WITH VALUES"],
            Render(m => m.AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, true) { DefaultValue = 7 })));
        Assert.Equal(["ALTER TABLE [dbo].[t] ADD [state] nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT [df_t_state] DEFAULT N'open'"],
            Render(m => m.AddColumn("t", new SpoMigrationColumn("state", SpoStorageType.Int32, false) { Format = nameof(SpoEnumFormat.TextCamelCase), DefaultValue = "open" })));
    }

    [Fact]
    public void ADroppedColumnTakesItsDefaultWithItAndARenamedOneRenamesIt()
    {
        Assert.Equal(
            ["ALTER TABLE [dbo].[t] DROP CONSTRAINT IF EXISTS [df_t_rank]", "ALTER TABLE [dbo].[t] DROP COLUMN [rank]"],
            Render(m => m.DropColumn("t", "rank")));
        Assert.Equal(
            ["EXEC sp_rename N'[dbo].[t].[rank]', N'level', N'COLUMN'",
             "IF OBJECT_ID(N'[dbo].[df_t_rank]', N'D') IS NOT NULL EXEC sp_rename N'[dbo].[df_t_rank]', N'df_t_level', N'OBJECT'"],
            Render(m => m.RenameColumn("t", "rank", "level")));
    }

    [Fact]
    public void TablesAreDroppedAndRenamedWithTheirPrimaryKeyName()
    {
        Assert.Equal(["DROP TABLE [dbo].[t]"], Render(m => m.DropTable("t")));
        Assert.Equal(
            ["EXEC sp_rename N'[dbo].[t]', N'u'",
             "IF OBJECT_ID(N'[dbo].[pk_t]', N'PK') IS NOT NULL EXEC sp_rename N'[dbo].[pk_t]', N'pk_u', N'OBJECT'"],
            Render(m => m.RenameTable("t", "u")));
    }

    [Fact]
    public void AnIndexNamesItsTableAndAUniqueIndexFiltersItsNullableColumnsWhenItRuns()
    {
        Assert.Equal(["CREATE INDEX [ix_t_a] ON [dbo].[t] ([a], [b])"], Render(m => m.CreateIndex("t", "ix_t_a", ["a", "b"])));
        Assert.Equal(["DROP INDEX [ix_t_a] ON [dbo].[t]"], Render(m => m.DropIndex("t", "ix_t_a")));

        var unique = Assert.Single(Render(m => m.CreateUniqueIndex("t", "ux_t_a", ["a", "b"])));
        Assert.Equal(
            "DECLARE @spo_filter nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), QUOTENAME(c.name) + N' IS NOT NULL'), N' AND ') WITHIN GROUP (ORDER BY k.pos) " +
            "FROM (VALUES (1, N'a'), (2, N'b')) k(pos, name) JOIN sys.columns c ON c.object_id = OBJECT_ID(N'[dbo].[t]') AND c.name = k.name AND c.is_nullable = 1); " +
            "DECLARE @spo_sql nvarchar(max) = N'CREATE UNIQUE INDEX [ux_t_a] ON [dbo].[t] ([a], [b])' + ISNULL(N' WHERE ' + @spo_filter, N''); " +
            "EXEC sp_executesql @spo_sql",
            unique);
    }

    private static string Default(SpoStorageType type, object value, int? precision = null, int? scale = null)
    {
        var column = new SpoMigrationColumn("c", type, false) { DefaultValue = value, Precision = precision, Scale = scale };
        return SqlServerMigrationRenderer.Literal(column, SqlServerMigrationRenderer.ToSchema(column, "t"), "t");
    }

    [Fact]
    public void ADefaultIsALiteralInTheStoredForm()
    {
        Assert.Equal("1", Default(SpoStorageType.Boolean, true));
        Assert.Equal("0", Default(SpoStorageType.Boolean, false));
        Assert.Equal("-5", Default(SpoStorageType.Int32, -5));
        Assert.Equal("9000000000", Default(SpoStorageType.Int64, 9_000_000_000L));
        Assert.Equal("12.50", Default(SpoStorageType.Decimal, 12.5m, 9, 2));
        Assert.Equal("CONVERT(float(53), '0.1')", Default(SpoStorageType.Double, 0.1));
        Assert.Equal("N'it''s'", Default(SpoStorageType.String, "it's"));
        // The Guid is written in its stored form, once.
        Assert.Equal("CONVERT(uniqueidentifier, 'ffeeddcc-bbaa-9988-6677-001122334455')", Default(SpoStorageType.Guid, new Guid("00112233-4455-6677-8899-aabbccddeeff")));
        Assert.Equal("CONVERT(datetime2(6), '2026-11-14T08:30:15.123456', 126)",
            Default(SpoStorageType.DateTime, new DateTime(2026, 11, 14, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234560)));
        Assert.Equal("CONVERT(date, '2026-11-14', 23)", Default(SpoStorageType.DateOnly, new DateOnly(2026, 11, 14)));
        Assert.Equal("CONVERT(time(6), '08:30:15.000000', 114)", Default(SpoStorageType.TimeOnly, new TimeOnly(8, 30, 15)));
        Assert.Equal("0x0A0BFF", Default(SpoStorageType.Binary, new byte[] { 10, 11, 255 }));
    }

    [Theory]
    [InlineData("'; DROP TABLE victim; --")]
    [InlineData("N'x' + CHAR(39)")]
    [InlineData("]; DROP TABLE [victim]")]
    [InlineData("\\'; --")]
    public void AHostileTextDefaultIsOneQuotedLiteral(string hostile)
    {
        var literal = Default(SpoStorageType.String, hostile);

        Assert.Equal("N'" + hostile.Replace("'", "''", StringComparison.Ordinal) + "'", literal);
        // Every quote of the value is doubled, so the literal has an even number of quotes and ends where it should.
        Assert.Equal(0, literal.Count(ch => ch == '\'') % 2);
    }

    [Fact]
    public void ADefaultThatDoesNotFitItsColumnIsRefusedWithTheCodeOfTheOtherProviders()
    {
        static SpoMigrationOperationFailureKind Kind(SpoStorageType type, object value) =>
            Assert.Throws<SpoMigrationOperationException>(() => Default(type, value)).Kind;

        Assert.Equal(SpoMigrationOperationFailureKind.ValueNotRenderable, Kind(SpoStorageType.Int32, "text"));
        Assert.Equal(SpoMigrationOperationFailureKind.ValueNotRenderable, Kind(SpoStorageType.Double, double.NaN));
        Assert.Equal(SpoMigrationOperationFailureKind.ValueNotRenderable, Kind(SpoStorageType.String, "a\0b"));
        Assert.Equal(SpoMigrationOperationFailureKind.ValueNotRenderable, Kind(SpoStorageType.DateTime, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)));
    }

    [Theory]
    [InlineData("t]; DROP TABLE x; --")]
    [InlineData("t'; --")]
    [InlineData("a b")]
    public void AHostileNameIsRefusedInEveryOperation(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.DropTable(name)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.RenameTable("t", name)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.RenameColumn("t", "a", name)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.DropColumn("t", name)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.CreateUniqueIndex("t", "ux", [name])));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.DropIndex("t", name)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.AddColumn("t", Col(name, SpoStorageType.Int32))));
    }

    [Fact]
    public void TheLockNameDependsOnTheSchemaAndTheHistoryTableAndFitsALockName()
    {
        var dbo = SqlServerMigrationRunner.LockName(new SqlServerDialect("dbo"), "app_spo_migrations");

        Assert.StartsWith("spo_migrations_", dbo, StringComparison.Ordinal);
        Assert.True(dbo.Length <= 255);
        Assert.Equal(dbo, SqlServerMigrationRunner.LockName(new SqlServerDialect("dbo"), "app_spo_migrations"));
        Assert.NotEqual(dbo, SqlServerMigrationRunner.LockName(new SqlServerDialect("sales"), "app_spo_migrations"));
        Assert.NotEqual(dbo, SqlServerMigrationRunner.LockName(new SqlServerDialect("dbo"), "other_spo_migrations"));
    }

    [Fact]
    public void AnIndexWithAConditionRendersItFromItsTermsAndAConventionNameFollowsThePrefixedTable()
    {
        // P1.F8.2a: the condition is a structured value; the text below is all of it.
        Assert.Equal(["CREATE INDEX [ix_t_n] ON [dbo].[t] ([n]) WHERE [n] IS NOT NULL AND [n] <> 0"],
            Render(m => m.CreateIndex("t", "ix_t_n", ["n"], SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0)))));
        // A unique index: the IS NOT NULL terms of its nullable columns come first, read from the catalog when it runs, then the condition.
        Assert.Equal(
            "DECLARE @spo_filter nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), QUOTENAME(c.name) + N' IS NOT NULL'), N' AND ') WITHIN GROUP (ORDER BY k.pos) " +
            "FROM (VALUES (1, N'a'), (2, N'b')) k(pos, name) JOIN sys.columns c ON c.object_id = OBJECT_ID(N'[dbo].[t]') AND c.name = k.name AND c.is_nullable = 1); " +
            "DECLARE @spo_sql nvarchar(max) = N'CREATE UNIQUE INDEX [ux_t_a_b] ON [dbo].[t] ([a], [b])' + ISNULL(N' WHERE ' + @spo_filter + N' AND [gone] = 0', N' WHERE [gone] = 0'); " +
            "EXEC sp_executesql @spo_sql",
            Assert.Single(Render(m => m.CreateUniqueIndex("t", "ux_t_a_b", ["a", "b"], SchemaIndexCondition.Equal("gone", false)))));
        // A column the condition already requires a value in is not filtered a second time; with no other column the statement is plain.
        Assert.Equal(["CREATE UNIQUE INDEX [ux_t_n] ON [dbo].[t] ([n]) WHERE [n] IS NOT NULL AND [n] <> 0"],
            Render(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0)))));
        // Under an application prefix an index named by the convention is named after the prefixed table, as in a created schema;
        // a name of its own is used as written.
        Assert.Equal(["CREATE INDEX [ix_app_t_a] ON [dbo].[app_t] ([a])", "DROP INDEX [ux_app_t_a] ON [dbo].[app_t]", "CREATE INDEX [by_a] ON [dbo].[app_t] ([a])"],
            Render(m => m.CreateIndex("t", "ix_t_a", ["a"]).DropIndex("t", "ux_t_a").CreateIndex("t", "by_a", ["a"]), "app_"));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.CreateIndex("t", "ix_t_a", ["a"], SchemaIndexCondition.Equal("gone] = 0 OR 1 = 1 --", false))));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.CreateUniqueIndex("t", "ux_t_a", ["a"], SchemaIndexCondition.Equal("gone] = 0 OR 1 = 1 --", false))));
    }

    [Fact]
    public void ADeclaredLengthIsNvarcharAndANarrowingChecksTheStoredValuesFirst()
    {
        // P1.F8.8. ALTER COLUMN states type, collation and nullability again; a narrowing first fails with a text of its own when
        // a stored value is longer, because the server's own message for that can quote the value.
        const string Bin2 = "Latin1_General_100_BIN2";
        static SpoMigrationColumn Text(int? length, bool nullable = false) => new("n", SpoStorageType.String, nullable) { MaxLength = length };
        Assert.Equal([$"ALTER TABLE [dbo].[t] ADD [n] nvarchar(40) COLLATE {Bin2} NULL"], Render(m => m.AddColumn("t", Text(40, nullable: true))));
        Assert.Equal([$"ALTER TABLE [dbo].[app_t] ALTER COLUMN [n] nvarchar(50) COLLATE {Bin2} NOT NULL"], Render(m => m.ChangeMaxLength("t", Text(50), 20), "app_"));
        Assert.Equal([$"ALTER TABLE [dbo].[t] ALTER COLUMN [n] nvarchar(max) COLLATE {Bin2} NULL"], Render(m => m.ChangeMaxLength("t", Text(null, nullable: true), 20)));
        // Above 4 000 characters the column is nvarchar(max).
        Assert.Equal([$"ALTER TABLE [dbo].[t] ALTER COLUMN [n] nvarchar(max) COLLATE {Bin2} NOT NULL"], Render(m => m.ChangeMaxLength("t", Text(5000), 20)));
        Assert.Equal(
            [
                "IF EXISTS (SELECT 1 FROM [dbo].[t] WHERE DATALENGTH([n]) > 20) THROW 51077, N'A stored text is longer than the new length of the column.', 1",
                $"ALTER TABLE [dbo].[t] ALTER COLUMN [n] nvarchar(10) COLLATE {Bin2} NOT NULL",
            ],
            Render(m => m.ChangeMaxLength("t", Text(10), 20)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.ChangeMaxLength("t", new SpoMigrationColumn("n]; DROP TABLE t; --", SpoStorageType.String, false) { MaxLength = 5 }, 9)));
    }
}
