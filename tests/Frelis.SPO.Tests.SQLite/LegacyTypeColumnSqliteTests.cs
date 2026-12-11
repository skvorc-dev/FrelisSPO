using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoLegacyTypeColumn("Kind\"; DROP TABLE x; --", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c04")]
public partial class LtHostileColumn : SPOLiteObject<Guid>;

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes' OR 1=1", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c05")]
public partial class LtHostileTable : SPOLiteObject<Guid>;

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id;", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c06")]
public partial class LtHostileId : SPOLiteObject<Guid>;

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c07")]
public partial class LtNoNameColumn : SPOLiteObject<Guid>;

public sealed class LtHostileColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtHostileColumn.SpoMetadata];
}

public sealed class LtHostileTableModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtHostileTable.SpoMetadata];
}

public sealed class LtHostileIdModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtHostileId.SpoMetadata];
}

public sealed class LtNoNameColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtNoNameColumn.SpoMetadata];
}

/// <summary>The existing type column on SQLite (card P1.F20.7): hostile names and the golden SQL.</summary>
public sealed class LegacyTypeColumnSqliteTests
{
    [Fact]
    public void TheSchemaAndStatementsMatchTheGoldenFiles()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<LtModule>().UseTrace(trace).Build(database.CreateProvider());
        var dialect = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
        GoldenSql.VerifyText("legacy-type-schema", string.Join(";\n", model.Schema.Tables.SelectMany(t => new[] { dialect.RenderCreateTable(t) }.Concat(dialect.RenderCreateIndexes(t)))),
            testFile: GoldenFolder());
        database.CreateStamped(model);
        database.Execute("CREATE TABLE \"AppTypes\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL)");
        using var space = database.OpenObjectSpace(model);
        space.CreateObject<LtVehicle>().Code = "v";
        trace.Clear();
        space.CommitChanges();

        space.Query<LtAsset>().ToList();
        space.Query<LtVehicle>().ToList();
        space.Query<LtAsset>().Where(static a => a is LtBuilding).ToList();
        space.Query<LtAsset>().Where(static a => !(a is LtVehicle)).ToList();

        GoldenSql.VerifyText("legacy-type-statements",
            string.Join("\n", trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql)), testFile: GoldenFolder());
    }

    [Fact]
    public void OneActivationReadsATypeTableSharedByTwoHierarchiesOnce()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<LtModule>().AddModule<LtOtherModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly).UseTrace(trace).Build(database.CreateProvider());
        database.CreateStamped(model);
        database.Execute("""CREATE TABLE "AppTypes" ("Id" INTEGER PRIMARY KEY, "Name" TEXT NOT NULL)""");
        database.Execute($"""
            INSERT INTO "AppTypes" ("Id", "Name")
            VALUES (1, '{typeof(LtAsset).FullName}'), (2, 'Machine.Vehicle'),
                   (3, '{typeof(LtBuilding).FullName}'), (4, '{typeof(LtOther).FullName}')
            """);
        trace.Clear();

        using var first = database.OpenObjectSpace(model);
        using var second = database.OpenObjectSpace(model);

        Assert.Single(trace.Entries, static entry => entry.Id == SpoTraceEvent.CommandStart
            && entry.Command!.Sql.StartsWith("SELECT", StringComparison.Ordinal)
            && entry.Command.Sql.Contains("AppTypes", StringComparison.Ordinal));
    }

    private static string GoldenFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Golden", "x.cs");

    [Fact]
    public void AViewFindsTheTypeIdsByNameAndMatchesTheGoldenFile()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<LtViewModule>().Build(database.CreateProvider());

        GoldenSql.VerifyText("legacy-type-views", string.Join(";\n", model.Schema.Views.OrderBy(static v => v.Name, StringComparer.Ordinal).Select(static v => v.Select)),
            testFile: GoldenFolder());
    }

    // A type table whose name column ignores case: the view finds the ids by the exact name, as the activation does, never another
    // class's row whose name differs only in case.
    [Fact]
    public void AViewFindsTheTypeIdsByTheExactNameOnACaseInsensitiveNameColumn()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<LtViewModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(database.CreateProvider());
        database.CreateStamped(model);
        database.Execute("""CREATE TABLE "AppTypes" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Name" TEXT COLLATE NOCASE NOT NULL)""");
        database.Execute("""INSERT INTO "AppTypes" ("Id", "Name") VALUES (2, 'Machine.Vehicle'), (4, 'machine.vehicle')""");
        foreach (var view in model.Schema.Views)
            database.Execute($"CREATE VIEW \"{view.Name}\" AS {view.Select}");
        using (var space = database.OpenObjectSpace(model))
        {
            space.CreateObject<LtVehicle>().Code = "v";
            space.CreateObject<LtAsset>().Code = "x";
            space.CommitChanges();
        }
        database.Execute("""UPDATE "LtAsset" SET "Kind" = 4 WHERE "Code" = 'x'""");

        using var reader = database.OpenObjectSpace(model);
        Assert.Equal("v", Assert.Single(reader.Query<LtVehicle>().ToList()).Code);
        Assert.Equal("v", Assert.Single(reader.Query<LtVehicleView>().ToList()).Code);
    }

    // Card P1.CR.6: a type name is metadata, written into the view as the dialect's escaped literal; a quote in it stays text.
    [Fact]
    public void AQuoteInATypeNameStaysTextInTheView()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<LtQuotedModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(database.CreateProvider());
        database.CreateStamped(model);
        database.Execute("""CREATE TABLE "AppTypes" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL)""");
        var view = Assert.Single(model.Schema.Views);
        database.Execute($"CREATE VIEW \"{view.Name}\" AS {view.Select}");
        Assert.Contains("'O''Brien'') OR 1=1; DROP TABLE \"LtQuoted\"; --'", Assert.Single(model.Schema.Views).Select, StringComparison.Ordinal);

        using (var space = database.OpenObjectSpace(model))
        {
            space.CreateObject<LtQuoted>().Code = "root";
            space.CreateObject<LtQuotedChild>().Code = "child";
            space.CommitChanges();
        }

        using var reader = database.OpenObjectSpace(model);
        Assert.Equal("child", Assert.Single(reader.Query<LtQuotedView>().ToList()).Code);
        Assert.Equal(2L, Convert.ToInt64(database.Scalar("SELECT count(*) FROM \"LtQuoted\""), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, Convert.ToInt64(database.Scalar("SELECT count(*) FROM \"AppTypes\" WHERE \"Name\" = 'O''Brien'') OR 1=1; DROP TABLE \"LtQuoted\"; --'"),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void HostileAndMissingNamesAreRefusedWhenTheModelIsBuilt()
    {
        Refused(new SpoModelBuilder().AddModule<LtHostileColumnModule>());
        Refused(new SpoModelBuilder().AddModule<LtHostileTableModule>());
        Refused(new SpoModelBuilder().AddModule<LtHostileIdModule>());
        Refused(new SpoModelBuilder().AddModule<LtNoNameColumnModule>());

        static void Refused(SpoModelBuilder builder) => Assert.Equal("SPO1003", Assert.Throws<SpoModelException>(() => builder.Build(new SqliteProvider())).Code);
    }
}

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c0c")]
public partial class LtOther : SPOLiteObject<Guid>;

public sealed class LtOtherModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtOther.SpoMetadata];
}

[SpoLegacyTypeColumn("Kind", TypeTable = "AppTypes", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c12")]
public partial class LtQuoted : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
}

[SpoTypeName("O'Brien') OR 1=1; DROP TABLE \"LtQuoted\"; --")]
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c13")]
public partial class LtQuotedChild : LtQuoted;

[SpoView("7c2d9a40-1e5b-4f86-9a13-6b0d4e8f2c14")]
public partial class LtQuotedView : SPOBaseView<Guid>, ISpoView<LtQuotedView>
{
    public partial string Code { get; init; }

    public static IQueryable<LtQuotedView> Define(ISpoViewSource s) => s.Query<LtQuotedChild>().Select(c => new LtQuotedView { Id = c.Id, Code = c.Code });
}

public sealed class LtQuotedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtQuoted.SpoMetadata, LtQuotedChild.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [LtQuotedView.SpoMetadata];
}
