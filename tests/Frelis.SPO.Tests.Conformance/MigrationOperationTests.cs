using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Every first-version migration operation against a real database, plus the refusals and the injection cases (D-68, MG-05). A provider
/// runs the operations through its own internal executor (<see cref="ProviderDatabase.ApplyOperations"/>), in one transaction.
/// </summary>
public abstract class MigrationOperationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private void Apply(Action<SpoMigrationBuilder> up, string? prefix = null) => Db.ApplyOperations(new Ops(up).GetOperations(), prefix);

    private SpoMigrationOperationException Fails(Action<SpoMigrationBuilder> up, string? prefix = null) =>
        Assert.Throws<SpoMigrationOperationException>(() => Apply(up, prefix));

    private SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) =>
        new(name, type, nullable) { MaxLength = type == SpoStorageType.String ? Db.IndexableTextLength : null };

    // A parent and a child with a foreign key, the base of several tests.
    private void ParentAndChild(SpoMigrationBuilder m) => m
        .CreateTable("parent", [Col("id", SpoStorageType.Int64), Col("label", SpoStorageType.String, true)], ["id"])
        .CreateTable("child", [Col("id", SpoStorageType.Int64), Col("parent_id", SpoStorageType.Int64, true)], ["id"],
            [new(["parent_id"], "parent", ["id"])]);

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""));

    // ---- one test per operation ----

    [ConformanceFact]
    public void CreateTableMakesTheTableWithItsColumnsAndKey()
    {
        Apply(m => m.CreateTable("item", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String), Col("note", SpoStorageType.String, true)], ["id"]));

        Assert.Equal(["item"], Db.TableNames());
        Assert.Equal(["id", "name", "note"], Db.ColumnNames("item"));
        Assert.Equal("id", Db.PrimaryKeyColumn("item"));
        Db.Execute("INSERT INTO \"item\" (\"id\", \"name\") VALUES (1, 'a')");
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"item\" (\"id\", \"name\") VALUES (1, 'b')"));
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"item\" (\"id\", \"name\", \"note\") VALUES (2, NULL, 'x')"));
    }

    [ConformanceFact]
    public void CreateTableWithAForeignKeyEnforcesItAndNeedsNoOrder()
    {
        // The child comes first: forward references are fine, only the final state is checked.
        Apply(m => m
            .CreateTable("child", [Col("id", SpoStorageType.Int64), Col("parent_id", SpoStorageType.Int64, true)], ["id"], [new(["parent_id"], "parent", ["id"])])
            .CreateTable("parent", [Col("id", SpoStorageType.Int64)], ["id"]));

        Db.Execute("INSERT INTO \"parent\" (\"id\") VALUES (1)");
        Db.Execute("INSERT INTO \"child\" (\"id\", \"parent_id\") VALUES (1, 1)");
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"child\" (\"id\", \"parent_id\") VALUES (2, 99)"));
    }

    [ConformanceFact]
    public void CreateTableWithAUniqueKeyEnforcesIt()
    {
        Apply(m => m.CreateTable("account", [Col("id", SpoStorageType.Int64), Col("email", SpoStorageType.String)], ["id"], uniqueKeys: [["email"]]));

        Db.Execute("INSERT INTO \"account\" (\"id\", \"email\") VALUES (1, 'a@x')");
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"account\" (\"id\", \"email\") VALUES (2, 'a@x')"));
    }

    [ConformanceFact]
    public void DropTableRemovesTheTable()
    {
        Apply(m => m.CreateTable("gone", [Col("id", SpoStorageType.Int64)], ["id"]));
        Apply(m => m.DropTable("gone"));

        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void RenameTableKeepsTheRows()
    {
        Apply(m => m.CreateTable("old_name", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"old_name\" (\"id\") VALUES (7)");

        Apply(m => m.RenameTable("old_name", "new_name"));

        Assert.Equal(["new_name"], Db.TableNames());
        Assert.Equal(7L, Convert.ToInt64(Db.Scalar("SELECT \"id\" FROM \"new_name\"")));
    }

    [ConformanceFact]
    public void AddColumnNullableLeavesExistingRowsNull()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");

        Apply(m => m.AddColumn("t", Col("note", SpoStorageType.String, true)));

        Assert.Equal(["id", "note"], Db.ColumnNames("t"));
        Assert.True(Db.Scalar("SELECT \"note\" FROM \"t\"") is null or DBNull);
    }

    [ConformanceFact]
    public void AddColumnNotNullGivesExistingRowsTheDefault()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");

        Apply(m => m.AddColumn("t", new SpoMigrationColumn("qty", SpoStorageType.Int32, false) { DefaultValue = 5 }));

        Assert.Equal(5L, Convert.ToInt64(Db.Scalar("SELECT \"qty\" FROM \"t\"")));
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"t\" (\"id\", \"qty\") VALUES (2, NULL)"));
    }

    [ConformanceFact]
    public void RenameColumnKeepsTheValues()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("old_col", SpoStorageType.String)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\", \"old_col\") VALUES (1, 'kept')");

        Apply(m => m.RenameColumn("t", "old_col", "new_col"));

        Assert.Equal(["id", "new_col"], Db.ColumnNames("t"));
        Assert.Equal("kept", Db.Scalar("SELECT \"new_col\" FROM \"t\""));
    }

    [ConformanceFact]
    public void DropColumnRemovesAPlainColumn()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("extra", SpoStorageType.String, true)], ["id"]));

        Apply(m => m.DropColumn("t", "extra"));

        Assert.Equal(["id"], Db.ColumnNames("t"));
    }

    [ConformanceFact]
    public void CreateIndexAppearsInTheSchema()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String)], ["id"]));

        Apply(m => m.CreateIndex("t", "ix_t_name", ["name"]));

        Assert.Contains("ix_t_name", Db.SchemaFingerprint());
        Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (1, 'dup')");
        Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (2, 'dup')");
    }

    [ConformanceFact]
    public void CreateUniqueIndexRejectsDuplicates()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String)], ["id"]));

        Apply(m => m.CreateUniqueIndex("t", "ux_t_name", ["name"]));

        Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (1, 'dup')");
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (2, 'dup')"));
    }

    [ConformanceFact]
    public void CreateUniqueIndexOverExistingDuplicatesFailsAndChangesNothing()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (1, 'dup')");
        Db.Execute("INSERT INTO \"t\" (\"id\", \"name\") VALUES (2, 'dup')");

        var ex = Fails(m => m.AddColumn("t", Col("other", SpoStorageType.String, true)).CreateUniqueIndex("t", "ux_t_name", ["name"]));

        // Fail closed, with the index named: the data is made unique first (D-87).
        Assert.Equal("SPO1126", ex.Code);
        Assert.Equal(SpoMigrationOperationFailureKind.DuplicateRows, ex.Kind);
        Assert.Equal(("t", "ux_t_name", null), (ex.Table, ex.Index, ex.Column));
        Assert.DoesNotContain("dup", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["id", "name"], Db.ColumnNames("t"));
    }

    [ConformanceFact]
    public void DropIndexRemovesIt()
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String)], ["id"]).CreateIndex("t", "ix_t_name", ["name"]));

        Apply(m => m.DropIndex("t", "ix_t_name"));

        Assert.DoesNotContain("ix_t_name", Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void RawSqlForThisProviderRunsWithItsParametersAndOthersAreSkipped()
    {
        var provider = Db.CreateProvider().Name;
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String, true)], ["id"]));

        Apply(m => m
            .Sql(provider, Db.NativeSql("INSERT INTO \"t\" (\"id\", \"name\") VALUES (1, $name)"), new Dictionary<string, object?> { ["name"] = "from sql" })
            .Sql("SomeOtherDatabase", "THIS IS NOT SQL AT ALL"));

        Assert.Equal("from sql", Db.Scalar("SELECT \"name\" FROM \"t\""));
    }

    [ConformanceFact]
    public void ViewPrefixTokenIsNotExpandedInRawMigrationSql()
    {
        var provider = Db.CreateProvider().Name;
        Apply(m => m.Sql(provider, Db.NativeSql("CREATE TABLE \"app_probe\" (\"{prefix}id\" INTEGER NOT NULL PRIMARY KEY)")), "app_");
        Assert.Equal(["{prefix}id"], Db.ColumnNames("app_probe"));
    }

    [ConformanceFact]
    public void TheTablePrefixIsAddedToTablesAndForeignKeyTargets()
    {
        Apply(ParentAndChild, "app_");

        Assert.Equal(["app_child", "app_parent"], Db.TableNames());
        Db.Execute("INSERT INTO \"app_parent\" (\"id\") VALUES (1)");
        Db.Execute("INSERT INTO \"app_child\" (\"id\", \"parent_id\") VALUES (1, 1)");
        Assert.ThrowsAny<Exception>(() => Db.Execute("INSERT INTO \"app_child\" (\"id\", \"parent_id\") VALUES (2, 9)"));

        Apply(m => m.RenameTable("child", "kid").CreateIndex("kid", "ix_kid", ["parent_id"]).AddColumn("kid", Col("x", SpoStorageType.String, true)), "app_");
        Assert.Contains("app_kid", Db.TableNames());
    }

    // ---- refusals and failures ----

    [ConformanceFact]
    public void DropColumnOfAKeyIndexedUniqueOrForeignKeyColumnIsRefusedAndNothingChanges()
    {
        Apply(m =>
        {
            ParentAndChild(m);
            m.AddColumn("child", Col("code", SpoStorageType.String, true));
            m.AddColumn("child", Col("tag", SpoStorageType.String, true));
            m.CreateIndex("child", "ix_child_code", ["code"]);
            m.CreateUniqueIndex("child", "ux_child_tag", ["tag"]);
        });

        foreach (var column in new[] { "id", "code", "tag", "parent_id" })
        {
            var ex = Fails(m => m.AddColumn("child", Col("marker_" + column, SpoStorageType.String, true)).DropColumn("child", column));
            Assert.Equal("SPO1051", ex.Code);
            Assert.Equal(SpoMigrationOperationFailureKind.Refused, ex.Kind);
            Assert.Equal("child", ex.Table);
            Assert.Equal(column, ex.Column);
        }

        Assert.Equal(["id", "parent_id", "code", "tag"], Db.ColumnNames("child"));
    }

    [ConformanceFact]
    public void AFailingOperationRollsBackEarlierOnesOfTheList()
    {
        var ex = Fails(m => m
            .CreateTable("first", [Col("id", SpoStorageType.Int64)], ["id"])
            .DropTable("never_existed"));

        Assert.Equal("SPO1054", ex.Code);
        Assert.Equal(SpoMigrationOperationFailureKind.OperationFailed, ex.Kind);
        Assert.NotNull(ex.InnerException);
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void RowsThatRefertoMissingRowsAfterTheOperationsFailTheWholeUpgrade()
    {
        var provider = Db.CreateProvider().Name;
        Apply(ParentAndChild);

        var ex = Fails(m => m
            .AddColumn("parent", Col("added", SpoStorageType.String, true))
            .Sql(provider, Db.NativeSql("INSERT INTO \"child\" (\"id\", \"parent_id\") VALUES (1, 404)")));

        Assert.Equal("SPO1053", ex.Code);
        // Without deferred keys the database refuses the row itself, in raw SQL that names no table.
        if (Db.ForeignKeysAreDeferred)
            Assert.Equal("child", ex.Table);
        Assert.Equal(0, Count("child"));
        Assert.Equal(["id", "label"], Db.ColumnNames("parent"));
    }

    [ConformanceFact]
    public void AnOrphanThatIsRepairedInsideTheMigrationPasses()
    {
        var provider = Db.CreateProvider().Name;
        Apply(ParentAndChild);

        if (!Db.ForeignKeysAreDeferred)
        {
            // The key is checked at the child's insert, so the repair comes too late: the upgrade fails closed and nothing stays.
            var failure = Fails(m => m
                .Sql(provider, Db.NativeSql("INSERT INTO \"child\" (\"id\", \"parent_id\") VALUES (1, 5)"))
                .Sql(provider, Db.NativeSql("INSERT INTO \"parent\" (\"id\") VALUES (5)")));
            Assert.Equal("SPO1053", failure.Code);
            Assert.Equal(0, Count("child"));
            return;
        }

        Apply(m => m
            .Sql(provider, Db.NativeSql("INSERT INTO \"child\" (\"id\", \"parent_id\") VALUES (1, 5)"))
            .Sql(provider, Db.NativeSql("INSERT INTO \"parent\" (\"id\") VALUES (5)")));

        Assert.Equal(1, Count("child"));
    }

    // ---- default values ----

    [ConformanceFact]
    public void DefaultsOfEveryKindAreStoredInTheColumnsFormat()
    {
        var id = new Guid("11111111-2222-3333-4444-555555555555");
        var at = new DateTime(2026, 11, 6, 12, 30, 15, 250, DateTimeKind.Utc);
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");

        Apply(m => m
            .AddColumn("t", new("flag", SpoStorageType.Boolean, false) { DefaultValue = true })
            .AddColumn("t", new("i32", SpoStorageType.Int32, false) { DefaultValue = -7 })
            .AddColumn("t", new("i64", SpoStorageType.Int64, false) { DefaultValue = long.MaxValue })
            .AddColumn("t", new("dbl", SpoStorageType.Double, false) { DefaultValue = 1.5 })
            .AddColumn("t", new("txt", SpoStorageType.String, false) { DefaultValue = "it's" })
            .AddColumn("t", new("guid", SpoStorageType.Guid, false) { DefaultValue = id })
            .AddColumn("t", new("moment", SpoStorageType.DateTime, false) { DefaultValue = at })
            .AddColumn("t", new("bin", SpoStorageType.Binary, false) { DefaultValue = new byte[] { 0, 1, 255 } }));

        var row = Db.Rows("SELECT \"flag\", \"i32\", \"i64\", \"dbl\", \"txt\", \"guid\", \"moment\", \"bin\" FROM \"t\"")[0];
        Assert.True(Db.ToBoolean(row[0]!));
        Assert.Equal(-7L, Convert.ToInt64(row[1]));
        Assert.Equal(long.MaxValue, Convert.ToInt64(row[2]));
        Assert.Equal(1.5, Convert.ToDouble(row[3]));
        Assert.Equal("it's", row[4]);
        Assert.Equal(id, Db.ToGuid(row[5]!));
        Assert.Equal(Db.Fit(at), Db.ToUtc(row[6]!));
        Assert.Equal(new byte[] { 0, 1, 255 }, (byte[])row[7]!);
    }

    [ConformanceTheory]
    [InlineData("'; DROP TABLE victim; --")]
    [InlineData("' OR '1'='1")]
    [InlineData("''''")]
    [InlineData("a;b")]
    [InlineData("x -- comment")]
    [InlineData("/* c */ y")]
    [InlineData("\"quoted\"")]
    [InlineData("back\\slash")]
    [InlineData("line\nbreak")]
    public void AHostileTextDefaultStaysDataAndNothingElseRuns(string hostile)
    {
        Apply(m => m.CreateTable("victim", [Col("id", SpoStorageType.Int64)], ["id"]).CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        Db.Execute("INSERT INTO \"t\" (\"id\") VALUES (1)");

        Apply(m => m.AddColumn("t", new SpoMigrationColumn("note", SpoStorageType.String, false) { DefaultValue = hostile }));

        Assert.Equal(hostile, Db.Scalar("SELECT \"note\" FROM \"t\""));
        Assert.Contains("victim", Db.TableNames());
    }

    [ConformanceFact]
    public void AHostileRawSqlParameterStaysData()
    {
        var provider = Db.CreateProvider().Name;
        Apply(m => m.CreateTable("victim", [Col("id", SpoStorageType.Int64)], ["id"]).CreateTable("t", [Col("id", SpoStorageType.Int64), Col("name", SpoStorageType.String)], ["id"]));
        const string hostile = "x'); DROP TABLE victim; --";

        Apply(m => m.Sql(provider, Db.NativeSql("INSERT INTO \"t\" (\"id\", \"name\") VALUES (1, $name)"), new Dictionary<string, object?> { ["name"] = hostile }));

        Assert.Equal(hostile, Db.Scalar("SELECT \"name\" FROM \"t\""));
        Assert.Contains("victim", Db.TableNames());
    }

    [ConformanceTheory]
    [InlineData("x\"; DROP TABLE victim; --")]
    [InlineData("a b")]
    [InlineData("1abc")]
    [InlineData("name;")]
    [InlineData("a--b")]
    public void AHostileIdentifierIsRejectedBeforeAnySqlRunsAndNothingChanges(string hostile)
    {
        Apply(m => m.CreateTable("victim", [Col("id", SpoStorageType.Int64)], ["id"]));

        Assert.Equal("SPO1054", Fails(m => m.CreateTable(hostile, [Col("id", SpoStorageType.Int64)], ["id"])).Code);
        Assert.Equal("SPO1054", Fails(m => m.RenameTable("victim", hostile)).Code);
        Assert.Equal("SPO1054", Fails(m => m.AddColumn("victim", Col(hostile, SpoStorageType.String, true))).Code);
        Assert.Equal("SPO1054", Fails(m => m.CreateIndex("victim", hostile, ["id"])).Code);
        Assert.Equal("SPO1054", Fails(m => m.CreateIndex("victim", "ix", [hostile])).Code);

        Assert.Equal(["victim"], Db.TableNames());
        Assert.Equal(["id"], Db.ColumnNames("victim"));
    }

    [ConformanceTheory]
    [InlineData("flag-guid-in-int")]
    [InlineData("naive-datetime")]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("nul-text")]
    [InlineData("string-in-int")]
    public void ADefaultThatDoesNotFitItsColumnIsRefusedWithNothingWritten(string kind)
    {
        Apply(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        var column = kind switch
        {
            "flag-guid-in-int" => new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = Guid.NewGuid() },
            "naive-datetime" => new SpoMigrationColumn("c", SpoStorageType.DateTime, true) { DefaultValue = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified) },
            "nan" => new SpoMigrationColumn("c", SpoStorageType.Double, true) { DefaultValue = double.NaN },
            "infinity" => new SpoMigrationColumn("c", SpoStorageType.Double, true) { DefaultValue = double.PositiveInfinity },
            "nul-text" => new SpoMigrationColumn("c", SpoStorageType.String, true) { DefaultValue = "a\0b" },
            _ => new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = "7" },
        };

        var ex = Fails(m => m.AddColumn("t", column));

        Assert.Equal("SPO1052", ex.Code);
        Assert.Equal("c", ex.Column);
        Assert.Equal(["id"], Db.ColumnNames("t"));
    }
}
