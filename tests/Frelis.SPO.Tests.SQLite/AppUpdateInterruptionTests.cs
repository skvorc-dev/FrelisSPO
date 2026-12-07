using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// The migrate step of a shipped application, cut short at every point (card P1.F9.10): once by a failure, which rolls back, and once as a
/// killed process, whose files are copied as they lie while the transaction is open. The next run finishes the update, the history is right,
/// the data is there and every update script has run exactly once.
/// </summary>
public sealed class AppUpdateInterruptionTests
{
    // The update under test: release 2 to the last, so four migrations and three scripts are pending in one migrate step.
    private const int From = 2;

    private static readonly string[] AllScripts = [AlScripts.TrimNames, AlScripts.SearchNames, AlScripts.RaiseLimits];

    private sealed class Cut : Exception;

    // A cache of a few pages, so that uncommitted pages reach the write-ahead log while the upgrade runs, as in a large database.
    private static void SmallCache(SqliteProviderOptions options) => options.OnConnectionOpened(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA cache_size = 1; PRAGMA cache_spill = 1";
        command.ExecuteNonQuery();
    });

    // The installed application: release 2 with the data its users wrote, closed.
    private static async Task<AlApplication> Installed()
    {
        var app = new AlApplication();
        var factory = app.Start(From, SmallCache);
        await factory.MigrateAsync();
        app.Work(factory, From, more: 150);
        app.Exit(factory);
        return app;
    }

    private static AlApplication CopyOf(AlApplication installed)
    {
        var app = new AlApplication();
        installed.CopyFilesTo(app);
        app.CopyExpectations(installed);
        return app;
    }

    // The points the migrate step passes, in order: one entry per statement, history row, commit.
    private static async Task<List<string>> Points(AlApplication installed)
    {
        using var app = CopyOf(installed);
        var factory = app.Start(AlRelease.Last, SmallCache);
        var points = new List<string>();
        SqliteMigrationRunner.Interrupt.Value = (_, point) => points.Add(point);
        await factory.MigrateAsync();
        SqliteMigrationRunner.Interrupt.Value = null;
        app.Exit(factory);
        return points;
    }

    // The next start after an interrupted one: whatever was left, the migrate step finishes and everything is as after an unbroken update.
    private static async Task FinishAndVerify(AlApplication app, IReadOnlyList<string> schema)
    {
        var factory = app.Start(AlRelease.Last, SmallCache);
        await factory.MigrateAsync();
        await factory.ActivateAsync();
        var status = await factory.GetMigrationStatusAsync();
        Assert.Equal(SpoMigrationState.Current, status.State);
        Assert.Empty(status.PendingUpdateScripts);
        for (var release = From + 1; release <= AlRelease.Last; release++)
            app.Updated(release);
        app.Verify(factory, AlRelease.Last);
        Assert.Equal(schema, app.Schema());
        Assert.Equal(["app|1|install", "app|3|migration", "app|4|migration", "app|5|migration", "app|6|migration"], UpTo(app, 6, From));
        foreach (var script in AllScripts)
        {
            Assert.Equal(AlApplication.Units.Count, app.Records(script));
            Assert.Equal(AlApplication.Units.Count, app.Records(script, outcome: 1));
        }
        Assert.Equal("ok", app.Rows("PRAGMA integrity_check")[0][0]);
        Assert.Empty(app.Rows("PRAGMA foreign_key_check"));
        // The numbers go on behind the ones the updates kept.
        app.Work(factory, AlRelease.Last);
        app.Verify(factory, AlRelease.Last);
        app.Exit(factory);
    }

    // The application's rows of the history; the database was installed at version "installed" (release 2 installs version 2).
    private static List<string> UpTo(AlApplication app, int last, int installed) =>
        [.. app.History().Where(r => r.StartsWith("app|", StringComparison.Ordinal)).Select(r => r[..r.LastIndexOf('|')])
            .Select(r => r.Replace($"app|{installed}|install", "app|1|install", StringComparison.Ordinal))];

    private static async Task<IReadOnlyList<string>> UnbrokenSchema(AlApplication installed)
    {
        using var app = CopyOf(installed);
        var factory = app.Start(AlRelease.Last, SmallCache);
        await factory.MigrateAsync();
        app.Exit(factory);
        return app.Schema();
    }

    // What the cut left, before any retry: the migrations all or nothing, the first script (before the schema) done, the later ones not.
    private static async Task VerifyAfterTheCut(AlApplication app, bool committed, IReadOnlyList<string> history, IReadOnlyList<string> schema)
    {
        var factory = app.Start(AlRelease.Last, SmallCache);
        var status = await factory.GetMigrationStatusAsync();
        if (committed)
        {
            Assert.Equal(SpoMigrationState.Current, status.State);
            Assert.Equal([AlScripts.SearchNames, AlScripts.RaiseLimits], status.PendingUpdateScripts.Select(s => s.Id));
            Assert.Equal(SpoUpdateErrorKind.Pending, (await Assert.ThrowsAsync<SpoUpdateException>(() => factory.ActivateAsync())).Kind);
        }
        else
        {
            Assert.Equal(SpoMigrationState.Pending, status.State);
            Assert.Equal(4, status.Streams.Single(s => s.Stream == "app").PendingCount);
            Assert.Equal([AlScripts.SearchNames, AlScripts.RaiseLimits], status.PendingUpdateScripts.Select(s => s.Id));
            Assert.Equal("SPO1042", (await Assert.ThrowsAsync<SpoMigrationStateException>(() => factory.ActivateAsync())).Code);
            Assert.Equal(history, app.History());
            Assert.Equal(schema.Where(NotTheRecords), app.Schema().Where(NotTheRecords));
            // The old release still opens its own database and reads what its users wrote, trimmed by the script that ran before the schema.
            app.Exit(factory);
            using var old = CopyOf(app);
            old.TrimExpectedNames();
            factory = old.Start(From, SmallCache);
            // Release 2 knows no script, so nothing is pending for it.
            old.Verify(factory, From);
            old.Exit(factory);
            return;
        }
        Assert.Equal("ok", app.Rows("PRAGMA integrity_check")[0][0]);
        app.Exit(factory);

        static bool NotTheRecords(string line) => !line.StartsWith("spo_update_script ", StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailureAtAnyPointOfTheUpgradeLeavesAWholeDatabaseAndTheNextRunFinishes()
    {
        using var installed = await Installed();
        var points = await Points(installed);
        var schema = await UnbrokenSchema(installed);
        // Statements of each migration, a history row after each, the commit: the run is cut between migrations and inside them.
        foreach (var version in new[] { 3, 4, 5, 6 })
        {
            Assert.Contains($"statement:app:{version}", points);
            Assert.Contains($"recorded:app:{version}", points);
        }
        Assert.True(points.Count(p => p == "statement:app:5") > 1);
        Assert.Equal(["commit", "committed"], points[^2..]);

        for (var at = 0; at < points.Count; at++)
        {
            using var app = CopyOf(installed);
            var (history, before) = (app.History(), app.Schema());
            var factory = app.Start(AlRelease.Last, SmallCache);
            var passed = 0;
            SqliteMigrationRunner.Interrupt.Value = (_, _) =>
            {
                if (passed++ == at)
                    throw new Cut();
            };
            var error = await Assert.ThrowsAnyAsync<Exception>(() => factory.MigrateAsync());
            SqliteMigrationRunner.Interrupt.Value = null;
            Assert.True(Causes(error).OfType<Cut>().Any(), $"point {at} ({points[at]}): {error}");
            app.Exit(factory);

            await VerifyAfterTheCut(app, points[at] == "committed", history, before);
            await FinishAndVerify(app, schema);
        }
    }

    [Fact]
    public async Task AProcessKilledAtAnyPointOfTheUpgradeRecoversAndTheNextRunFinishes()
    {
        using var installed = await Installed();
        var points = await Points(installed);
        var schema = await UnbrokenSchema(installed);
        var logged = new List<long>();

        for (var at = 0; at < points.Count; at++)
        {
            using var running = CopyOf(installed);
            using var killed = new AlApplication();
            var (history, before) = (running.History(), running.Schema());
            var factory = running.Start(AlRelease.Last, SmallCache);
            var passed = 0;
            SqliteMigrationRunner.Interrupt.Value = (_, _) =>
            {
                if (passed++ != at)
                    return;
                running.CopyFilesTo(killed);
                throw new Cut();
            };
            await Assert.ThrowsAnyAsync<Exception>(() => factory.MigrateAsync());
            SqliteMigrationRunner.Interrupt.Value = null;
            running.Exit(factory);
            killed.CopyExpectations(running);
            logged.Add(new FileInfo(killed.DatabasePath + "-wal") is { Exists: true } log ? log.Length : 0);

            await VerifyAfterTheCut(killed, points[at] == "committed", history, before);
            await FinishAndVerify(killed, schema);
        }

        // The log of a later kill holds more than that of the first, before the commit: frames of the open transaction were on disk, or the
        // kills proved nothing about recovery.
        Assert.True(logged.Take(points.IndexOf("commit")).Max() > logged[0], "No killed database had uncommitted pages in its log: " + string.Join(",", logged));
    }

    [Theory]
    [InlineData(AlScripts.TrimNames, 1)]
    [InlineData(AlScripts.TrimNames, 3)]
    [InlineData(AlScripts.SearchNames, 1)]
    [InlineData(AlScripts.SearchNames, 3)]
    [InlineData(AlScripts.RaiseLimits, 1)]
    [InlineData(AlScripts.RaiseLimits, 3)]
    public async Task AFailureOrAKillInsideAnUpdateScriptRunsItExactlyOnceForEveryCompany(string script, int company)
    {
        using var installed = await Installed();
        var schema = await UnbrokenSchema(installed);

        foreach (var kill in new[] { false, true })
        {
            using var running = CopyOf(installed);
            using var killed = new AlApplication();
            var factory = running.Start(AlRelease.Last, SmallCache);
            var runs = 0;
            AlScripts.Interrupt.Value = id =>
            {
                if (id != script || ++runs != company)
                    return;
                if (kill)
                    running.CopyFilesTo(killed);
                throw new Cut();
            };
            var error = await Assert.ThrowsAsync<SpoUpdateException>(() => factory.MigrateAsync());
            AlScripts.Interrupt.Value = null;
            Assert.Equal((SpoUpdateErrorKind.ScriptFailed, script), (error.Kind, error.ScriptId));
            running.Exit(factory);
            var app = kill ? killed : running;
            if (kill)
                killed.CopyExpectations(running);

            // The companies before have their record; the one that was cut and the ones after have none.
            Assert.Equal(company - 1, app.Records(script));
            Assert.Equal("ok", app.Rows("PRAGMA integrity_check")[0][0]);
            // A script before the schema stops the upgrade; one after it comes behind the committed migrations.
            Assert.Equal(script == AlScripts.TrimNames ? 2L : 6L, app.Count("SELECT max(version) FROM spo_migrations WHERE stream = 'app'"));
            factory = app.Start(AlRelease.Last, SmallCache);
            if (script == AlScripts.TrimNames)
                Assert.Equal("SPO1042", (await Assert.ThrowsAsync<SpoMigrationStateException>(() => factory.ActivateAsync())).Code);
            else
                Assert.Equal(SpoUpdateErrorKind.Pending, (await Assert.ThrowsAsync<SpoUpdateException>(() => factory.ActivateAsync())).Kind);
            app.Exit(factory);

            // The next run: the raised limits would show a second run.
            await FinishAndVerify(app, schema);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFirstStartCutShortCreatesTheDatabaseOnTheNextRun(bool kill)
    {
        var points = new List<string>();
        using (var dry = new AlApplication())
        {
            var factory = dry.Start(AlRelease.Last, SmallCache);
            SqliteMigrationRunner.Interrupt.Value = (_, point) => points.Add(point);
            await factory.MigrateAsync();
            SqliteMigrationRunner.Interrupt.Value = null;
            dry.Exit(factory);
        }
        Assert.Contains("create:AlCustomer", points);
        Assert.Equal(["commit", "committed"], points[^2..]);

        for (var at = 0; at < points.Count; at++)
        {
            using var running = new AlApplication();
            using var killed = new AlApplication();
            var factory = running.Start(AlRelease.Last, SmallCache);
            var passed = 0;
            SqliteMigrationRunner.Interrupt.Value = (_, _) =>
            {
                if (passed++ != at)
                    return;
                if (kill)
                    running.CopyFilesTo(killed);
                throw new Cut();
            };
            await Assert.ThrowsAnyAsync<Exception>(() => factory.MigrateAsync());
            SqliteMigrationRunner.Interrupt.Value = null;
            running.Exit(factory);
            var app = kill ? killed : running;
            if (points[at] != "committed")
                Assert.Equal(0L, app.Count("SELECT count(*) FROM sqlite_schema"));

            factory = app.Start(AlRelease.Last, SmallCache);
            await factory.MigrateAsync();
            await factory.ActivateAsync();
            app.Work(factory, AlRelease.Last);
            app.Verify(factory, AlRelease.Last);
            // A database created at this release never runs the data fixes of the releases before, however its first start ended.
            foreach (var script in AllScripts)
                Assert.True(app.Records(script, outcome: 1) == 0 && app.Records(script) == AlApplication.Units.Count,
                    $"point {at} ({points[at]}): {script} has {app.Records(script, outcome: 1)} applied of {app.Records(script)} records");
            app.Exit(factory);
        }
    }

    // The first start of release 5 ends right after the commit that created the database; the file then is what a killed process leaves.
    private static async Task<AlApplication> CreatedButNotRecorded(IReadOnlyList<SpoUpdateUnit>? units = null)
    {
        var app = new AlApplication();
        var factory = app.Start(5, units: units);
        SqliteMigrationRunner.Interrupt.Value = (_, point) =>
        {
            if (point == "committed")
                throw new Cut();
        };
        await Assert.ThrowsAnyAsync<Exception>(() => factory.MigrateAsync());
        SqliteMigrationRunner.Interrupt.Value = null;
        app.Exit(factory);
        return app;
    }

    [Fact]
    public async Task AFirstStartCutShortIsFinishedByANewerReleaseWithoutRunningAnyDataFix()
    {
        using var app = await CreatedButNotRecorded();

        var factory = app.Start(AlRelease.Last);
        Assert.Equal("SPO1042", (await Assert.ThrowsAsync<SpoMigrationStateException>(() => factory.ActivateAsync())).Code);
        await factory.MigrateAsync();
        await factory.ActivateAsync();

        foreach (var script in AllScripts)
        {
            Assert.Equal(AlApplication.Units.Count, app.Records(script));
            Assert.Equal(0L, app.Records(script, outcome: 1));
        }
        app.Work(factory, AlRelease.Last);
        app.Verify(factory, AlRelease.Last);
        app.Exit(factory);
    }

    [Fact]
    public async Task AFirstStartCutShortWithNoCompanyYetStillAsksForTheMigrateStep()
    {
        using var app = await CreatedButNotRecorded(units: []);

        var factory = app.Start(5, units: []);
        Assert.Equal(SpoUpdateErrorKind.Pending, (await Assert.ThrowsAsync<SpoUpdateException>(() => factory.ActivateAsync())).Kind);
        await factory.MigrateAsync();
        await factory.ActivateAsync();
        Assert.Equal(0L, app.Count("SELECT count(*) FROM spo_migrations WHERE state <> 'applied'"));
        app.Exit(factory);
    }

    private static IEnumerable<Exception> Causes(Exception error)
    {
        for (Exception? e = error; e is not null; e = e.InnerException)
            yield return e;
    }
}
