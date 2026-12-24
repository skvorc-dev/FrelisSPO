using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Model;
using Xunit;
using static Frelis.SPO.Tests.Conformance.MigrationScripts;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Scripts that switch tenant mode on; needs a provider that enforces tenant isolation.</summary>
public abstract class MigrationScriptTenantTests : ConformanceTests
{
    private readonly ProviderFixture fixture;

    protected MigrationScriptTenantTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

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
