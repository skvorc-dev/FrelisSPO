using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[SpoEntity("5b0c7e0e-2d6f-4a53-9d0a-6f0c2b6a9e01")]
public partial class MgItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class MgModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MgItem.SpoMetadata];
}

/// <summary>Migration operations, the history and the lock against a real SQL Server (card P1.F12.6).</summary>
[Collection(SchemaChangeCollection.Name)]
public sealed class SqlServerMigrationOperationTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) => new(name, type, nullable);

    private static void Apply(SqlServerDatabase db, Action<SpoMigrationBuilder> up)
    {
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        SqlServerMigrationExecutor.ApplyInTransaction(connection, new Ops(up).GetOperations(), new SqlServerDialect(db.Schema), null);
    }

    private static SpoMigrationOperationException Fails(SqlServerDatabase db, Action<SpoMigrationBuilder> up) =>
        Assert.Throws<SpoMigrationOperationException>(() => Apply(db, up));

    private static bool TableExists(SqlServerDatabase db, string table) =>
        db.Scalar($"SELECT OBJECT_ID(N'[{db.Schema}].[{table}]', N'U')") is not null;

    [ConformanceFact]
    public void ChangingAndRemovingADefaultUsesTheActualConstraintAfterATableRename()
    {
        using var db = fixture.CreateDatabase();
        db.Execute($"CREATE TABLE [{db.Schema}].[Before] ([Id] int PRIMARY KEY, [Score] int NOT NULL CONSTRAINT [ApplicationDefault] DEFAULT (41))");
        db.Execute($"INSERT INTO [{db.Schema}].[Before] ([Id]) VALUES (1)");
        var score = Col("Score", SpoStorageType.Int32) with { ColumnDefault = new(null, null, "42") };
        Apply(db, migration => migration.RenameTable("Before", "After").ChangeColumnDefault("After", score));
        db.Execute($"INSERT INTO [{db.Schema}].[After] ([Id]) VALUES (2)");
        Assert.Equal(41, db.Scalar($"SELECT [Score] FROM [{db.Schema}].[After] WHERE [Id] = 1"));
        Assert.Equal(42, db.Scalar($"SELECT [Score] FROM [{db.Schema}].[After] WHERE [Id] = 2"));

        Apply(db, migration => migration.ChangeColumnDefault("After", score with { ColumnDefault = null }));
        Assert.Null(db.Scalar($"SELECT [definition] FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID(N'[{db.Schema}].[After]')"));
    }

    [ConformanceFact]
    public void ATableMayReferToOneCreatedLaterAndTheForeignKeyIsEnforced()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m
            .CreateTable("Order", [Col("Id", SpoStorageType.Int64), Col("CustomerCode", SpoStorageType.String)], ["Id"], [new SpoMigrationForeignKey(["CustomerCode"], "Customer", ["Code"])])
            .CreateTable("Customer", [Col("Code", SpoStorageType.String), Col("Name", SpoStorageType.String)], ["Code"]));

        db.Execute($"INSERT INTO [{db.Schema}].[Customer] ([Code], [Name]) VALUES (N'C1', N'n')");
        db.Execute($"INSERT INTO [{db.Schema}].[Order] ([Id], [CustomerCode]) VALUES (1, N'C1')");
        Assert.Equal(547, Assert.Throws<SqlException>(() => db.Execute($"INSERT INTO [{db.Schema}].[Order] ([Id], [CustomerCode]) VALUES (2, N'none')")).Number);
    }

    [ConformanceFact]
    public void AnAddedDefaultFillsTheExistingRowsOfANullableAndOfARequiredColumn()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));
        db.Execute($"INSERT INTO [{db.Schema}].[t] ([id]) VALUES (1)");

        Apply(db, m => m
            .AddColumn("t", new SpoMigrationColumn("note", SpoStorageType.String, true) { DefaultValue = "it's" })
            .AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, false) { DefaultValue = 7 })
            .AddColumn("t", Col("free", SpoStorageType.Int32, true)));

        Assert.Equal("it's", db.Scalar($"SELECT [note] FROM [{db.Schema}].[t]"));
        Assert.Equal(7, db.Scalar($"SELECT [rank] FROM [{db.Schema}].[t]"));
        Assert.Null(db.Scalar($"SELECT [free] FROM [{db.Schema}].[t]"));
    }

    [ConformanceFact]
    public void AColumnWithADefaultCanBeRenamedAndDroppedAndATableRenamedSoThatItsOldNameIsFree()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"])
            .AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, false) { DefaultValue = 1 })
            .AddColumn("t", new SpoMigrationColumn("level", SpoStorageType.Int32, false) { DefaultValue = 2 }));

        Apply(db, m => m.RenameColumn("t", "rank", "grade").DropColumn("t", "grade").DropColumn("t", "level").RenameTable("t", "u")
            .CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"]));

        Assert.True(TableExists(db, "u"));
        Assert.True(TableExists(db, "t"));
        Assert.Equal(1, db.Scalar($"SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'[{db.Schema}].[u]')"));
        Assert.Equal(0, db.Scalar($"SELECT COUNT(*) FROM sys.default_constraints WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }

    [ConformanceFact]
    public void AUniqueIndexIsFilteredOnItsNullableColumnsOnly()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("code", SpoStorageType.Int32), Col("tax", SpoStorageType.Int32, true)], ["id"])
            .CreateUniqueIndex("t", "ux_t_tax", ["tax"]).CreateUniqueIndex("t", "ux_t_code", ["code"]).CreateIndex("t", "ix_t_code_tax", ["code", "tax"]));
        var table = $"[{db.Schema}].[t]";

        db.Execute($"INSERT INTO {table} ([id], [code], [tax]) VALUES (1, 1, NULL), (2, 2, NULL), (3, 3, 30)");
        Assert.Equal(2601, Assert.Throws<SqlException>(() => db.Execute($"INSERT INTO {table} ([id], [code], [tax]) VALUES (4, 4, 30)")).Number);
        Assert.Equal(2601, Assert.Throws<SqlException>(() => db.Execute($"INSERT INTO {table} ([id], [code], [tax]) VALUES (5, 1, NULL)")).Number);
        Assert.Equal("([tax] IS NOT NULL)", db.Scalar($"SELECT filter_definition FROM sys.indexes WHERE object_id = OBJECT_ID(N'{table}') AND name = N'ux_t_tax'"));
        Assert.Equal(false, db.Scalar($"SELECT has_filter FROM sys.indexes WHERE object_id = OBJECT_ID(N'{table}') AND name = N'ux_t_code'"));

        Apply(db, m => m.DropIndex("t", "ix_t_code_tax"));
        Assert.Equal(0, db.Scalar($"SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(N'{table}') AND name = N'ix_t_code_tax'"));
    }

    [ConformanceFact]
    public void AFailingMigrationLeavesNothingBehindAndNamesTheOperation()
    {
        using var db = fixture.CreateDatabase();

        var ex = Fails(db, m => m.CreateTable("kept", [Col("id", SpoStorageType.Int64)], ["id"]).DropTable("missing"));

        Assert.Equal(SpoMigrationOperationFailureKind.OperationFailed, ex.Kind);
        Assert.Equal("missing", ex.Table);
        Assert.IsType<SqlException>(ex.InnerException);
        // DDL is transactional: the table created before the failing operation is gone again.
        Assert.False(TableExists(db, "kept"));
    }

    [ConformanceFact]
    public void ARowThatRefersToNothingFailsTheMigrationWithTheForeignKeyCode()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m.CreateTable("parent", [Col("id", SpoStorageType.Int64)], ["id"]));

        var ex = Fails(db, m => m
            .CreateTable("child", [Col("id", SpoStorageType.Int64), Col("parent_id", SpoStorageType.Int64)], ["id"], [new SpoMigrationForeignKey(["parent_id"], "parent", ["id"])])
            .Sql("SQL Server", $"INSERT INTO [{db.Schema}].[child] ([id], [parent_id]) VALUES ($id, $parent)", new Dictionary<string, object?> { ["id"] = 1L, ["parent"] = 99L }));

        Assert.Equal(SpoMigrationOperationFailureKind.ForeignKeysViolated, ex.Kind);
        Assert.False(TableExists(db, "child"));
    }

    [ConformanceFact]
    public void DroppingAKeyColumnIsRefusedWithACodeBeforeAnyStatement()
    {
        using var db = fixture.CreateDatabase();
        Apply(db, m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("code", SpoStorageType.Int32)], ["id"]).CreateIndex("t", "ix_t_code", ["code"]));

        foreach (var column in new[] { "id", "code" })
        {
            var ex = Fails(db, m => m.DropColumn("t", column));
            Assert.Equal((SpoMigrationOperationFailureKind.Refused, "t", column), (ex.Kind, ex.Table, ex.Column));
        }
    }

    [ConformanceFact]
    public void RawSqlRunsWithParametersAndOnlyForItsProvider()
    {
        using var db = fixture.CreateDatabase();
        const string hostile = "x'); DROP TABLE [t]; --";

        Apply(db, m => m.CreateTable("t", [Col("id", SpoStorageType.Int64), Col("note", SpoStorageType.String, true)], ["id"])
            .Sql("SQL Server", $"INSERT INTO [{db.Schema}].[t] ([id], [note]) VALUES ($id, $note)", new Dictionary<string, object?> { ["id"] = 1L, ["note"] = hostile })
            .Sql("PostgreSQL", "this is not Transact-SQL")
            .Sql("SQLite", "nor is this"));

        Assert.Equal(hostile, db.Scalar($"SELECT [note] FROM [{db.Schema}].[t]"));
    }

    [ConformanceFact]
    public void TheSessionsLockTimeoutIsPutBackAfterAMigration()
    {
        using var db = fixture.CreateDatabase();
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        int LockTimeout()
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT @@LOCK_TIMEOUT";
            return (int)command.ExecuteScalar()!;
        }
        var before = LockTimeout();

        SqlServerMigrationExecutor.ApplyInTransaction(connection, new Ops(m => m.CreateTable("t", [Col("id", SpoStorageType.Int64)], ["id"])).GetOperations(),
            new SqlServerDialect(db.Schema), null);
        Assert.Throws<SpoMigrationOperationException>(() => SqlServerMigrationExecutor.ApplyInTransaction(connection,
            new Ops(m => m.DropTable("missing")).GetOperations(), new SqlServerDialect(db.Schema), null));

        Assert.Equal(before, LockTimeout());
    }

    private static SqlServerSpoConnection Open(SqlServerDatabase db) => (SqlServerSpoConnection)((ISpoProvider)db.CreateProvider()).Open();

    [ConformanceFact]
    public void MigrateCreatesAndStampsAnEmptySchemaAndThenHasNothingToDo()
    {
        using var db = fixture.CreateDatabase();
        var model = new SpoModelBuilder().AddModule<MgModule>().Build(db.CreateProvider());
        using var connection = Open(db);

        Assert.Throws<SpoMigrationStateException>(() => connection.EnsureSchema(model.Schema, SpoSchemaMode.RequireCurrent));
        connection.EnsureSchema(model.Schema, SpoSchemaMode.Migrate);

        var state = connection.ReadMigrationState(model.Schema);
        Assert.True(state.HasTables);
        Assert.True(state.HistoryExists);
        Assert.NotEmpty(state.Rows);
        Assert.True(TableExists(db, "MgItem"));
        // Up to date: both modes pass, and a second migrate changes nothing.
        connection.EnsureSchema(model.Schema, SpoSchemaMode.RequireCurrent);
        connection.EnsureSchema(model.Schema, SpoSchemaMode.Migrate);
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CheckOnly);
        Assert.Equal(state.Rows.Count, connection.ReadMigrationState(model.Schema).Rows.Count);
    }

    [ConformanceFact]
    public void AMigratorThatCannotGetTheLockFailsWithTheLockCodeAndTheNextOneGoesThrough()
    {
        using var db = fixture.CreateDatabase();
        var model = new SpoModelBuilder().AddModule<MgModule>().Build(db.CreateProvider());
        var history = model.Schema.History!;
        using (var holder = new SqlConnection(db.ConnectionString))
        {
            holder.Open();
            using var transaction = holder.BeginTransaction();
            using (var take = holder.CreateCommand())
            {
                take.Transaction = transaction;
                take.CommandText = "EXEC sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0";
                take.Parameters.AddWithValue("@resource", SqlServerMigrationRunner.LockName(new SqlServerDialect(db.Schema), history.TableName));
                take.ExecuteNonQuery();
            }

            using var waiting = Open(db);
            var ex = Assert.Throws<SpoMigrationRunException>(() => waiting.EnsureSchema(model.Schema, SpoSchemaMode.Migrate));
            Assert.Equal(SpoMigrationRunKind.LockNotAcquired, ex.Kind);
            Assert.False(TableExists(db, "MgItem"));
        }

        using var next = Open(db);
        next.EnsureSchema(model.Schema, SpoSchemaMode.Migrate);
        Assert.True(TableExists(db, "MgItem"));
    }
}
