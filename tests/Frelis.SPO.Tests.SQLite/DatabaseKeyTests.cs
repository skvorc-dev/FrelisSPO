using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c11", Table = "x\" (\"y\"); DROP TABLE z;--")]
public partial class DkHostileTable : SPOLiteObject<long>;

[SpoDatabaseKey]
[SpoBaseObject(IdColumn = "id\" INTEGER); DROP TABLE z;--")]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c12")]
public partial class DkHostileKey : SPOObject<int>;

public sealed class DkHostileTableModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkHostileTable.SpoMetadata];
}

public sealed class DkHostileKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkHostileKey.SpoMetadata];
}

/// <summary>
/// Keys the database generates (card P1.F20.1, D-135) beyond the schema: the refusals at activation, hostile names, the snapshot, the
/// baseline of an adopted database and the changes the migration scaffolder cannot express.
/// </summary>
public sealed class DatabaseKeyModelTests
{
    private static SpoModelBuilder Shop() => new SpoModelBuilder().AddModule<DkShopModule>();

    private static StreamSnapshot Snapshot<TModule>() where TModule : ISpoModule, new()
    {
        var provider = new SqliteProvider();
        var compiled = CompiledModel.Build(new TModule().Entities.ToArray(), provider, new HashSet<SpoCapability>());
        return StreamSnapshotBuilder.Build("app", compiled, SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions());
    }

    [Fact]
    public void TenantModeIsRefusedAtActivationBecauseTheKeyWouldNotBeTheRowId()
    {
        var error = Assert.Throws<SpoModelException>(() => Shop().UseTenantMode().Build(new SqliteProvider()));

        Assert.Equal("SPO1492", error.Code);
        Assert.Contains("DkOrder", error.Message, StringComparison.Ordinal);
        Assert.Contains("SQLite", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProviderThatCannotGenerateKeysIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => Shop().Build(new NoKeyProvider(new SqliteProvider())));

        Assert.Equal("SPO1491", error.Code);
        Assert.Contains("DkOrder", error.Message, StringComparison.Ordinal);
        // A model without a generated key activates there as before.
        new SpoModelBuilder().AddModule<DkAssignedEntryModule>().Build(new NoKeyProvider(new SqliteProvider()));
    }

    [Theory]
    [InlineData("de", "erzeugten Schlüssel")]
    [InlineData("es", "genera la base de datos")]
    [InlineData("hr", "generira baza podataka")]
    public void TheActivationMessagesAreTranslated(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(text, Assert.Throws<SpoModelException>(() => Shop().UseTenantMode().Build(new SqliteProvider())).Message, StringComparison.Ordinal);
            Assert.Contains(text, Assert.Throws<SpoModelException>(() => Shop().Build(new NoKeyProvider(new SqliteProvider()))).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void ARowIdHandedOutAgainWhileItsOldObjectIsTrackedFailsTheCommitAndWritesNothing()
    {
        using var database = new SqliteFixture().CreateDatabase();
        database.Execute("CREATE TABLE \"DkEntry\" (\"Id\" INTEGER PRIMARY KEY, \"Name\" TEXT NOT NULL)");
        database.Execute("INSERT INTO \"DkEntry\" (\"Id\", \"Name\") VALUES (5, 'old')");
        var model = new SpoModelBuilder().AddModule<DkEntryModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(database.CreateProvider());
        using var space = database.OpenObjectSpace(model);
        var old = space.GetObjectByKey<DkEntry>(5L)!;
        // Without AUTOINCREMENT the largest number is handed out again once its row is gone.
        database.Execute("DELETE FROM \"DkEntry\"");
        database.Execute("INSERT INTO \"DkEntry\" (\"Id\", \"Name\") VALUES (4, 'other')");
        var entry = space.CreateObject<DkEntry>();
        entry.Name = "new";

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());

        Assert.Equal("SPO1499", error.Code);
        Assert.Equal(0L, entry.Id);
        Assert.Equal("old", old.Name);
        Assert.Equal(1L, Convert.ToInt64(database.Scalar("SELECT count(*) FROM \"DkEntry\""), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("en", "SPO1495", "generates the Id")]
    [InlineData("de", "SPO1495", "erzeugt die Id")]
    [InlineData("es", "SPO1495", "genera el Id")]
    [InlineData("hr", "SPO1495", "generira Id")]
    public void TheRefusalIsTranslated(string culture, string code, string text)
    {
        using var database = new SqliteFixture().CreateDatabase();
        using var space = database.OpenObjectSpace(new SpoModelBuilder().AddModule<DkEntryModule>().Build(database.CreateProvider()));
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<DkEntry>(1L));
            Assert.Equal(code, error.Code);
            Assert.Contains(text, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    // The statements of a commit that inserts a parent and three children, and of one with a cycle of two (card P1.F20.2b).
    [Fact]
    public void TheStatementsOfReferencesToNewObjectsMatchTheGoldenFile()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        using var space = database.OpenObjectSpace(new SpoModelBuilder().AddModule<DkReferenceModule>().UseTrace(trace).Build(database.CreateProvider()));
        var lines = new[] { space.CreateObject<DkLine>(), space.CreateObject<DkLine>(), space.CreateObject<DkLine>() };
        var order = space.CreateObject<DkOrder>();
        foreach (var line in lines)
            line.Order = order;
        trace.Clear();
        space.CommitChanges();
        var statements = Statements(trace);
        var (a, b) = (space.CreateObject<DkRing>(), space.CreateObject<DkRing>());
        (a.Next, b.Next) = (b, a);
        trace.Clear();
        space.CommitChanges();

        GoldenSql.VerifyText("database-key-reference-commit", statements + "\n--\n" + Statements(trace), testFile: GoldenFolder());

        static string Statements(RecordingTrace trace) =>
            string.Join("\n", trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql));
    }

    private static string GoldenFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Golden", "x.cs");

    [Fact]
    public void AHostileTableOrKeyColumnNameOfAGeneratedKeyClassIsRefusedBeforeAnySql()
    {
        Assert.Equal("SPO1003", Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DkHostileTableModule>().Build(new SqliteProvider())).Code);
        Assert.Equal("SPO1003", Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DkHostileKeyModule>().Build(new SqliteProvider())).Code);
    }

    [Fact]
    public void TheSnapshotRecordsAGeneratedKeyAndReadsItBack()
    {
        var snapshot = Snapshot<DkShopModule>();
        var json = StreamSnapshotCodec.Write(snapshot);
        var read = StreamSnapshotCodec.Read(json);

        string[] expected = ["DkLine", "DkOrder", "DkParty"];
        Assert.Equal(expected, read.Entities.Where(e => e.KeyGenerated).Select(e => e.Table).Order(StringComparer.Ordinal));
        Assert.Equal(StreamSnapshotCodec.Hash(snapshot), StreamSnapshotCodec.Hash(read));
        var text = Encoding.UTF8.GetString(json);
        Assert.Equal(3, text.Split("\"keyGenerated\":true").Length - 1);
        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(text.Replace("\"keyGenerated\":true", "\"keyGenerated\":false", StringComparison.Ordinal))));
    }

    [Fact]
    public void TheSnapshotOfAModelWithoutAGeneratedKeyDoesNotMentionOne() =>
        Assert.DoesNotContain("keyGenerated", Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Snapshot<DkAssignedEntryModule>())), StringComparison.Ordinal);

    [Fact]
    public void ABaselineWithAGeneratedKeyIsCheckedAsGenerated()
    {
        var json = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Snapshot<DkShopModule>()));

        var (tables, _) = BaselineSchema.Read(json, null);

        var generated = tables.SelectMany(t => t.Columns.Where(c => c.IsGenerated).Select(c => t.Name + "." + c.Name)).Order(StringComparer.Ordinal);
        string[] expected = ["DkLine.Id", "DkOrder.Id", "DkParty.Id"];
        Assert.Equal(expected, generated);
    }

    [Fact]
    public void ANewTableWithAGeneratedKeyAndASwitchEitherWayAreRefusedByTheScaffolder()
    {
        var empty = new StreamSnapshot("app", []);
        var assigned = Snapshot<DkAssignedEntryModule>();
        // The same entity, with the key generated: what adding the attribute to the class gives.
        var entry = assigned.Entities.Single();
        var generated = new StreamSnapshot(assigned.Stream,
            [new EntitySnapshot(entry.Id, entry.Table, entry.PrimaryKey, entry.Fields, entry.ForeignKeys, entry.UniqueKeys) { KeyGenerated = true }]);
        var definition = new SpoModelBuilder().AddModule<DkAssignedEntryModule>().Define();
        var provider = new SqliteProvider();
        var schema = definition.Bind(provider).Schema;

        foreach (var (previous, next) in new[] { (empty, generated), (assigned, generated), (generated, assigned) })
        {
            var diff = new MigrationDiff(definition, schema, previous, next, provider.Name, provider.MaxIdentifierLength);
            diff.Run();
            Assert.Equal(SpoScaffoldRefusalKind.KeyChange, Assert.Single(diff.Refused).Kind);
        }
    }

    // SQLite without the mark that it can generate keys: what a provider that cannot looks like to the model.
    private sealed class NoKeyProvider(ISpoProvider inner) : ISpoProvider
    {
        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public ISpoConnection Open(string connectionString) => inner.Open(connectionString);
    }
}
