using System.Globalization;
using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A hierarchy whose type is an existing integer column that refers to an existing type table.</summary>
[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c01")]
public partial class LtAsset : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
}

[SpoTypeName("Machine.Vehicle")]
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c02")]
public partial class LtVehicle : LtAsset
{
    [SpoField(2)] public int? Wheels { get => field; set => SetPropertyValue(nameof(Wheels), ref field, value); }
}

[SpoMapInheritance(SpoInheritance.OwnTable)]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c03")]
public partial class LtBuilding : LtAsset
{
    [SpoField(3)] public int? Floors { get => field; set => SetPropertyValue(nameof(Floors), ref field, value); }
}

public sealed class LtModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtAsset.SpoMetadata, LtVehicle.SpoMetadata, LtBuilding.SpoMetadata];
}

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c08")]
public partial class LtTwiceRoot : SPOLiteObject<Guid>;

[SpoTypeName("Same")]
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c09")]
public partial class LtTwiceFirst : LtTwiceRoot;

[SpoTypeName("Same")]
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c0a")]
public partial class LtTwiceSecond : LtTwiceRoot;

public sealed class LtTwiceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtTwiceRoot.SpoMetadata, LtTwiceFirst.SpoMetadata, LtTwiceSecond.SpoMetadata];
}

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c0b"), SpoDataSubject]
public partial class LtSubject : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class LtSubjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtSubject.SpoMetadata];
}

/// <summary>A view over a derived class of a hierarchy with an existing type column (card P1.CR.6).</summary>
[SpoView("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c10")]
public partial class LtVehicleView : SPOBaseView<Guid>, ISpoView<LtVehicleView>
{
    public partial string Code { get; init; }

    public static IQueryable<LtVehicleView> Define(ISpoViewSource s) => s.Query<LtVehicle>().Select(v => new LtVehicleView { Id = v.Id, Code = v.Code });
}

/// <summary>A view that keeps the root class's rows, a NULL type included, and drops one derived class.</summary>
[SpoView("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c11")]
public partial class LtNotVehicleView : SPOBaseView<Guid>, ISpoView<LtNotVehicleView>
{
    public partial string Code { get; init; }

    public static IQueryable<LtNotVehicleView> Define(ISpoViewSource s) =>
        s.Query<LtAsset>().Where(a => !(a is LtVehicle)).Select(a => new LtNotVehicleView { Id = a.Id, Code = a.Code });
}

public sealed class LtViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new LtModule().Entities;

    public IEnumerable<ViewMetadata> Views => [LtVehicleView.SpoMetadata, LtNotVehicleView.SpoMetadata];
}

/// <summary>The existing type column of a hierarchy (<c>[SpoLegacyTypeColumn]</c>, card P1.F20.7, D-118 (1)).</summary>
public abstract class LegacyTypeColumnTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture providers = fixture;
    private static readonly string Root = typeof(LtAsset).FullName!;
    private static readonly string Building = typeof(LtBuilding).FullName!;

    /// <summary>The definition of an integer id column that the database fills and that is the primary key.</summary>
    protected abstract string GeneratedIdColumn { get; }

    private static SpoModel Model(ProviderDatabase database, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<LtModule>().UseSchemaMode(mode).Build(database.CreateProvider());

    // The older application's database: the root's tables and its own type table with the rows it has.
    private void Rows(ProviderDatabase database, params (int Id, string Name)[] rows)
    {
        database.CreateStamped(Model(database));
        database.Execute($"CREATE TABLE \"AppTypes\" (\"Id\" {GeneratedIdColumn}, \"Name\" TEXT NOT NULL, \"Assembly\" TEXT)");
        foreach (var (id, name) in rows)
            Add(database, id, name);
    }

    private static void Add(ProviderDatabase database, int id, string name) =>
        database.Execute($"INSERT INTO \"AppTypes\" (\"Id\", \"Name\") VALUES ({id}, '{name}')");

    private static long Number(ProviderDatabase database, string sql) => Convert.ToInt64(database.Scalar(sql), CultureInfo.InvariantCulture);

    private static long IdOf(ProviderDatabase database, string name) => Number(database, $"SELECT \"Id\" FROM \"AppTypes\" WHERE \"Name\" = '{name}'");

    private static long KindOf(ProviderDatabase database, string code) => Number(database, $"SELECT \"Kind\" FROM \"LtAsset\" WHERE \"Code\" = '{code}'");

    private static void Seed(ISpoObjectSpace space)
    {
        space.CreateObject<LtAsset>().Code = "a";
        space.CreateObject<LtVehicle>().Code = "v";
        space.CreateObject<LtBuilding>().Code = "b";
        space.CommitChanges();
    }
    [ConformanceFact]
    public void ExistingIdsAreUsedMissingRowsComeFromTheGeneratorAndWritesCarryThem()
    {
        var database = Db;
        Rows(database, (40, Building), (7, "Another.Application.Thing"));
        var model = Model(database);
        using (var space = database.OpenObjectSpace(model))
            Seed(space);

        Assert.Equal(4L, Number(database, "SELECT count(*) FROM \"AppTypes\""));
        Assert.Equal(40L, KindOf(database, "b"));
        Assert.Equal(IdOf(database, Root), KindOf(database, "a"));
        Assert.Equal(IdOf(database, "Machine.Vehicle"), KindOf(database, "v"));
        Assert.True(IdOf(database, "Machine.Vehicle") > 40);
        Assert.DoesNotContain("spo_type", database.ColumnNames("LtAsset"));

        using var reader = database.OpenObjectSpace(model);
        var all = reader.Query<LtAsset>().OrderBy(static a => a.Code).ToList();
        Assert.Equal([typeof(LtAsset), typeof(LtBuilding), typeof(LtVehicle)], all.Select(static a => a.GetType()));
        Assert.Equal("v", Assert.Single(reader.Query<LtVehicle>().ToList()).Code);
        Assert.Equal("b", Assert.Single(reader.Query<LtAsset>().Where(static a => a is LtBuilding).ToList()).Code);
        Assert.IsType<LtVehicle>(reader.GetObjectByKey<LtAsset>(all[2].Id));
    }

    // PostgreSQL: an identity or sequence does not move when ids are written by hand, so its next value would be 1, an id already there.
    [ConformanceFact]
    public void AddedRowsGetIdsAboveTheIdsWrittenByHand()
    {
        var database = Db;
        Rows(database, (1, "Another.Application.Thing"), (2, Building), (3, "Yet.Another.Thing"));
        using (var space = database.OpenObjectSpace(Model(database)))
            Seed(space);

        Assert.Equal(5L, Number(database, "SELECT count(*) FROM \"AppTypes\""));
        Assert.Equal(5L, Number(database, "SELECT count(DISTINCT \"Id\") FROM \"AppTypes\""));
        Assert.True(IdOf(database, Root) > 3);
        Assert.True(IdOf(database, "Machine.Vehicle") > 3);
        Assert.Equal(2L, KindOf(database, "b"));
    }

    [ConformanceFact]
    public void ANullTypeIsTheRootClassAndAnUnmappedIdIsTheTypedError()
    {
        var database = Db;
        Rows(database, (7, "Another.Application.Thing"));
        var model = Model(database);
        using (var space = database.OpenObjectSpace(model))
            Seed(space);
        database.Execute("UPDATE \"LtAsset\" SET \"Kind\" = NULL WHERE \"Code\" = 'a'");

        using (var space = database.OpenObjectSpace(model))
        {
            Assert.IsType<LtAsset>(space.Query<LtAsset>().Single(static a => a.Code == "a"));
            Assert.Equal(["a", "b"], space.Query<LtAsset>().Where(static a => !(a is LtVehicle)).OrderBy(static a => a.Code).ToList().Select(static a => a.Code));
        }

        database.Execute("UPDATE \"LtAsset\" SET \"Kind\" = 7 WHERE \"Code\" = 'a'");
        using var reader = database.OpenObjectSpace(model);
        var error = Assert.Throws<SpoObjectSpaceException>(() => reader.Query<LtAsset>().ToList());
        Assert.Equal("SPO1188", error.Code);
    }

    [ConformanceFact]
    public void OneCompiledModelReadsAndWritesTheIdsOfEachDatabase()
    {
        var first = Db;
        using var second = providers.CreateSecondDatabase(Db);
        Rows(first, (1, Root), (2, "Machine.Vehicle"), (3, Building));
        Rows(second, (3, Root), (1, "Machine.Vehicle"), (9, "Machine.Vehicle"), (2, Building));
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().AddModule<LtModule>().UseTrace(trace).UseSchemaMode(SpoSchemaMode.CheckOnly).Define();
        var one = first.CreateProvider();
        var two = second.CreateProvider();
        using var factory = SpoDataLayers.Create(layers => layers
            .Default(definition, one, one.HasConnectionSource ? null : first.ConnectionString)
            .Add("second", definition, two, two.HasConnectionSource ? null : second.ConnectionString));

        using var a = factory.CreateObjectSpace();
        using var b = factory.CreateObjectSpace("second");
        Seed(a);
        Seed(b);

        Assert.Equal((2L, 1L), (KindOf(first, "v"), KindOf(second, "v")));
        second.Execute("""UPDATE "LtAsset" SET "Kind" = 9 WHERE "Code" = 'v'""");
        trace.Clear();

        Assert.Equal("v", Assert.Single(a.Query<LtVehicle>().ToList()).Code);
        Assert.Equal("v", Assert.Single(b.Query<LtVehicle>().ToList()).Code);
        var statements = trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql).ToArray();
        Assert.Equal(2, statements.Length);
        Assert.Equal(statements[0], statements[1]);
    }

    [ConformanceFact]
    public void CheckOnlyRefusesAnIdReusedByTwoTypes()
    {
        var database = Db;
        database.CreateStamped(Model(database));
        database.Execute("""CREATE TABLE "AppTypes" ("Id" integer, "Name" text NOT NULL)""");
        Add(database, 1, Root);
        Add(database, 1, "Machine.Vehicle");
        Add(database, 2, Building);

        var error = Assert.Throws<SpoSchemaMismatchException>(() => database.OpenObjectSpace(Model(database, SpoSchemaMode.CheckOnly)));
        Assert.All(error.Differences, difference => Assert.Equal(SpoSchemaMismatchKind.TypeRowDiffers, difference.Kind));
    }

    [ConformanceFact]
    public void CheckOnlyReportsAMissingTypeRowAndMigrateAddsItAndLeavesTheOthers()
    {
        var database = Db;
        Rows(database, (7, "Another.Application.Thing"));
        database.ApplyMigrations(Model(database));
        database.Execute($"DELETE FROM \"AppTypes\" WHERE \"Name\" = '{Building}'");

        var error = Assert.Throws<SpoSchemaMismatchException>(() => database.OpenObjectSpace(Model(database, SpoSchemaMode.CheckOnly)).Dispose());
        var difference = Assert.Single(error.Differences);
        Assert.Equal((SpoSchemaMismatchKind.TypeRowMissing, "AppTypes"), (difference.Kind, difference.Table));

        database.ApplyMigrations(Model(database));

        database.OpenObjectSpace(Model(database, SpoSchemaMode.CheckOnly)).Dispose();
        Assert.Equal(1L, Number(database, "SELECT count(*) FROM \"AppTypes\" WHERE \"Id\" = 7 AND \"Name\" = 'Another.Application.Thing'"));
    }

    [ConformanceTheory]
    [InlineData("\"Id\" INTEGER, \"Name\" TEXT NOT NULL")]
    [InlineData("\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL")]
    public void ATypeTableWithoutAGeneratorIsTheTypedErrorAndNothingIsInserted(string columns)
    {
        var database = Db;
        database.CreateStamped(Model(database));
        database.Execute($"CREATE TABLE \"AppTypes\" ({columns})");

        var error = Assert.Throws<SpoModelException>(() => database.OpenObjectSpace(Model(database)).Dispose());

        Assert.Equal("SPO1508", error.Code);
        Assert.Contains("AppTypes", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, Number(database, "SELECT count(*) FROM \"AppTypes\""));
    }

    [ConformanceFact]
    public void ARenamedClassKeepsTheIdOfItsTypeName()
    {
        // The row was written for the class when it had another name; [SpoTypeName] keeps it.
        Rows(Db, (5, "Machine.Vehicle"));
        var model = Model(Db);
        using (var space = Db.OpenObjectSpace(model))
            Seed(space);

        Assert.Equal(5L, KindOf(Db, "v"));
        Assert.Equal(1L, Number(Db, "SELECT count(*) FROM \"AppTypes\" WHERE \"Name\" = 'Machine.Vehicle'"));
    }

    [ConformanceFact]
    public async Task NewTypeRowsTakeGeneratorIdsWhileTheOlderApplicationInsertsItsOwn()
    {
        Rows(Db);
        using var started = new ManualResetEventSlim();
        var older = Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                Db.Execute($"INSERT INTO \"AppTypes\" (\"Name\") VALUES ('Older.{i}')");
                started.Set();
            }
        });
        started.Wait();
        using (var space = Db.OpenObjectSpace(Model(Db)))
            Seed(space);
        await older;

        Assert.Equal(43L, Number(Db, "SELECT count(*) FROM \"AppTypes\""));
        Assert.Equal(43L, Number(Db, "SELECT count(DISTINCT \"Id\") FROM \"AppTypes\""));
        Assert.Equal(IdOf(Db, "Machine.Vehicle"), KindOf(Db, "v"));
        Assert.Equal(IdOf(Db, Building), KindOf(Db, "b"));
        Assert.Equal(IdOf(Db, Root), KindOf(Db, "a"));
    }

    [ConformanceFact]
    public void BulkStatementsOnAClassTouchOnlyItsRows()
    {
        Rows(Db);
        var model = Model(Db);
        using var space = Db.OpenObjectSpace(model);
        Seed(space);

        Assert.Equal(1, space.Query<LtAsset>().Where(static a => a is LtVehicle).ExecuteUpdate(s => s.Set(a => a.Code, "w")));
        Assert.Equal(IdOf(Db, "Machine.Vehicle"), KindOf(Db, "w"));
        Assert.Equal(1, space.Query<LtVehicle>().ExecuteDelete());
        Assert.Equal(2L, Number(Db, "SELECT count(*) FROM \"LtAsset\""));
    }

    [ConformanceFact]
    public void TheScaffoldedMigrationHasTheTypeColumnAndNeverTouchesTheTypeTable()
    {
        SpoMigrationScaffoldResult Scaffold(string? previous, long version) => SpoMigrationScaffolder.Scaffold(
            new SpoModelBuilder().AddModule<LtModule>().Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });

        var first = Scaffold(null, 1);
        Assert.Empty(first.Refused);
        Assert.Contains("Kind", first.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("spo_type", first.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("AppTypes", first.Script, StringComparison.Ordinal);
        Assert.Empty(Scaffold(first.Snapshot, 2).Changes);

        // The root's table as the older application has it before its first derived class: without the type column.
        var snapshot = JsonNode.Parse(first.Snapshot)!;
        var removed = 0;
        foreach (var entity in snapshot["entities"]!.AsArray())
        {
            var fields = entity!["fields"]!.AsArray();
            foreach (var field in fields.Where(static f => (string)f!["column"]! == "Kind").ToList())
            {
                fields.Remove(field);
                removed++;
            }
        }
        Assert.Equal(1, removed);

        var added = Scaffold(snapshot.ToJsonString(), 2);

        Assert.Empty(added.Refused);
        var change = Assert.Single(added.Changes);
        Assert.Equal((SpoMigrationOperationKind.AddColumn, "LtAsset", "Kind", false), (change.Operation, change.Table, change.Name, change.LosesData));
        Assert.DoesNotContain("NOT NULL", added.Script, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ADataSubjectWithAnExistingTypeColumnIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LtSubjectModule>().Build(NewProvider()));

        Assert.Equal("SPO1509", error.Code);
        Assert.Contains(nameof(LtSubject), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TwoClassesWithOneTypeNameAreRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LtTwiceModule>().Build(NewProvider()));

        Assert.Equal("SPO1509", error.Code);
    }

    // Card P1.CR.6: the view's SELECT is rendered when the model is built, before any database's ids are read; it names the classes instead.
    [ConformanceFact]
    public void AViewOverAClassOfTheHierarchyIsBuiltAndReadsItsRowsByTypeName()
    {
        var database = Db;
        var model = new SpoModelBuilder().AddModule<LtViewModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(database.CreateProvider());
        // The type table first, then the views as the model renders them: a database may refuse a view over a table that is not there.
        Rows(database, (40, Building));
        foreach (var view in model.Schema.Views)
            database.Execute($"CREATE VIEW \"{view.Name}\" AS {view.Select}");
        using (var space = database.OpenObjectSpace(model))
            Seed(space);
        database.Execute("UPDATE \"LtAsset\" SET \"Kind\" = NULL WHERE \"Code\" = 'a'");

        using var reader = database.OpenObjectSpace(model);
        Assert.Equal("v", Assert.Single(reader.Query<LtVehicleView>().ToList()).Code);
        Assert.Equal(["a", "b"], reader.Query<LtNotVehicleView>().ToList().Select(static v => v.Code).Order(StringComparer.Ordinal));
    }

    // Card P1.CR.6: rows a CreateOrCheck added inside the application's transaction are gone after its rollback; the ids the model kept from
    // them are not compared with the next read, which would refuse the rows the next activation adds.
    [ConformanceFact]
    public void TypeIdsAddedInARolledBackApplicationTransactionAreReadAgain()
    {
        var database = Db;
        Rows(database);
        var model = Model(database);
        using (var app = database.OpenApplicationConnection())
        {
            app.Begin();
            using (var space = app.OpenObjectSpace(model, inTransaction: true, schemaMode: SpoSchemaMode.CreateOrCheck))
                Assert.Empty(space.Query<LtVehicle>().ToList());
            // A second activation in the same transaction sees the added rows and adds none: their ids stay provisional.
            using (var space = app.OpenObjectSpace(model, inTransaction: true, schemaMode: SpoSchemaMode.CreateOrCheck))
                Assert.Empty(space.Query<LtVehicle>().ToList());
            app.Rollback();
        }
        Assert.Equal(0L, Number(database, "SELECT count(*) FROM \"AppTypes\""));
        // The older application takes the ids the rolled-back rows had.
        foreach (var name in new[] { "Older.One", "Older.Two", "Older.Three" })
            database.Execute($"INSERT INTO \"AppTypes\" (\"Name\") VALUES ('{name}')");

        using (var space = database.OpenObjectSpace(model))
            Seed(space);

        Assert.Equal(6L, Number(database, "SELECT count(*) FROM \"AppTypes\""));
        Assert.Equal(IdOf(database, Root), KindOf(database, "a"));
        Assert.Equal(IdOf(database, "Machine.Vehicle"), KindOf(database, "v"));
        Assert.Equal(IdOf(database, Building), KindOf(database, "b"));
        using var reader = database.OpenObjectSpace(model);
        Assert.Equal("v", Assert.Single(reader.Query<LtVehicle>().ToList()).Code);
    }
}
