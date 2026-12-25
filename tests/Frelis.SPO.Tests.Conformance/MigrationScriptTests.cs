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

/// <summary>The pending migration script against <c>Migrate</c> on a real database; needs atomic saves only.</summary>
public abstract class MigrationScriptTests : ConformanceTests
{
    private readonly ProviderFixture fixture;

    protected MigrationScriptTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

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
}
