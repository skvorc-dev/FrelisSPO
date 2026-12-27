using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5c1d7a20-91b4-4e3f-8a60-2f4e9d1b7c01")]
public partial class UpdateNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

[SpoCompanyOwned]
[SpoEntity("5c1d7a20-91b4-4e3f-8a60-2f4e9d1b7c02")]
public partial class UpdateCompanyNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>
/// The scripts and seeders a test gives its module; read when the model is defined, so a test sets them (per async flow) before building.
/// The module keeps the application's stream so that its version is the one the test migrations move.
/// </summary>
public sealed class UpdateNoteModule : ISpoModule
{
    public static readonly AsyncLocal<List<ISpoUpdateScript>?> Scripts = new();
    public static readonly AsyncLocal<List<ISpoSeeder>?> SeederList = new();

    public IEnumerable<EntityMetadata> Entities => [UpdateNote.SpoMetadata];

    public string Stream => "app";

    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];

    public IEnumerable<ISpoSeeder> Seeders => SeederList.Value ?? [];
}

public sealed class UpdateCompanyModule : ISpoModule
{
    public static readonly AsyncLocal<List<ISpoUpdateScript>?> Scripts = new();

    public IEnumerable<EntityMetadata> Entities => [UpdateCompanyNote.SpoMetadata];

    public string Stream => "app";

    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];
}

/// <summary>Two more modules of one model, for the order of modules (the test records which one ran when).</summary>
public sealed class UpdateFirstModule : ISpoModule
{
    public static readonly AsyncLocal<List<ISpoUpdateScript>?> Scripts = new();

    public IEnumerable<EntityMetadata> Entities => [];

    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];
}

public sealed class UpdateSecondModule : ISpoModule
{
    public static readonly AsyncLocal<List<ISpoUpdateScript>?> Scripts = new();

    public IEnumerable<EntityMetadata> Entities => [];

    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];
}

#pragma warning disable SPO0124 // A test helper: the id is a constructor argument on purpose; the analyzer has its own tests.
internal sealed class TestScript(string id, int order, SpoUpdatePhase phase, Action<SpoUpdateContext> run) : ISpoUpdateScript
{
    public string Id => id;

    public string Description => "test script " + id;

    public int Order => order;

    public SpoUpdatePhase Phase => phase;

    public void Run(SpoUpdateContext context) => run(context);
}
#pragma warning restore SPO0124

internal sealed class TestSeeder(string name, Action<SpoUpdateContext> run, int version = 1) : ISpoSeeder
{
    public string Name => name;

    public int Version => version;

    public void Run(SpoUpdateContext context) => run(context);
}

/// <summary>
/// Update scripts and seeders per module (D-187, card P1.F9.7) on a real database: once per database with a record, before and after the
/// migrations, rollback with the record, module order, tenant and company units, the status listing, RequireCurrent and the debugging switch.
/// </summary>
/// <remarks>
/// The suite needs savepoints: every script and seeder runs in a transaction block, which a provider without them refuses (SPO1001).
/// </remarks>
public abstract class UpdateScriptTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    protected const string RecordTable = "spo_update_script";
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000c1");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000c2");

    private readonly List<string> log = [];

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration CreateDispatch(SpoModel plain) => new("app", 1, "M1", new Ops(m =>
    {
        var table = plain.Schema.Tables.Single(t => t.Name == "Dispatch");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch { SpoStorageType.Guid => c.GuidFormat.ToString(), SpoStorageType.DateTime => c.DateTimeFormat.ToString(), _ => null },
        }), table.PrimaryKey);
    }), null, false);

    private TestScript Script(string id, int order, SpoUpdatePhase phase, Action<SpoUpdateContext>? extra = null) => new(id, order, phase, context =>
    {
        log.Add($"{phase}:{id}:v{context.DatabaseVersion}");
        extra?.Invoke(context);
    });

    private static void AddNote(SpoUpdateContext context, string text)
    {
        var note = context.ObjectSpace.CreateObject<UpdateNote>();
        note.Text = text;
    }

    private SpoModelBuilder Builder(bool dispatch, Action<SpoModelBuilder>? configure = null, SpoMigrationRegistration? migration = null)
    {
        var builder = new SpoModelBuilder().AddModule<UpdateNoteModule>().UseSchemaMode(SpoSchemaMode.Migrate).UseApplicationVersion("9.9.9");
        if (dispatch)
            builder = builder.AddModule<DispatchModule>();
        if (migration is not null)
            builder = builder.UseMigrations([migration]);
        configure?.Invoke(builder);
        return builder;
    }

    // A database at the first release: the note table, no scripts yet.
    private void InstallRelease1()
    {
        UpdateNoteModule.Scripts.Value = null;
        UpdateNoteModule.SeederList.Value = null;
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\""));

    private static SpoUpdateException Update(Action action) => Assert.Throws<SpoUpdateException>(action);

    [ConformanceFact]
    public void AScriptRunsOnceAndItsRecordHasEveryColumn()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("fix-1", 5, SpoUpdatePhase.AfterSchema, c => AddNote(c, "fixed"))];
        var model = Builder(false).Build(NewProvider());

        Db.ApplyMigrations(model);
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Db.OpenObjectSpace(Builder(false).Build(NewProvider())).Dispose();

        Assert.Equal(["AfterSchema:fix-1:v0"], log);
        Assert.Equal(1, Count("UpdateNote"));
        var row = Assert.Single(Db.Rows($"SELECT \"module\", \"script_id\", \"description\", \"phase\", \"script_order\", \"application_version\", \"duration_ms\", \"outcome\", \"applied_at\" FROM \"{RecordTable}\""));
        Assert.Equal("app", row[0]);
        Assert.Equal("fix-1", row[1]);
        Assert.Equal("test script fix-1", row[2]);
        Assert.Equal(2L, Convert.ToInt64(row[3]));
        Assert.Equal(5L, Convert.ToInt64(row[4]));
        Assert.Equal("9.9.9", row[5]);
        Assert.True(Convert.ToInt64(row[6]) >= 0);
        Assert.Equal(1L, Convert.ToInt64(row[7]));
        Assert.NotNull(row[8]);
    }

    [ConformanceFact]
    public async Task AScriptAndASeederKeepTheAuditEntriesOfTheirTrackedWrites()
    {
        static void Audited(SpoModelBuilder builder) => builder.UseAudit(SpoAuditLevel.Values, options => options.NoSeals());
        UpdateNoteModule.Scripts.Value = null;
        UpdateNoteModule.SeederList.Value = null;
        using (var install = Db.CreateFactory(Builder(false, Audited).Define()))
            await install.MigrateAsync();

        UpdateNoteModule.Scripts.Value = [Script("audit-script", 1, SpoUpdatePhase.AfterSchema, context => AddNote(context, "script"))];
        UpdateNoteModule.SeederList.Value = [new TestSeeder("audit-seeder", context => AddNote(context, "seeder"))];
        using var factory = Db.CreateFactory(Builder(false, Audited).Define(), options => options.AllowSystemObjectSpace = true);
        await factory.MigrateAsync();

        using var reader = factory.CreateSystemObjectSpace("inspect update history");
        Assert.Equal(2, await reader.Query<UpdateNote>().CountAsync());
        var entries = await reader.Audit.Query().ByEntity<UpdateNote>().ByKind(SpoAuditKind.Create).ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Contains(entry.Values, value => value.FieldName == nameof(UpdateNote.Text)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AScriptThatReachedTheFailedReadLimitStillWritesItsRecordAfterRepaying(bool async)
    {
        static void Audited(SpoModelBuilder b) => b.AddModule<AuditReadsModule>().UseAudit(SpoAuditLevel.Basic, o => o.NoSeals());
        UpdateNoteModule.Scripts.Value = null;
        UpdateNoteModule.SeederList.Value = null;
        Db.ApplyMigrations(Builder(false, Audited).Build(NewProvider()));
        var outage = false;
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: statement =>
        {
            if (outage && statement == "insert " + AuditTables.ReadName)
                throw new InvalidOperationException("audit store away");
        });
        provider.ForwardsUpdates = true;
        UpdateNoteModule.Scripts.Value = [Script("audited-reads", 1, SpoUpdatePhase.AfterSchema, c =>
        {
            c.ObjectSpace.CreateObject<AuditPatient>().Code = "one";
            c.ObjectSpace.CommitChanges();
            for (var i = 0; i < 100; i++)
            {
                outage = true;
                Assert.Throws<InvalidOperationException>(() => c.ObjectSpace.Query<AuditPatient>().ToList());
                outage = false;
                if (i < 99)
                    Assert.Single(c.ObjectSpace.Query<AuditPatient>().ToList());
            }
        })];
        var model = Builder(false, Audited).Build(provider);

        if (async)
            await Db.ApplyMigrationsAsync(model);
        else
            Db.ApplyMigrations(model);

        Assert.Equal(1, Count(RecordTable));
        Assert.Equal(199, Count(AuditTables.ReadName));
    }

    [ConformanceFact]
    public async Task TheAsyncUpdateRunsTheSameScriptsOnce()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("fix-1", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "fixed"))];

        await Db.ApplyMigrationsAsync(Builder(false).Build(NewProvider()));
        await Db.ApplyMigrationsAsync(Builder(false).Build(NewProvider()));

        Assert.Single(log);
        Assert.Equal(1, Count("UpdateNote"));
        Assert.Equal(1, Count(RecordTable));
    }

    [ConformanceFact]
    public void ScriptsRunBeforeTheMigrationAndAfterItAndSeedersRunLast()
    {
        InstallRelease1();
        var plain = Builder(true).Build(NewProvider());
        UpdateNoteModule.Scripts.Value =
        [
            Script("after", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "after")),
            Script("before", 1, SpoUpdatePhase.BeforeSchema),
        ];
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed", c =>
        {
            log.Add("seed:v" + c.DatabaseVersion);
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "seed", n => n.Text = "seed");
        })];

        Db.ApplyMigrations(Builder(true, migration: CreateDispatch(plain)).Build(NewProvider()));

        // The migration moved the application's stream from 0 to 1 between the two scripts.
        Assert.Equal(["BeforeSchema:before:v0", "AfterSchema:after:v1", "seed:v1"], log);
        Assert.Contains("Dispatch", Db.TableNames());
        Assert.Equal(2, Count("UpdateNote"));
    }

    [ConformanceFact]
    public void ASeederRunsAgainAfterAnUpdateAndCreatesNothingTwice()
    {
        InstallRelease1();
        var plain = Builder(true).Build(NewProvider());
        var runs = 0;
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed", c =>
        {
            runs++;
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "seed", n => n.Text = "seed");
        })];

        // A new seeder has no stamp yet: it runs at the next start even without a migration, and writes its stamp.
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(1, runs);
        Assert.Equal(1, Count("UpdateNote"));

        // Stamped and nothing applied: the seeder is skipped.
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(1, runs);

        // A migration applied: the seeder runs again idempotently and creates nothing twice.
        Db.ApplyMigrations(Builder(true, migration: CreateDispatch(plain)).Build(NewProvider()));
        Assert.Equal(2, runs);
        Assert.Equal(1, Count("UpdateNote"));

        // Nothing applied again: skipped.
        Db.ApplyMigrations(Builder(true, migration: CreateDispatch(plain)).Build(NewProvider()));
        Assert.Equal(2, runs);
        Assert.Equal(1, Count("UpdateNote"));
    }

    [ConformanceFact]
    public void ANewDatabaseRecordsTheScriptsAsSkippedAndRunsTheSeeders()
    {
        UpdateNoteModule.Scripts.Value =
        [
            Script("before", 1, SpoUpdatePhase.BeforeSchema, c => AddNote(c, "never")),
            Script("after", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "never")),
        ];
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed", c => c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "seed", n => n.Text = "seed"))];

        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));

        Assert.Empty(log);
        Assert.Equal(1, Count("UpdateNote"));
        Assert.Equal(3, Count(RecordTable));
        var scriptRows = Db.Rows($"SELECT \"outcome\", \"duration_ms\" FROM \"{RecordTable}\" WHERE \"phase\" < 3");
        Assert.Equal(2, scriptRows.Count);
        Assert.All(scriptRows, row =>
        {
            Assert.Equal(2L, Convert.ToInt64(row[0]));
            Assert.Equal(0L, Convert.ToInt64(row[1]));
        });
        var seederRow = Assert.Single(Db.Rows($"SELECT \"script_id\", \"phase\", \"script_order\", \"outcome\" FROM \"{RecordTable}\" WHERE \"phase\" = 3"));
        Assert.Equal("seeder:seed@1", seederRow[0]);
        Assert.Equal(3L, Convert.ToInt64(seederRow[1]));
        Assert.Equal(1L, Convert.ToInt64(seederRow[2]));
        Assert.Equal(1L, Convert.ToInt64(seederRow[3]));
    }

    private string[] HistoryStates() => [.. Db.Rows("SELECT \"state\" FROM \"spo_migrations\" WHERE \"kind\" = 'install'").Select(r => (string)r[0]!).Distinct()];

    // Card P1.F9.10: the process ends between the commit that creates the database and the records of its scripts.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADatabaseWhoseCreationEndedBeforeItsScriptsWereRecordedIsStillNew(bool async)
    {
        UpdateNoteModule.Scripts.Value =
        [
            // A data fix of an old structure: on the new database its table does not exist, so running it would fail every start.
            Script("before", 1, SpoUpdatePhase.BeforeSchema, c => c.ObjectSpace.ExecuteSql($"DELETE FROM \"UpdateNoteBefore\"")),
            Script("after", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "never")),
        ];
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(["applied"], HistoryStates());
        // What such a run leaves: the install rows still marked, no record.
        Db.Execute("UPDATE \"spo_migrations\" SET \"state\" = 'unrecorded'");
        Db.Execute($"DELETE FROM \"{RecordTable}\"");

        var refused = Update(() => Db.OpenObjectSpace(Builder(false).UseSchemaMode(SpoSchemaMode.RequireCurrent).Build(NewProvider())).Dispose());
        Assert.Equal(SpoUpdateErrorKind.Pending, refused.Kind);
        if (async)
            await Db.ApplyMigrationsAsync(Builder(false).Build(NewProvider()));
        else
            Db.ApplyMigrations(Builder(false).Build(NewProvider()));

        Assert.Empty(log);
        Assert.Equal(0, Count("UpdateNote"));
        Assert.Equal(["applied"], HistoryStates());
        Assert.Equal([2L, 2L], Db.Rows($"SELECT \"outcome\" FROM \"{RecordTable}\"").Select(r => Convert.ToInt64(r[0])));
        Db.OpenObjectSpace(Builder(false).UseSchemaMode(SpoSchemaMode.RequireCurrent).Build(NewProvider())).Dispose();
    }

    [ConformanceFact]
    public void ASeederWithARaisedVersionRunsWithoutAMigrationAndAFailingSeederLeavesNoStamp()
    {
        InstallRelease1();
        var fail = true;
        var runs = 0;
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed", c =>
        {
            runs++;
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "v1", n => n.Text = "v1");
            c.ObjectSpace.CommitChanges();
            if (fail)
                throw new InvalidOperationException("seeder-boom");
        }, version: 1)];

        var failure = Update(() => Db.ApplyMigrations(Builder(false).Build(NewProvider())));
        Assert.Equal(SpoUpdateException.SeederFailedCode, failure.Code);
        Assert.Equal(0, Count("UpdateNote"));
        Assert.Equal(0, Count(RecordTable));

        fail = false;
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(2, runs);
        Assert.Equal(1, Count("UpdateNote"));
        Assert.Equal(1, Count(RecordTable));

        // Same version already stamped: skipped without a migration.
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(2, runs);

        // Raised version: runs without a migration and writes a new stamp.
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed", c =>
        {
            runs++;
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "v1", n => n.Text = "v1");
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "v2", n => n.Text = "v2");
        }, version: 2)];

        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(3, runs);
        Assert.Equal(2, Count("UpdateNote"));
        Assert.Equal(2, Count(RecordTable));

        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Assert.Equal(3, runs);
    }

    protected static readonly TimeSpan ConcurrentUpdateLimit = TimeSpan.FromSeconds(30);

    private sealed class PausedUpdateScript : ISpoUpdateScript
    {
        private int runs;
        public int Runs => Volatile.Read(ref runs);
        public TaskCompletionSource<ISpoObjectSpace> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "race-fix";
        public string Description => "Test script held during a concurrent update";
        public int Order => 1;
        public SpoUpdatePhase Phase => SpoUpdatePhase.AfterSchema;

        public void Run(SpoUpdateContext context) => throw new NotSupportedException("This script is for the async update test.");

        public async Task RunAsync(SpoUpdateContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref runs);
            Entered.TrySetResult(context.ObjectSpace);
            await Release.Task.WaitAsync(cancellationToken);
            AddNote(context, "once");
        }
    }

    // SQL Server can report the real lock wait. The shared test always starts the contender while the first script holds the lock.
    protected virtual Task ObserveConcurrentUpdateAsync(ISpoObjectSpace lockHolder, Task contender) => Task.CompletedTask;

    protected virtual void AssertUpdateLockReleased() { }

    [ConformanceFact]
    public async Task TwoConcurrentUpdatesWaitOnTheUpdateLockAndRunTheScriptOnce()
    {
        InstallRelease1();
        var script = new PausedUpdateScript();
        var seederRuns = 0;
        UpdateNoteModule.Scripts.Value = [script];
        UpdateNoteModule.SeederList.Value = [new TestSeeder("race-seed", c =>
        {
            Interlocked.Increment(ref seederRuns);
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "seeded", n => n.Text = "seeded");
        })];
        var model1 = Builder(false).Build(NewProvider());
        var model2 = Builder(false).Build(NewProvider());

        var first = Task.Run(() => Db.ApplyMigrationsAsync(model1));
        var second = Task.CompletedTask;
        try
        {
            Assert.Same(script.Entered.Task, await Task.WhenAny(script.Entered.Task, first).WaitAsync(ConcurrentUpdateLimit));
            var contenderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            second = Task.Run(() =>
            {
                contenderStarted.SetResult();
                return Db.ApplyMigrationsAsync(model2);
            });
            await contenderStarted.Task.WaitAsync(ConcurrentUpdateLimit);
            await ObserveConcurrentUpdateAsync(await script.Entered.Task, second);
            // This wait checks that no schema-lock timeout ends the second update while the first script is still running.
            // The observation must last longer than the ordinary five-second schema-lock wait.
            Assert.NotSame(second, await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(6))));
        }
        finally
        {
            script.Release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(ConcurrentUpdateLimit);
        }

        AssertUpdateLockReleased();
        Assert.Equal(1, script.Runs);
        Assert.Equal(1, seederRuns);
        Assert.Equal(2, Count("UpdateNote"));
        Assert.Equal(2, Count(RecordTable));
    }

    [ConformanceFact]
    public async Task RunPendingUpdatesRunsScriptsAndSeedersForALateTenantOnly()
    {
        var tenantC = new Guid("0195f3a0-0000-7000-8000-0000000000c3");
        UpdateNoteModule.Scripts.Value = null;
        UpdateNoteModule.SeederList.Value = null;
        Db.ApplyMigrations(Builder(false, b => b.UseTenantMode()).Build(NewProvider()));

        UpdateNoteModule.Scripts.Value =
        [
            Script("before-only", 1, SpoUpdatePhase.BeforeSchema, c => log.Add("before:" + c.TenantId)),
            Script("after-tenant", 1, SpoUpdatePhase.AfterSchema, c =>
            {
                log.Add("after:" + c.TenantId);
                AddNote(c, "after");
            }),
        ];
        UpdateNoteModule.SeederList.Value = [new TestSeeder("seed-tenant", c =>
        {
            log.Add("seed:" + c.TenantId);
            c.ObjectSpace.FindOrCreate<UpdateNote>(n => n.Text == "seed", n => n.Text = "seed");
        })];
        var definition = Builder(false, b => b.UseTenantMode().UseUpdateScopes(_ => [new SpoUpdateUnit(TenantA)])).Define();
        await using var factory = Db.CreateFactory(definition);
        await factory.MigrateAsync();
        log.Clear();

        // A tenant created after the last update: RunPendingUpdatesAsync skips BeforeSchema and runs AfterSchema + seeders for it alone.
        await factory.RunPendingUpdatesAsync(new SpoUpdateUnit(TenantB));
        await factory.RunPendingUpdatesAsync(new SpoUpdateUnit(TenantB));

        Assert.Equal(["AfterSchema:after-tenant:v0", $"after:{TenantB}", $"seed:{TenantB}"], log);
        Assert.Equal(4, Count("UpdateNote"));

        // Sync form for a third tenant, and invalid unit refused with SPO1366.
        log.Clear();
        factory.RunPendingUpdates(new SpoUpdateUnit(tenantC));
        Assert.Equal(["AfterSchema:after-tenant:v0", $"after:{tenantC}", $"seed:{tenantC}"], log);
        Assert.Equal(6, Count("UpdateNote"));

        var bad = await Assert.ThrowsAsync<SpoUpdateException>(() => factory.RunPendingUpdatesAsync(new SpoUpdateUnit(null)));
        Assert.Equal(SpoUpdateException.InvalidUnitCode, bad.Code);
    }

    [ConformanceFact]
    public void AFailingScriptLeavesNoRecordAndNoPartialDataAndTheNextStartRetriesIt()
    {
        InstallRelease1();
        var fail = true;
        UpdateNoteModule.Scripts.Value = [Script("risky", 1, SpoUpdatePhase.AfterSchema, c =>
        {
            AddNote(c, "partial");
            c.ObjectSpace.CommitChanges();
            if (fail)
                throw new InvalidOperationException("secret-value-4711");
        })];

        var failure = Update(() => Db.ApplyMigrations(Builder(false).Build(NewProvider())));

        Assert.Equal(SpoUpdateException.ScriptFailedCode, failure.Code);
        Assert.Contains("'risky'", failure.Message);
        Assert.Contains("'app'", failure.Message);
        Assert.DoesNotContain("secret-value-4711", failure.Message);
        Assert.Equal("risky", failure.ScriptId);
        AssertUpdateLockReleased();
        Assert.Equal(0, Count("UpdateNote"));
        Assert.Equal(0, Count(RecordTable));

        fail = false;
        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        AssertUpdateLockReleased();

        Assert.Equal(1, Count("UpdateNote"));
        Assert.Equal(1, Count(RecordTable));
    }

    [ConformanceFact]
    public void OpeningAnObjectSpaceInMigrateModeFailsTheStartWhenAScriptFails()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("boom", 1, SpoUpdatePhase.AfterSchema, _ => throw new InvalidOperationException("x"))];

        var failure = Update(() => Db.OpenObjectSpace(Builder(false).Build(NewProvider())).Dispose());

        Assert.Equal("boom", failure.ScriptId);
    }

    [ConformanceFact]
    public void ScriptsOfTwoModulesRunInRegistrationOrderAndByOrderWithinAModule()
    {
        InstallRelease1();
        UpdateFirstModule.Scripts.Value =
        [
            Script("first-late", 2, SpoUpdatePhase.AfterSchema),
            Script("first-early", 1, SpoUpdatePhase.AfterSchema),
            Script("first-before", 1, SpoUpdatePhase.BeforeSchema),
        ];
        UpdateSecondModule.Scripts.Value =
        [
            Script("second-after", 1, SpoUpdatePhase.AfterSchema),
            Script("second-before", 1, SpoUpdatePhase.BeforeSchema),
        ];

        Db.ApplyMigrations(Builder(false, b => b.AddModule<UpdateFirstModule>().AddModule<UpdateSecondModule>()).Build(NewProvider()));

        Assert.Equal(
        [
            "BeforeSchema:first-before:v0", "BeforeSchema:second-before:v0",
            "AfterSchema:first-early:v0", "AfterSchema:first-late:v0", "AfterSchema:second-after:v0",
        ], log);
        Assert.Equal(5, Count(RecordTable));
    }

    [ConformanceFact]
    public void ADuplicateIdOrOrderInOneModuleIsRefusedWhenTheModelIsDefined()
    {
        UpdateNoteModule.Scripts.Value = [Script("same", 1, SpoUpdatePhase.AfterSchema), Script("same", 2, SpoUpdatePhase.AfterSchema)];
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Update(() => Builder(false).Define()).Code);

        UpdateNoteModule.Scripts.Value = [Script("a", 1, SpoUpdatePhase.AfterSchema), Script("b", 1, SpoUpdatePhase.AfterSchema)];
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Update(() => Builder(false).Define()).Code);

        UpdateNoteModule.Scripts.Value = [Script(new string('x', 101), 1, SpoUpdatePhase.AfterSchema)];
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Update(() => Builder(false).Define()).Code);
    }

    [ConformanceFact]
    public void TheStatusListsPendingScriptsWithoutRunningThemOrCreatingTheTable()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("late", 2, SpoUpdatePhase.AfterSchema), Script("early", 1, SpoUpdatePhase.BeforeSchema)];
        var model = Builder(false).Build(NewProvider());

        var status = Db.GetMigrationStatus(model);

        Assert.Equal(["early", "late"], status.PendingUpdateScripts.Select(s => s.Id));
        Assert.Equal([SpoUpdatePhase.BeforeSchema, SpoUpdatePhase.AfterSchema], status.PendingUpdateScripts.Select(s => s.Phase));
        Assert.All(status.PendingUpdateScripts, s => Assert.Equal("app", s.Module));
        Assert.Empty(log);
        Assert.DoesNotContain(RecordTable, Db.TableNames());

        Db.ApplyMigrations(model);

        Assert.Empty(Db.GetMigrationStatus(Builder(false).Build(NewProvider())).PendingUpdateScripts);
    }

    [ConformanceFact]
    public void RequireCurrentFailsClosedWhileAScriptIsPendingAndPassesAfterTheUpdate()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("fix", 1, SpoUpdatePhase.AfterSchema)];
        var strict = () => Builder(false, b => b.UseSchemaMode(SpoSchemaMode.RequireCurrent)).Build(NewProvider());

        var failure = Update(() => Db.OpenObjectSpace(strict()).Dispose());
        Assert.Equal(SpoUpdateException.PendingCode, failure.Code);
        Assert.Equal("fix", failure.ScriptId);

        Db.ApplyMigrations(Builder(false).Build(NewProvider()));
        Db.OpenObjectSpace(strict()).Dispose();
    }

    [ConformanceFact]
    public void SwitchingScriptsOffRunsOnlyTheMigrationsAndRecordsNothing()
    {
        InstallRelease1();
        var plain = Builder(true).Build(NewProvider());
        UpdateNoteModule.Scripts.Value = [Script("fix", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "x"))];

        Db.ApplyMigrations(Builder(true, b => b.RunUpdateScripts(false), CreateDispatch(plain)).Build(NewProvider()));

        Assert.Empty(log);
        Assert.Contains("Dispatch", Db.TableNames());
        Assert.DoesNotContain(RecordTable, Db.TableNames());

        // Switched on again, the script is still pending and runs.
        Db.ApplyMigrations(Builder(true, migration: CreateDispatch(plain)).Build(NewProvider()));
        Assert.Single(log);
    }

    [ConformanceFact]
    public void TenantModeRunsAScriptOncePerTenantTheApplicationNames()
    {
        UpdateNoteModule.Scripts.Value = null;
        Db.ApplyMigrations(Builder(false, b => b.UseTenantMode()).Build(NewProvider()));
        // A fresh database records the scripts as skipped: a later release that adds the script runs it.
        UpdateNoteModule.Scripts.Value = [Script("per-tenant", 1, SpoUpdatePhase.AfterSchema, c =>
        {
            log.Add("tenant:" + c.TenantId);
            AddNote(c, "t");
        })];
        var scopes = (string? _) => (IReadOnlyList<SpoUpdateUnit>)[new SpoUpdateUnit(TenantA), new SpoUpdateUnit(TenantB)];

        Db.ApplyMigrations(Builder(false, b => b.UseTenantMode().UseUpdateScopes(scopes)).Build(NewProvider()));
        Db.ApplyMigrations(Builder(false, b => b.UseTenantMode().UseUpdateScopes(scopes)).Build(NewProvider()));

        Assert.Equal(["AfterSchema:per-tenant:v0", $"tenant:{TenantA}", "AfterSchema:per-tenant:v0", $"tenant:{TenantB}"], log);
        Assert.Equal(2, Count("UpdateNote"));
        Assert.Equal(2, Count(RecordTable));
    }

    [ConformanceFact]
    public void TenantModeWithScriptsAndNoScopeSourceFailsClosed()
    {
        UpdateNoteModule.Scripts.Value = [Script("per-tenant", 1, SpoUpdatePhase.AfterSchema)];

        var failure = Update(() => Db.ApplyMigrations(Builder(false, b => b.UseTenantMode()).Build(NewProvider())));

        Assert.Equal(SpoUpdateException.ScopeSourceMissingCode, failure.Code);
    }

    [ConformanceFact]
    public void ATenantUnitThatIsNotATenantIsRefused()
    {
        UpdateNoteModule.Scripts.Value = [Script("per-tenant", 1, SpoUpdatePhase.AfterSchema)];
        var scopes = (string? _) => (IReadOnlyList<SpoUpdateUnit>)[new SpoUpdateUnit(null)];

        var failure = Update(() => Db.ApplyMigrations(Builder(false, b => b.UseTenantMode().UseUpdateScopes(scopes)).Build(NewProvider())));

        Assert.Equal(SpoUpdateException.InvalidUnitCode, failure.Code);
    }

    [ConformanceFact]
    public void CompanyModeRunsAScriptOncePerCompany()
    {
        UpdateCompanyModule.Scripts.Value = null;
        Db.ApplyMigrations(CompanyBuilder(null).Build(NewProvider()));
        UpdateCompanyModule.Scripts.Value = [Script("per-company", 1, SpoUpdatePhase.AfterSchema, c =>
        {
            log.Add("company:" + c.CompanyId);
            var note = c.ObjectSpace.CreateObject<UpdateCompanyNote>();
            note.Text = "c";
        })];
        Func<string?, IReadOnlyList<SpoUpdateUnit>> scopes = _ => [new SpoUpdateUnit(null, CompanyA), new SpoUpdateUnit(null, CompanyB)];

        Db.ApplyMigrations(CompanyBuilder(scopes).Build(NewProvider()));
        Db.ApplyMigrations(CompanyBuilder(scopes).Build(NewProvider()));

        Assert.Equal(["AfterSchema:per-company:v0", $"company:{CompanyA}", "AfterSchema:per-company:v0", $"company:{CompanyB}"], log);
        Assert.Equal(2, Count("UpdateCompanyNote"));
        Assert.Equal(2, Count(RecordTable));
    }

    [ConformanceFact]
    public async Task ADataLayerRunsTheScriptsWhenItMigratesAndHonoursItsOwnSwitch()
    {
        InstallRelease1();
        UpdateNoteModule.Scripts.Value = [Script("fix", 1, SpoUpdatePhase.AfterSchema, c => AddNote(c, "layer"))];
        var definition = Builder(false).Define();

        // The layer's switch wins over the definition: nothing runs, nothing is recorded.
        await using (var off = Db.CreateFactory(definition, o => o.RunUpdateScripts = false))
        {
            await off.MigrateAsync();
            Assert.Empty(log);
            Assert.DoesNotContain(RecordTable, Db.TableNames());
        }

        await using var on = Db.CreateFactory(definition, o => o.ApplicationVersion = "2.0");
        await on.MigrateAsync();

        Assert.Single(log);
        Assert.Equal("2.0", Db.Scalar($"SELECT \"application_version\" FROM \"{RecordTable}\""));
    }

    private SpoModelBuilder CompanyBuilder(Func<string?, IReadOnlyList<SpoUpdateUnit>>? scopes)
    {
        var builder = new SpoModelBuilder().AddModule<UpdateCompanyModule>().UseCompanyMode().UseSchemaMode(SpoSchemaMode.Migrate);
        return scopes is null ? builder : builder.UseUpdateScopes(scopes);
    }
}
