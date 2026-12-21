using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("2ec1d2b2-00c0-472c-a36f-66a963566d03")]
[SpoIndex(nameof(Text))]
public sealed partial class ScriptNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(120)]
    public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class ScriptNoteModule : ISpoModule
{
    internal static readonly AsyncLocal<IReadOnlyList<ISpoUpdateScript>?> Scripts = new();
    internal static readonly AsyncLocal<IReadOnlyList<ISpoSeeder>?> SeederList = new();

    public string Stream => "app";
    public IEnumerable<EntityMetadata> Entities => [ScriptNote.SpoMetadata];
    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];
    public IEnumerable<ISpoSeeder> Seeders => SeederList.Value ?? [];
}

public abstract class MigrationScriptTests : ConformanceTests
{
    private readonly ProviderFixture fixture;

    protected MigrationScriptTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000000c1");
    private const string StoredNote = "only present in the starting database";
    private const string ConfiguredNote = "a'); DROP TABLE ScriptNote; --";
    private const string HistoryQuery = """
        SELECT "stream", "version", "name", "kind", "checksum", "model_hash", "state"
        FROM "spo_migrations" ORDER BY "stream", "version"
        """;
    private const string UpdateQuery = """
        SELECT "module", "script_id", "description", "phase", "script_order", "application_version", "outcome"
        FROM "spo_update_script" ORDER BY "script_id"
        """;

    private sealed class Operations(Action<SpoMigrationBuilder> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder builder) => operations(builder);
    }

#pragma warning disable SPO0124 // The conformance fixture supplies already-known constant ids at the creation site.
    private sealed class ScriptableUpdate(string id, SpoUpdatePhase phase, string? sql, Action<SpoUpdateContext> run)
        : ISpoUpdateScript, ISpoScriptableStep
    {
        public string Id => id;
        public string Description => id;
        public int Order => 1;
        public SpoUpdatePhase Phase => phase;
        public void Run(SpoUpdateContext context) => run(context);
        public string? GetScriptSql(string provider) => sql;
    }
#pragma warning restore SPO0124

    private sealed class ScriptableSeeder(string sql, Action<SpoUpdateContext> run) : ISpoSeeder, ISpoScriptableStep
    {
        public string Name => "seed";
        public void Run(SpoUpdateContext context) => run(context);
        public string? GetScriptSql(string provider) => sql;
    }

    private static SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<ScriptNoteModule>().UseApplicationVersion("script-test");

    private static SpoMigrationRegistration Registration(long version, string name, Action<SpoMigrationBuilder> operations) =>
        new("app", version, name, new Operations(operations), null, false);

    private static SpoMigrationRegistration First() => Registration(1, "initial", migration =>
        migration.CreateTable("ScriptNote", [new("Id", SpoStorageType.Int32, false), new("Text", SpoStorageType.String, false) { MaxLength = 120 }], ["Id"]));

    private static void Compare(ProviderDatabase leader, ProviderDatabase follower)
    {
        Assert.Equal(leader.SchemaFingerprint(), follower.SchemaFingerprint());
        Assert.Equal(leader.Rows(HistoryQuery).Select(static row => row.ToArray()), follower.Rows(HistoryQuery).Select(static row => row.ToArray()));
    }

    [ConformanceFact]
    public async Task ScriptInstallsTheSameSchemaWithViewsAndLeavesItsSourceUntouchedUntilRun()
    {
        using var oracle = fixture.CreateSecondDatabase(Db);
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().AddModule<VmChainV1Module>().UseTrace(trace).Define();
        using var source = Db.CreateFactory(definition);
        using var expected = oracle.CreateFactory(definition);

        var script = await source.GenerateMigrationScriptAsync();
        Assert.False(script.IsEmpty);
        Assert.Empty(Db.TableNames());
        Assert.Contains(trace.Entries, static entry => entry.Command?.Sql.Contains("SELECT ", StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(trace.Entries, static entry => entry.Command is { } command &&
            (command.Sql.Contains("CREATE ", StringComparison.OrdinalIgnoreCase)
                || command.Sql.Contains("INSERT ", StringComparison.OrdinalIgnoreCase)
                || command.Sql.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase)
                || command.Sql.Contains("DELETE ", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("CREATE VIEW", script.Sql, StringComparison.OrdinalIgnoreCase);

        expected.Migrate();
        Db.Execute(script.Sql);
        Compare(oracle, Db);
        foreach (var name in new[] { "v_VmBaseView", "v_VmMidView", "v_VmTopView" })
            Assert.Equal(oracle.Scalar($"SELECT COUNT(*) FROM \"{name}\""), Db.Scalar($"SELECT COUNT(*) FROM \"{name}\""));
        Assert.True(source.GenerateMigrationScript().IsEmpty);
    }

    [ConformanceFact]
    public void ScriptInstallsAndRepairsModelTypeRowsWithoutExportingTheOldValues()
    {
        var definition = new SpoModelBuilder().AddModule<HierarchySchemaModule>().Define();
        using var factory = Db.CreateFactory(definition);
        const string query = """SELECT "name", "class", "root" FROM "spo_types" ORDER BY "class" """;
        Db.Execute(factory.GenerateMigrationScript().Sql);
        var original = Db.Rows(query).Select(static row => row.ToArray()).ToArray();
        Assert.NotEmpty(original);
        Assert.True(factory.GenerateMigrationScript().IsEmpty);

        Db.Execute("""UPDATE "spo_types" SET "name" = 'changed in database'""");
        var repair = factory.GenerateMigrationScript();
        Assert.False(repair.IsEmpty);
        Assert.DoesNotContain("changed in database", repair.Sql, StringComparison.Ordinal);
        Db.Execute(repair.Sql);
        Assert.Equal(original, Db.Rows(query).Select(static row => row.ToArray()).ToArray());
        Assert.True(factory.GenerateMigrationScript().IsEmpty);
    }

    [ConformanceFact]
    public void ScriptAppliesAnIndexedTenantSwitchAndOnlyContainsConfiguredValues()
    {
        using var oracle = fixture.CreateSecondDatabase(Db);
        var first = First();
        var initial = Builder().UseMigrations([first]).Define();
        foreach (var database in new[] { Db, oracle })
        {
            using var install = database.CreateFactory(initial);
            install.Migrate();
            database.Execute($"INSERT INTO \"ScriptNote\" (\"Id\", \"Text\") VALUES (1, '{StoredNote}')");
        }

        var provider = NewProvider().Name;
        var update = Db.NativeSql("UPDATE \"ScriptNote\" SET \"Text\" = $value WHERE \"Id\" = 1");
        var second = Registration(2, "enable tenants", migration =>
        {
            migration.EnableTenantMode(Tenant, "TenantId", ["ScriptNote"]);
            migration.Sql(provider, update, new Dictionary<string, object?> { ["value"] = ConfiguredNote });
        });
        var definition = Builder().UseTenantMode().UseMigrations([first, second]).Define();
        using var expected = oracle.CreateFactory(definition);
        using var actual = Db.CreateFactory(definition);

        var script = actual.GenerateMigrationScript();
        Assert.Contains("app:2 enable tenants (checksum ", script.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(StoredNote, script.Sql, StringComparison.Ordinal);
        Assert.Equal(StoredNote, Db.Scalar("SELECT \"Text\" FROM \"ScriptNote\""));
        Assert.Single(Db.Rows(HistoryQuery));

        expected.Migrate();
        Db.Execute(script.Sql);
        Compare(oracle, Db);
        Assert.Equal(ConfiguredNote, Db.Scalar("SELECT \"Text\" FROM \"ScriptNote\""));
        Assert.Equal(Tenant, Db.ToGuid(Db.Scalar("SELECT \"TenantId\" FROM \"ScriptNote\"")!));
        Assert.True(actual.GenerateMigrationScript().IsEmpty);
    }

    [ConformanceFact]
    public void AModeSwitchCannotUseAnIndexDefinitionChangedEarlierInThePendingScript()
    {
        var first = First();
        using (var original = Db.CreateFactory(Builder().UseMigrations([first]).Define()))
            original.Migrate();
        var second = Registration(2, "create index before switch", migration =>
            migration.CreateIndex("ScriptNote", "ix_script_note_before_switch", ["Text"]));
        var third = Registration(3, "enable tenants", migration =>
            migration.EnableTenantMode(Tenant, "TenantId", ["ScriptNote"]));
        var definition = Builder().UseTenantMode().UseMigrations([first, second, third]).Define();
        using var factory = Db.CreateFactory(definition);
        var before = Db.SchemaFingerprint();

        var refusal = Assert.Throws<SpoMigrationScriptException>(() => factory.GenerateMigrationScript());
        Assert.Equal(["app:3 enable tenants"], refusal.Steps);
        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.Single(Db.Rows(HistoryQuery));
    }

    [ConformanceFact]
    public void EveryPendingStepWithoutSqlIsNamedAndNothingRuns()
    {
        using (var original = Db.CreateFactory(Builder().Define()))
            original.Migrate();
        ScriptNoteModule.Scripts.Value =
        [
            new TestScript("before", 1, SpoUpdatePhase.BeforeSchema, _ => throw new InvalidOperationException()),
            new ScriptableUpdate("after", SpoUpdatePhase.AfterSchema, null, _ => throw new InvalidOperationException()),
        ];
        ScriptNoteModule.SeederList.Value = [new TestSeeder("seed", _ => throw new InvalidOperationException())];
        try
        {
            using var factory = Db.CreateFactory(Builder().Define());
            var error = Assert.Throws<SpoMigrationScriptException>(() => factory.GenerateMigrationScript());
            Assert.Equal(["app/before", "app/after", "app/seed"], error.Steps);
            Assert.DoesNotContain("spo_update_script", Db.TableNames());
            Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"ScriptNote\""), System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            ScriptNoteModule.Scripts.Value = null;
            ScriptNoteModule.SeederList.Value = null;
        }
    }

    [ConformanceFact]
    public void DeclaredDataStepsRunInOrderAndWriteTheSameHistoryAsTheirCSharpTwins()
    {
        using var oracle = fixture.CreateSecondDatabase(Db);
        var first = First();
        var original = Builder().UseMigrations([first]).Define();
        foreach (var database in new[] { Db, oracle })
        {
            using var install = database.CreateFactory(original);
            install.Migrate();
        }

        void Add(SpoUpdateContext context, int id, string text) => context.ObjectSpace.CreateObject<ScriptNote>(id).Text = text;
        string Insert(int id, string text) => Db.NativeSql($"INSERT INTO \"ScriptNote\" (\"Id\", \"Text\") VALUES ({id}, '{text}')");
        ScriptNoteModule.Scripts.Value =
        [
            new ScriptableUpdate("before", SpoUpdatePhase.BeforeSchema, Insert(1, "before"), c => Add(c, 1, "before")),
            new ScriptableUpdate("after", SpoUpdatePhase.AfterSchema, Insert(3, "after"), c => Add(c, 3, "after")),
        ];
        ScriptNoteModule.SeederList.Value = [new ScriptableSeeder(Insert(4, "seed"), c => Add(c, 4, "seed"))];
        try
        {
            var second = Registration(2, "data", migration => migration.Sql(NewProvider().Name, Insert(2, "migration")));
            var definition = Builder().UseMigrations([first, second]).Define();
            using var expected = oracle.CreateFactory(definition);
            using var actual = Db.CreateFactory(definition);

            var script = actual.GenerateMigrationScript();
            Assert.DoesNotContain("spo_update_script", Db.TableNames());
            var before = script.Sql.IndexOf("'before'", StringComparison.Ordinal);
            var migration = script.Sql.IndexOf("'migration'", StringComparison.Ordinal);
            var after = script.Sql.IndexOf("'after'", StringComparison.Ordinal);
            var seed = script.Sql.IndexOf("'seed'", StringComparison.Ordinal);
            Assert.True(0 <= before && before < migration && migration < after && after < seed);

            expected.Migrate();
            Db.Execute(script.Sql);
            Compare(oracle, Db);
            Assert.Equal(oracle.Rows(UpdateQuery).Select(static row => row.ToArray()), Db.Rows(UpdateQuery).Select(static row => row.ToArray()));
            Assert.Equal(new[] { "before", "migration", "after", "seed" },
                Db.Rows("SELECT \"Text\" FROM \"ScriptNote\" ORDER BY \"Id\"").Select(static row => Assert.IsType<string>(row[0])));
            Assert.True(actual.GenerateMigrationScript().IsEmpty);
        }
        finally
        {
            ScriptNoteModule.Scripts.Value = null;
            ScriptNoteModule.SeederList.Value = null;
        }
    }

    [ConformanceFact]
    public void APendingBeforeSchemaStepAloneStillRerunsTheStampedSeeders()
    {
        var first = First();
        string Insert(int id, string text) => Db.NativeSql($"INSERT INTO \"ScriptNote\" (\"Id\", \"Text\") VALUES ({id}, '{text}')");
        void Add(SpoUpdateContext context, int id, string text) => context.ObjectSpace.CreateObject<ScriptNote>(id).Text = text;
        ScriptNoteModule.SeederList.Value = [new ScriptableSeeder(Insert(4, "seed"), c => Add(c, 4, "seed"))];
        try
        {
            using (var original = Db.CreateFactory(Builder().UseMigrations([first]).Define()))
                original.Migrate();
            Db.Execute("DELETE FROM " + Db.NativeSql("\"ScriptNote\""));

            // Nothing but this step is pending: the schema and its versions are unchanged, and the seeder is already recorded.
            ScriptNoteModule.Scripts.Value = [new ScriptableUpdate("before", SpoUpdatePhase.BeforeSchema, Insert(1, "before"), c => Add(c, 1, "before"))];
            using var factory = Db.CreateFactory(Builder().UseMigrations([first]).Define());

            var script = factory.GenerateMigrationScript();

            Assert.Contains("'before'", script.Sql, StringComparison.Ordinal);
            Assert.Contains("'seed'", script.Sql, StringComparison.Ordinal);
        }
        finally
        {
            ScriptNoteModule.Scripts.Value = null;
            ScriptNoteModule.SeederList.Value = null;
        }
    }

    [ConformanceFact]
    public void ATenantSwitchOverATableWithAForeignKeyIsScriptedWithoutRunningDdl()
    {
        // SQLite rebuilds such a table itself (its own refusal rules apply); the foreign-key recreation under test is PostgreSQL's.
        if (NewProvider().Name != "PostgreSQL")
            return;
        var first = Registration(1, "initial", migration =>
            migration.CreateTable("ScriptNote", [new("Id", SpoStorageType.Int32, false), new("Text", SpoStorageType.String, false) { MaxLength = 120 }], ["Id"]));
        using (var install = Db.CreateFactory(Builder().UseMigrations([first]).Define()))
            install.Migrate();
        // A first installation creates the tables of the model and runs no migration, so the table outside the model is created here.
        Db.Execute("CREATE TABLE \"ScriptNoteChild\" (\"Id\" integer PRIMARY KEY, \"Note\" integer NOT NULL REFERENCES \"ScriptNote\" (\"Id\"))");
        var second = Registration(2, "enable tenants", migration => migration.EnableTenantMode(Tenant, "TenantId", ["ScriptNote", "ScriptNoteChild"]));
        using var factory = Db.CreateFactory(Builder().UseTenantMode().UseMigrations([first, second]).Define());

        var script = factory.GenerateMigrationScript();

        Assert.Contains("FOREIGN KEY", script.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("app:2 enable tenants (checksum ", script.Sql, StringComparison.Ordinal);
        Assert.Single(Db.Rows(HistoryQuery));
    }
}
