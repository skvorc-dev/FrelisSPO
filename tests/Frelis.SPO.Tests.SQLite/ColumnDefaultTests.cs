using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite.Migrations;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

#pragma warning disable SPO0199 // The expressions are fixed test data.
[SpoEntity("ec2997ee-3a93-41e3-bf31-ec20208a1302")]
public sealed partial class DatabaseFilledDefaultItem : SPOLiteObject<int>
{
    private int amount;

    [SpoField(1), SpoDatabaseValue(SpoDatabaseValueOn.Insert), SpoColumnDefault(Sqlite = "20 + 22", PostgreSql = "42")]
    public int Amount => GetPropertyValue(nameof(Amount), ref amount);
}

[SpoEntity("ec2997ee-3a93-41e3-bf31-ec20208a1303")]
public sealed partial class ForeignDefaultItem : SPOLiteObject<int>
{
    [SpoField(1), SpoColumnDefault(PostgreSql = "5")]
    public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

[SpoEntity("ec2997ee-3a93-41e3-bf31-ec20208a1304")]
public sealed partial class InvalidDefaultItem : SPOLiteObject<int>
{
    [SpoField(1), SpoColumnDefault(Sqlite = "5; SELECT 1")]
    public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

#pragma warning restore SPO0199

public sealed class DatabaseFilledDefaultModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DatabaseFilledDefaultItem.SpoMetadata];
}

public sealed class ForeignDefaultModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ForeignDefaultItem.SpoMetadata];
}

public sealed class InvalidDefaultModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [InvalidDefaultItem.SpoMetadata];
}

public sealed class ColumnDefaultTests
{
    [Fact]
    public void CreatedDatabaseReadsBackTheDeclaredDefault()
    {
        using var db = new SqliteDatabase();
        var model = new SpoModelBuilder().AddModule<DatabaseFilledDefaultModule>().Build(db.CreateProvider());
        using var app = db.OpenObjectSpace(model);
        var item = app.CreateObject<DatabaseFilledDefaultItem>(17);
        app.CommitChanges();
        Assert.Equal(42, item.Amount);

        var trace = new RecordingTrace();
        var checking = new SpoModelBuilder().AddModule<DatabaseFilledDefaultModule>().UseTrace(trace)
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(db.CreateProvider());
        db.OpenObjectSpace(checking).Dispose();
        Assert.DoesNotContain(trace.Entries, static entry => entry.Id == SpoTraceEvent.ColumnDefaultDiffers);
    }

    [Fact]
    public void MissingProviderAndUnsafeExpressionsAreRefusedDuringActivation()
    {
        using var db = new SqliteDatabase();
        var absent = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<ForeignDefaultModule>().Build(db.CreateProvider()));
        Assert.Equal(SpoModelException.ColumnDefaultInvalid, absent.Code);
        Assert.Contains("SQLite", absent.Message, StringComparison.Ordinal);
        var invalid = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<InvalidDefaultModule>().Build(db.CreateProvider()));
        Assert.Equal(SpoModelException.ColumnDefaultInvalid, invalid.Code);
        Assert.DoesNotContain("SELECT", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingRowsKeepTheirValuesWhenADefaultChanges()
    {
        using var db = new SqliteDatabase();
        using var native = new SqliteConnection(db.ConnectionString);
        native.Open();
        db.Execute("""CREATE TABLE "Test" ("Id" INTEGER NOT NULL PRIMARY KEY); INSERT INTO "Test" ("Id") VALUES (1)""");
        var column = new SpoMigrationColumn("Score", SpoStorageType.Int32, false)
        {
            ColumnDefault = new SpoColumnDefaultExpressions("20 + 22", null, null),
        };
        var add = new SpoMigrationBuilder().AddColumn("Test", column);
        SqliteMigrationExecutor.ApplyInTransaction(native, add.Operations, null);
        Assert.Equal(42L, db.Scalar("""SELECT "Score" FROM "Test" WHERE "Id" = 1"""));
        Assert.Equal(1L, db.Scalar("""SELECT count(*) FROM "Test" """));

        var alter = new SpoMigrationBuilder().ChangeColumnDefault("Test", column with { ColumnDefault = new("43", null, null) });
        SqliteMigrationExecutor.ApplyInTransaction(native, alter.Operations, null);
        db.Execute("""INSERT INTO "Test" ("Id") VALUES (2)""");
        Assert.Equal(42L, db.Scalar("""SELECT "Score" FROM "Test" WHERE "Id" = 1"""));
        Assert.Equal(43L, db.Scalar("""SELECT "Score" FROM "Test" WHERE "Id" = 2"""));

        var remove = new SpoMigrationBuilder().ChangeColumnDefault("Test", column with { ColumnDefault = null });
        SqliteMigrationExecutor.ApplyInTransaction(native, remove.Operations, null);
        Assert.Equal(0L, db.Scalar("""SELECT count(*) FROM pragma_table_info('Test') WHERE name = 'Score' AND dflt_value IS NOT NULL"""));
        Assert.Equal(2L, db.Scalar("""SELECT count(*) FROM "Test" """));
    }
}
