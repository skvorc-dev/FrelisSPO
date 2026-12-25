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

/// <summary>
/// Scripts compared with a <c>Migrate</c> that runs update scripts and seeders; each of those runs in a transaction block, which needs savepoints.
/// </summary>
public abstract class MigrationScriptUpdateStepTests : ConformanceTests
{
    private readonly ProviderFixture fixture;

    protected MigrationScriptUpdateStepTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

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
}
