using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// The release test of a shipped application (card P1.F9.10): a SQLite file in tenant and company mode, created by release 1 and taken
/// through six forward updates, each in a new start that refuses the old schema until the explicit migrate step.
/// </summary>
public sealed class AppUpdateLifecycleTests
{
    // The scripts each release adds, in the order the releases add them.
    private static string[] NewScripts(int release) => release switch
    {
        5 => [AlScripts.TrimNames],
        6 => [AlScripts.SearchNames],
        7 => [AlScripts.RaiseLimits],
        _ => [],
    };

    private static void AssertRefusesTheOlderSchema(int release, Action start)
    {
        if (release == AlRelease.Last)
        {
            // A release that only changes data: the schema is current, the update is pending.
            var update = Assert.Throws<SpoUpdateException>(start);
            Assert.Equal(SpoUpdateErrorKind.Pending, update.Kind);
        }
        else
        {
            var state = Assert.Throws<SpoMigrationStateException>(start);
            Assert.Equal(("SPO1042", SpoMigrationStateKind.Pending), (state.Code, state.Kind));
        }
    }

    private static async Task AssertStatusAsync(Abstractions.ObjectSpace.ISpoObjectSpaceFactory factory, SpoMigrationState state, long current, long latest,
        params string[] scripts)
    {
        var status = await factory.GetMigrationStatusAsync();
        Assert.Equal(state, status.State);
        var app = Assert.Single(status.Streams, s => s.Stream == "app");
        Assert.Equal((current, latest, (int)(latest - current)), (app.CurrentVersion, app.LatestVersion, app.PendingCount));
        Assert.All(status.Streams.Where(s => s.Stream != "app"), s => Assert.Equal(0, s.PendingCount));
        Assert.Equal(scripts, status.PendingUpdateScripts.Select(s => s.Id));
    }

    [Fact]
    public async Task ADatabaseCreatedByReleaseOneSurvivesEveryForwardUpdate()
    {
        using var app = new AlApplication();

        // Release 1, first start: an empty database is not current; the migrate step creates it.
        var factory = app.Start(1);
        Assert.Equal("SPO1042", (await Assert.ThrowsAsync<SpoMigrationStateException>(() => factory.ActivateAsync())).Code);
        var empty = await factory.GetMigrationStatusAsync();
        Assert.Equal(SpoMigrationState.Empty, empty.State);
        Assert.Empty(empty.PendingUpdateScripts);
        await factory.MigrateAsync();
        await factory.ActivateAsync();
        await AssertStatusAsync(factory, SpoMigrationState.Current, 1, 1);
        app.Work(factory, 1);
        app.Verify(factory, 1);
        app.Exit(factory);

        for (var release = 2; release <= AlRelease.Last; release++)
        {
            var previous = AlRelease.Version(release - 1);
            var version = AlRelease.Version(release);
            var history = app.History();
            var schema = app.Schema();

            // The new release starts on the old database and refuses it, whatever it asks first, and changes nothing.
            factory = app.Start(release);
            await AssertStatusAsync(factory, version > previous ? SpoMigrationState.Pending : SpoMigrationState.Current, previous, version, NewScripts(release));
            // An ObjectSpace opens no connection until it is used: the first read, the first save and the explicit check each refuse.
            AssertRefusesTheOlderSchema(release, () =>
            {
                using var space = AlApplication.Open(factory, AlApplication.Units[0]);
                _ = space.Query<AlCountry>().Count();
            });
            AssertRefusesTheOlderSchema(release, () =>
            {
                using var space = AlApplication.Open(factory, AlApplication.Units[0]);
                space.CreateObject<AlCountry>(2).Name = "Austria";
                space.CommitChanges();
            });
            AssertRefusesTheOlderSchema(release, () => factory.ActivateAsync().GetAwaiter().GetResult());
            Assert.Equal(history, app.History());
            Assert.Equal(schema, app.Schema());

            // The explicit migrate step, then the same process goes on.
            await factory.MigrateAsync();
            await factory.ActivateAsync();
            await AssertStatusAsync(factory, SpoMigrationState.Current, version, version);
            app.Updated(release);
            app.Verify(factory, release);
            app.Exit(factory);

            // The next start accepts the database; migrating again does nothing, and no script runs twice.
            factory = app.Start(release);
            await factory.ActivateAsync();
            var after = app.History();
            await factory.MigrateAsync();
            Assert.Equal(after, app.History());
            app.Verify(factory, release);
            app.RefusesADuplicateAndKeepsTheNumbers(factory);
            app.Work(factory, release);
            app.Verify(factory, release);
            app.Exit(factory);

            // The release before no longer opens a database that moved past it.
            if (version > previous)
            {
                var old = app.Start(release - 1);
                Assert.Equal("SPO1043", (await Assert.ThrowsAsync<SpoMigrationStateException>(() => old.ActivateAsync())).Code);
                Assert.Equal(SpoMigrationState.Newer, (await old.GetMigrationStatusAsync()).State);
                app.Exit(old);
            }
        }

        // The history is the install of release 1 and one row per later migration; every script ran once per company.
        Assert.Equal(["app|1|install", "app|2|migration", "app|3|migration", "app|4|migration", "app|5|migration", "app|6|migration"],
            app.History().Where(r => r.StartsWith("app|", StringComparison.Ordinal)).Select(r => r[..r.LastIndexOf('|')]));
        foreach (var script in new[] { AlScripts.TrimNames, AlScripts.SearchNames, AlScripts.RaiseLimits })
        {
            Assert.Equal(AlApplication.Units.Count, app.Records(script));
            Assert.Equal(AlApplication.Units.Count, app.Records(script, outcome: 1));
        }
        Assert.Empty(app.Rows("PRAGMA foreign_key_check"));
        Assert.Equal("ok", app.Rows("PRAGMA integrity_check")[0][0]);
        // Seven releases wrote one customer and two invoices in each of four companies.
        Assert.Equal(28L, app.Count("SELECT count(*) FROM AlCustomer"));
        Assert.Equal(56L, app.Count("SELECT count(*) FROM AlInvoice"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task AnUpdateThatSkipsReleasesAppliesEveryMigrationAndScriptOnce(int installed)
    {
        using var app = new AlApplication();
        var factory = app.Start(installed);
        await factory.MigrateAsync();
        app.Work(factory, installed);
        app.Exit(factory);

        factory = app.Start(AlRelease.Last);
        await AssertStatusAsync(factory, SpoMigrationState.Pending, installed, 6, AlScripts.TrimNames, AlScripts.SearchNames, AlScripts.RaiseLimits);
        await factory.MigrateAsync();
        await factory.MigrateAsync();
        for (var release = installed + 1; release <= AlRelease.Last; release++)
            app.Updated(release);
        app.Verify(factory, AlRelease.Last);
        app.Work(factory, AlRelease.Last);
        app.Verify(factory, AlRelease.Last);
        foreach (var script in new[] { AlScripts.TrimNames, AlScripts.SearchNames, AlScripts.RaiseLimits })
            Assert.Equal(AlApplication.Units.Count, app.Records(script, outcome: 1));
        app.Exit(factory);
    }

    [Fact]
    public async Task ADatabaseMigratedFromReleaseOneHasTheSchemaOfOneCreatedAtTheLastRelease()
    {
        using var migrated = new AlApplication();
        for (var release = 1; release <= AlRelease.Last; release++)
        {
            var step = migrated.Start(release);
            await step.MigrateAsync();
            if (release == 1)
                migrated.Work(step, release); // rows, so every later change meets data
            migrated.Exit(step);
        }

        using var created = new AlApplication();
        var factory = created.Start(AlRelease.Last);
        await factory.MigrateAsync();
        // A new database has no old data to fix: its scripts are recorded and never run.
        foreach (var script in new[] { AlScripts.TrimNames, AlScripts.SearchNames, AlScripts.RaiseLimits })
        {
            Assert.Equal(AlApplication.Units.Count, created.Records(script));
            Assert.Equal(0L, created.Records(script, outcome: 1));
        }
        created.Exit(factory);

        // The one difference: the default the migration gave the rows that were there. A created column needs none.
        var expected = created.Schema().Select(line => line.StartsWith("AlCustomer column Rating ", StringComparison.Ordinal) ? line + "3" : line);
        Assert.Equal(expected, migrated.Schema());

        // The verify helper: every shipped migration replayed on an empty database gives the model of the last release.
        using var replayed = new AlApplication();
        using var replayModel = AlApplication.Model(AlRelease.Last);
        SpoMigrationVerifier.ReplayMatchesModel(replayModel, replayed.ConnectionString);
        Assert.Equal(migrated.Schema().Where(NotFrankenSpo), replayed.Schema().Where(NotFrankenSpo));

        // Both databases pass the full structure check of the last release.
        using var check = AlApplication.Model(AlRelease.Last, SpoSchemaMode.CheckOnly);
        foreach (var database in new[] { migrated, created })
            check.OpenObjectSpace(database.ConnectionString, AlApplication.Context(AlApplication.Units[0])).Dispose();

        // A replay writes no history and no run records, so FrankenSPO's own two tables are left out of that comparison.
        static bool NotFrankenSpo(string line) => !line.StartsWith("spo_migrations ", StringComparison.Ordinal) && !line.StartsWith("spo_update_script ", StringComparison.Ordinal);
    }

    [Fact]
    public void TheShippedMigrationsAreTheChangesTheReleasesDescribe()
    {
        // A guard of the test itself: the scaffolded steps are the kinds the card names.
        var kinds = AlApplication.MigrationsOf(AlRelease.Last)
            .Select(m => m.Migration.GetOperations().Select(o => o.Kind).Distinct().ToList()).ToList();

        Assert.Contains(SpoMigrationOperationKind.EnableTenantMode, kinds[0]);
        Assert.Equal([SpoMigrationOperationKind.AddColumn], kinds[1]);
        Assert.Contains(SpoMigrationOperationKind.CreateTable, kinds[2]);
        Assert.Equal([SpoMigrationOperationKind.CreateIndex], kinds[3]);
        Assert.Contains(SpoMigrationOperationKind.RenameColumn, kinds[4]);
        Assert.Contains(SpoMigrationOperationKind.ChangeMaxLength, kinds[4]);
        Assert.Equal([SpoMigrationOperationKind.AddColumn], kinds[5]);
    }
}
