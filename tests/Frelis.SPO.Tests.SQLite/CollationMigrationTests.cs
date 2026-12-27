using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Text;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Release 1 of <see cref="CoWord"/>: the same class without its <c>Note</c> (field 4), so release 2 adds a collated column.</summary>
public sealed class CoWordWithoutNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = CoWord.SpoMetadata;
            return [new EntityMetadata(m.Id, m.ClrName, m.Properties.Where(static p => p.Number != 4), m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
            {
                Associations = m.Associations,
                Indexes = m.Indexes,
            }];
        }
    }
}

/// <summary>Release 2 of <see cref="CoWord"/> with the <c>Word</c> collation changed from <c>hr-HR</c> to <c>unicode</c>.</summary>
public sealed class CoWordUnicodeWordModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = CoWord.SpoMetadata;
            return [new EntityMetadata(m.Id, m.ClrName, m.Properties.Select(static p => p.Number == 1 ? new PropertyMetadata(p.Number, p.ClrName, p.ClrType, p.IsNullable,
                p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, p.ColumnName) { Collation = SpoCollationAttribute.Unicode } : p),
                m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
            {
                Associations = m.Associations,
                Indexes = m.Indexes,
            }];
        }
    }
}

/// <summary>Collations carried by migrations on SQLite (D-154, card P1.F18.12 part 2): authoring, replay, Migrate, the version record, the scaffolder.</summary>
public sealed class CollationMigrationTests : IDisposable
{
    private readonly SqliteDatabase db = new();

    public void Dispose() => db.Dispose();

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoModelBuilder Builder<TModule>() where TModule : ISpoModule, new() => new SpoModelBuilder().AddModule<TModule>();

    private static SpoMigrationColumn Column(SchemaColumn c, bool withCollation = true) => new(c.Name, c.StorageType, c.IsNullable)
    {
        MaxLength = c.MaxLength,
        Collation = withCollation ? c.Collation : null,
        CollationIgnoresCase = withCollation && c.CollationIgnoresCase,
        Format = c.StorageType switch
        {
            SpoStorageType.Guid => c.GuidFormat.ToString(),
            SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
            SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
            SpoStorageType.Decimal => c.DecimalFormat.ToString(),
            _ => null,
        },
    };

    // The migration that creates the table of release 1 (or 2) exactly as the model has it, collations included unless told otherwise.
    private static Action<SpoMigrationBuilder> CreateTable<TModule>(bool withCollation = true) where TModule : ISpoModule, new() => m =>
    {
        var table = Builder<TModule>().Build(new SqliteProvider()).Schema.Tables.Single(t => t.Name == "CoWord");
        m.CreateTable(table.Name, table.Columns.Select(c => Column(c, withCollation)), table.PrimaryKey);
        foreach (var index in table.Indexes)
        {
            if (index.IsUnique)
                m.CreateUniqueIndex(table.Name, index.Name, index.Columns);
            else
                m.CreateIndex(table.Name, index.Name, index.Columns);
        }
    };

    private static SpoMigrationRegistration Registration(long version, string name, Action<SpoMigrationBuilder> up) => new("app", version, name, new Ops(up), null, false);

    private SpoModel Migrated<TModule>(params SpoMigrationRegistration[] migrations) where TModule : ISpoModule, new() =>
        Builder<TModule>().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(new SqliteProvider());

    private string? CreateStatement(string table) => db.Scalar($"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{table}'") as string;

    private Dictionary<string, string> Recorded() =>
        db.Rows($"SELECT name, version FROM \"{SqliteCollationVersions.TableName}\"").ToDictionary(r => (string)r[0]!, r => (string)r[1]!);

    private static string Version(string name, bool ignoreCase) => Frelis.SPO.Core.Text.TextCollation.TryResolve(name, ignoreCase, invariantGlobalization: false)!.Version;

    [Fact]
    public void AMigrationThatCreatesTheCollatedTableReplaysToTheModelAndOneWithoutTheCollationDoesNot()
    {
        // First the replay without the collations: it names the columns, and leaves the database empty for the next replay.
        var error = Assert.Throws<SpoSchemaMismatchException>(() =>
            SpoMigrationVerifier.ReplayMatchesModel(Migrated<CoWordModule>(Registration(1, "M1", CreateTable<CoWordModule>(withCollation: false))), db.ConnectionString));
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "CoWord", "Word"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "CoWord", "Code"), error.Differences);
        Assert.Empty(db.TableNames());

        SpoMigrationVerifier.ReplayMatchesModel(Migrated<CoWordModule>(Registration(1, "M1", CreateTable<CoWordModule>())), db.ConnectionString);
    }

    [Fact]
    public void AModelKeptByMigrationsActivatesWithACollation()
    {
        foreach (var mode in new[] { SpoSchemaMode.Migrate, SpoSchemaMode.RequireCurrent })
            Builder<CoWordModule>().UseSchemaMode(mode).Build(new SqliteProvider());
    }

    [Fact]
    public void MigrateCreatesTheCollatedTableOnAnEmptyDatabaseAndRecordsTheVersions()
    {
        var model = Migrated<CoWordModule>(Registration(1, "M1", CreateTable<CoWordModule>()));

        using (var space = db.OpenObjectSpace(model))
        {
            foreach (var word in new[] { "ž", "č", "z", "c", "ć" })
            {
                var item = space.CreateObject<CoWord>();
                item.Word = word;
                item.Code = "k-" + word;
            }
            space.CommitChanges();
        }
        using (var space = db.OpenObjectSpace(model))
            Assert.Equal(["c", "č", "ć", "z", "ž"], space.Query<CoWord>().OrderBy(x => x.Word).Select(x => x.Word).ToList());

        Assert.Contains("COLLATE \"spo_hr_hr\"", CreateStatement("CoWord"), StringComparison.Ordinal);
        Assert.Equal(Version("hr-HR", true), Recorded()["spo_hr_hr_ci"]);
        Assert.Equal(Version("unicode", false), Recorded()["spo_unicode"]);
    }

    [Fact]
    public void MigrateAddsACollatedColumnAndRecordsAndChecksTheVersions()
    {
        var first = Registration(1, "M1", CreateTable<CoWordWithoutNoteModule>());
        using (db.OpenObjectSpace(Migrated<CoWordWithoutNoteModule>(first))) { }
        Assert.DoesNotContain("\"Note\"", CreateStatement("CoWord"), StringComparison.Ordinal);
        // The upgrade's own index rebuild runs when a version is not the recorded one; a forged one shows it.
        db.Execute($"UPDATE \"{SqliteCollationVersions.TableName}\" SET version = 'old' WHERE name = 'spo_hr_hr_ci'");

        var second = Registration(2, "M2", m => m.AddColumn("CoWord",
            new SpoMigrationColumn("Note", SpoStorageType.String, true) { Collation = SpoCollationAttribute.Unicode }));
        var model = Migrated<CoWordModule>(first, second);
        using (db.OpenObjectSpace(model)) { }

        Assert.Contains("\"Note\" TEXT COLLATE \"spo_unicode\"", CreateStatement("CoWord"), StringComparison.Ordinal);
        Assert.Equal(Version("hr-HR", true), Recorded()["spo_hr_hr_ci"]);

        // With nothing pending, Migrate still checks the versions (a new model, since a model checks its schema once).
        db.Execute($"UPDATE \"{SqliteCollationVersions.TableName}\" SET version = 'old' WHERE name = 'spo_hr_hr'");
        using (db.OpenObjectSpace(Migrated<CoWordModule>(first, second))) { }
        Assert.Equal(Version("hr-HR", false), Recorded()["spo_hr_hr"]);
    }

    [Fact]
    public void TheInstallStampRecordsTheVersions()
    {
        db.CreateStamped(Builder<CoWordModule>().UseSchemaMode(SpoSchemaMode.RequireCurrent).Build(new SqliteProvider()));

        Assert.Equal(Version("hr-HR", false), Recorded()["spo_hr_hr"]);
        Assert.Equal(3, Recorded().Count);
    }

    [Fact]
    public void AMigrationNamesACollationTheModelDoesNotDeclareAndTheConnectionLearnsIt()
    {
        db.ApplyOperations(new Ops(m => m
            .CreateTable("Other", [new SpoMigrationColumn("Id", SpoStorageType.Int32, false), new SpoMigrationColumn("Name", SpoStorageType.String, false) { Collation = "de-DE", CollationIgnoresCase = true }], ["Id"])
            .CreateUniqueIndex("Other", "UX_Other_Name", ["Name"])).GetOperations());

        Assert.Contains("COLLATE \"spo_de_de_ci\"", CreateStatement("Other"), StringComparison.Ordinal);
    }

    [Fact]
    public void AMigrationWithACollationThisProcessCannotProvideIsRefusedBeforeAnythingRuns()
    {
        var error = Assert.Throws<SpoMigrationOperationException>(() => db.ApplyOperations(new Ops(m => m
            .CreateTable("First", [new SpoMigrationColumn("Id", SpoStorageType.Int32, false)], ["Id"])
            .CreateTable("Other", [new SpoMigrationColumn("Id", SpoStorageType.Int32, false), new SpoMigrationColumn("Name", SpoStorageType.String, false) { Collation = "xx-NOPE" }], ["Id"])).GetOperations()));

        Assert.Equal(SpoMigrationOperationFailureKind.Refused, error.Kind);
        Assert.Equal("Name", error.Column);
        Assert.Empty(db.TableNames());
    }

    [Fact]
    public void TheTenantSwitchKeepsTheCollationOfEveryColumnAndItsIndexes()
    {
        db.ApplyOperations(new Ops(CreateTable<CoWordModule>()).GetOperations());

        db.ApplyOperations(new Ops(m => m.EnableTenantMode(Guid.CreateVersion7(), "TenantId", ["CoWord"])).GetOperations());

        var create = CreateStatement("CoWord")!;
        Assert.Contains("\"Word\" TEXT NOT NULL COLLATE \"spo_hr_hr\"", create, StringComparison.Ordinal);
        Assert.Contains("\"Code\" TEXT NOT NULL COLLATE \"spo_hr_hr_ci\"", create, StringComparison.Ordinal);
        Assert.Contains("\"TenantId\"", create, StringComparison.Ordinal);
        var collations = db.Rows("SELECT x.coll FROM sqlite_master m, pragma_index_xinfo(m.name) x WHERE m.type = 'index' AND m.tbl_name = 'CoWord' AND x.key = 1 AND x.name = 'Code'");
        Assert.Equal(["spo_hr_hr_ci"], collations.Select(r => (string)r[0]!));
    }

    [Fact]
    public void TheTenantSwitchStillRefusesACollationThatIsNotFrankenSpos()
    {
        db.Execute("CREATE TABLE \"Plain\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT COLLATE NOCASE)");

        var error = Assert.Throws<SpoMigrationOperationException>(() =>
            db.ApplyOperations(new Ops(m => m.EnableTenantMode(Guid.CreateVersion7(), "TenantId", ["Plain"])).GetOperations()));

        Assert.Equal(SpoMigrationOperationFailureKind.TableNotConvertible, error.Kind);
    }

    [Fact]
    public void TheScaffolderCarriesTheCollationAndItsSnapshotGivesNoChangeTheNextTime()
    {
        var first = SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "Initial" });

        Assert.Contains("Collation = \"hr-HR\", CollationIgnoresCase = true", first.MigrationCode, StringComparison.Ordinal);
        Assert.Contains("COLLATE \"spo_hr_hr_ci\"", first.Script, StringComparison.Ordinal);
        Assert.Contains("\"collation\":\"hr-HR\",\"collationIgnoresCase\":true", first.Snapshot, StringComparison.Ordinal);
        var next = SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), first.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "Next" });
        Assert.False(next.HasChanges);
    }

    [Fact]
    public void TheScaffolderAddsACollatedColumn()
    {
        var first = SpoMigrationScaffolder.Scaffold(Builder<CoWordWithoutNoteModule>().Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "Initial" });

        var next = SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), first.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "Next" });

        Assert.Empty(next.Refused);
        Assert.Contains("m.AddColumn(\"CoWord\", new SpoMigrationColumn(\"Note\", SpoStorageType.String, true) { Collation = \"unicode\" });", next.MigrationCode, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE \"CoWord\" ADD COLUMN \"Note\" TEXT COLLATE \"spo_unicode\";", next.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScaffolderRefusesAChangedCollation()
    {
        var first = SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "Initial" });

        var next = SpoMigrationScaffolder.Scaffold(Builder<CoWordUnicodeWordModule>().Define(), new SqliteProvider(), first.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "Next" });

        var refusal = Assert.Single(next.Refused);
        Assert.Equal(SpoScaffoldRefusalKind.CollationChange, refusal.Kind);
        Assert.Equal("Word", refusal.Column);
        Assert.Equal(SpoModelException.ScaffoldRefused, Assert.Throws<SpoModelException>(() => next.WriteFiles(Path.GetTempPath())).Code);
    }

    [Theory]
    [InlineData("hr\\\"-HR")]
    [InlineData("hr-HR'; DROP TABLE x; --")]
    [InlineData("")]
    public void AMalformedCollationInAPreviousSnapshotIsRefused(string name)
    {
        var first = SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "Initial" });
        var hostile = first.Snapshot.Replace("\"collation\":\"unicode\"", "\"collation\":\"" + name + "\"", StringComparison.Ordinal);
        Assert.NotEqual(first.Snapshot, hostile);

        var error = Assert.Throws<SpoModelException>(() =>
            SpoMigrationScaffolder.Scaffold(Builder<CoWordModule>().Define(), new SqliteProvider(), hostile, new SpoMigrationScaffoldOptions { Version = 2, Name = "Next" }));

        Assert.Equal(SpoModelException.ScaffoldSnapshotInvalid, error.Code);
    }
}
