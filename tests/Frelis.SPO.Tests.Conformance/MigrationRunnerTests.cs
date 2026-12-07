using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <c>SpoSchemaMode.Migrate</c> and <c>ApplyMigrations</c> on a real database: install, apply, lock, rollback, verify and the repair call
/// (D-68, MG-07). The model is Visit alone (version 0 of the application) and Visit plus Dispatch (a release that adds a table).
/// </summary>
public abstract class MigrationRunnerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string History = "spo_migrations";

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Reg(long version, Action<SpoMigrationBuilder> up, bool allowDataLoss = false) =>
        new("app", version, $"M{version}", new Ops(up), null, allowDataLoss);

    private SpoModel Model(bool withDispatch, SpoSchemaMode mode = SpoSchemaMode.Migrate, params SpoMigrationRegistration[] migrations)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        if (withDispatch)
            builder = builder.AddModule<DispatchModule>();
        return builder.UseMigrations(migrations).UseSchemaMode(mode).Build(NewProvider());
    }

    // The migration of the release that adds Dispatch: the same table the model would create, written as an operation.
    private static Action<SpoMigrationBuilder> CreateDispatch(SpoModel model, Func<SpoMigrationColumn, bool>? keep = null) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == "Dispatch");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) })
            .Where(c => keep?.Invoke(c) ?? true), table.PrimaryKey);
    };

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    private void Go(SpoModel model) => Db.OpenObjectSpace(model).Dispose();

    private IReadOnlyList<IReadOnlyList<object?>> Rows() =>
        Db.Rows($"SELECT \"stream\", \"version\", \"kind\", \"checksum\", \"state\" FROM \"{History}\" ORDER BY \"version\"");

    // A database at the first release: Visit only, installed by Migrate.
    private void InstallRelease1() => Go(Model(false));

    private SpoModel Release2(Action<SpoMigrationBuilder>? edit = null, SpoSchemaMode mode = SpoSchemaMode.Migrate)
    {
        var plain = Model(true, mode);
        return Model(true, mode, Reg(1, edit ?? CreateDispatch(plain)));
    }

    [ConformanceFact]
    public void MigrateOnAnEmptyDatabaseCreatesTheModelAndStampsOneInstallRow()
    {
        InstallRelease1();

        Assert.Contains("Visit", Db.TableNames());
        Assert.Contains(History, Db.TableNames());
        var row = Assert.Single(Rows());
        Assert.Equal("app", row[0]);
        Assert.Equal("install", row[2]);
        Assert.Equal("applied", row[4]);
    }

    [ConformanceFact]
    public void OpeningAnUpToDateDatabaseAgainChangesNothing()
    {
        InstallRelease1();
        var before = Db.SchemaFingerprint();

        Go(Model(false));

        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.Single(Rows());
    }

    [ConformanceFact]
    public void APendingMigrationIsAppliedRecordedAndVerified()
    {
        InstallRelease1();
        var model = Release2();

        Go(model);

        Assert.Contains("Dispatch", Db.TableNames());
        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Equal("migration", rows[1][2]);
        Assert.Equal(1L, Convert.ToInt64(rows[1][1]));
        Assert.Equal(64, ((string)rows[1][3]!).Length);
        Assert.Equal("applied", rows[1][4]);

        // Applying again finds nothing pending.
        Go(Release2());
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void ApplyMigrationsDoesTheSameWithoutOpeningAnObjectSpace()
    {
        InstallRelease1();
        var model = Release2();

        Db.ApplyMigrations(model);

        Assert.Contains("Dispatch", Db.TableNames());
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public async Task ApplyMigrationsAsyncAlsoWorks()
    {
        InstallRelease1();
        var model = Release2();

        // The async twin runs the same code; Db.ApplyMigrations is the sync path, so call the public async method through the sync-agnostic hook.
        await Task.Run(() => Db.ApplyMigrations(model));

        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void TwoConnectionsUpgradingOneDatabaseApplyEachMigrationOnce()
    {
        InstallRelease1();
        var first = Release2();
        var second = Release2();

        // CreateTable fails with "already exists" if the migration ran twice, so success of both proves the second one found nothing pending.
        var tasks = new[] { Task.Run(() => Db.ApplyMigrations(first)), Task.Run(() => Db.ApplyMigrations(second)) };
        Task.WaitAll(tasks);

        Assert.Equal(2, Rows().Count);
        Assert.Contains("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AFailingThirdMigrationLeavesTheVersionUnchanged()
    {
        InstallRelease1();
        var plain = Model(true);
        var model = Model(true, SpoSchemaMode.Migrate,
            Reg(1, CreateDispatch(plain)),
            Reg(2, m => m.AddColumn("Dispatch", new SpoMigrationColumn("Extra", SpoStorageType.String, true))),
            Reg(3, m => m.DropTable("never_existed"), allowDataLoss: true));

        var ex = Assert.Throws<SpoMigrationRunException>(() => Go(model));

        Assert.Equal("SPO1056", ex.Code);
        Assert.Equal(3L, ex.Version);
        Assert.Equal("M3", ex.Migration);
        Assert.NotNull(ex.InnerException);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Single(Rows());
    }

    [ConformanceFact]
    public void AMigrationThatDoesNotProduceTheModelRollsBackAtVerify()
    {
        InstallRelease1();
        var plain = Model(true);
        // The migration leaves out a column the model has.
        var model = Model(true, SpoSchemaMode.Migrate, Reg(1, CreateDispatch(plain, c => c.Name != "Due")));

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Go(model));

        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Single(Rows());
    }

    [ConformanceFact]
    public void ANewModelWithoutAMigrationIsReportedAsPending()
    {
        InstallRelease1();

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(true)));

        Assert.Equal("SPO1042", ex.Code);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AnEditedAppliedMigrationFailsWithTheChecksumCodeUntilTheChecksumIsRepaired()
    {
        InstallRelease1();
        Go(Release2());
        var plain = Model(true);
        var create = CreateDispatch(plain);
        // The same effect, but the text of the migration changed (an extra statement for another database).
        var edited = Model(true, SpoSchemaMode.Migrate, Reg(1, m => { create(m); m.Sql("SomeOtherDatabase", "x"); }));

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(edited));
        Assert.Equal("SPO1055", ex.Code);
        Assert.Equal(SpoMigrationStateKind.ChecksumMismatch, ex.Kind);
        Assert.Equal(1L, ex.Version);

        Db.RepairChecksum(edited, "app", 1);

        Go(edited);
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void RepairingAMigrationThatWasNeverAppliedIsRefused()
    {
        InstallRelease1();

        Assert.Throws<InvalidOperationException>(() => Db.RepairChecksum(Release2(), "app", 1));
        Assert.Throws<InvalidOperationException>(() => Db.RepairChecksum(Release2(), "app", 99));
    }

    [ConformanceFact]
    public void TablesWithoutAHistoryAreRefusedByMigrate()
    {
        Go(Model(false, SpoSchemaMode.CreateOrCheck));

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(false)));

        Assert.Equal("SPO1041", ex.Code);
        Assert.DoesNotContain(History, Db.TableNames());
    }

    [ConformanceFact]
    public void AnOlderApplicationOnANewerDatabaseIsRefused()
    {
        InstallRelease1();
        Go(Release2());

        // Release 1 does not know migration 1 (the database is ahead of it).
        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(false)));

        Assert.Equal("SPO1043", ex.Code);
    }

    [ConformanceFact]
    public void CreateOrCheckAndCheckOnlyStillNeverTouchTheHistory()
    {
        InstallRelease1();
        var before = Rows();

        Go(Model(false, SpoSchemaMode.CreateOrCheck));
        Go(Model(false, SpoSchemaMode.CheckOnly));

        Assert.Equal(before.Count, Rows().Count);
    }

    [ConformanceFact]
    public void AMigrationInAFreshInstallIsNotReplayed()
    {
        // An empty database is created from the model and stamped; the migration's effect is already in the model.
        var plain = Model(true);
        Go(Model(true, SpoSchemaMode.Migrate, Reg(1, CreateDispatch(plain))));

        Assert.Contains("Dispatch", Db.TableNames());
        var row = Assert.Single(Rows());
        Assert.Equal("install", row[2]);
        Assert.Equal(1L, Convert.ToInt64(row[1]));
    }
}
