using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The history table, the install stamp and <c>RequireCurrent</c>, row by row of the schema-mode table (D-68, MG-03). CreateOrCheck and
/// CheckOnly never write the history; the stamp is created by the provider's own internal path, which the Migrate mode will call (MG-07).
/// </summary>
public abstract class MigrationHistoryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string HistoryTable = "spo_migrations";

    private SpoModel BuildModel(string? prefix = null, bool withDispatch = false, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, bool everyOpen = false)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        if (everyOpen)
            builder = builder.CheckSchemaOnEveryOpen();
        if (withDispatch)
            builder = builder.AddModule<DispatchModule>();
        if (prefix is not null)
            builder = builder.UseTablePrefix(prefix);
        return builder.UseSchemaMode(mode).Build(NewProvider());
    }

    private ISpoObjectSpace Open(SpoSchemaMode mode, string? prefix = null, bool withDispatch = false) =>
        BuildModel(prefix, withDispatch, mode).OpenObjectSpace(Db);

    private IReadOnlyList<IReadOnlyList<object?>> History() =>
        Db.Rows($"SELECT \"stream\", \"version\", \"name\", \"kind\", \"state\", \"model_hash\" FROM \"{HistoryTable}\"");

    private long HistoryCount() => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{HistoryTable}\""));

    private void Insert(string stream, long version, string name, string kind) =>
        Db.Execute($"INSERT INTO \"{HistoryTable}\" (\"stream\", \"version\", \"name\", \"kind\", \"checksum\", \"model_hash\", \"additive\", \"state\", " +
                   $"\"applied_at\", \"spo_version\", \"duration_ms\") VALUES ('{stream}', {version}, '{name}', '{kind}', '', 'h', FALSE, 'applied', " +
                   "'2026-11-06T10:00:00.000000Z', '0.1.0', 0)");

    private void Stamp(string? prefix = null) => Db.CreateStamped(BuildModel(prefix));

    [ConformanceFact]
    public void CreateOrCheckOnAnEmptyDatabaseCreatesNoHistoryTable()
    {
        using (Open(SpoSchemaMode.CreateOrCheck)) { }

        Assert.Contains("Visit", Db.TableNames());
        Assert.DoesNotContain(HistoryTable, Db.TableNames());
    }

    [ConformanceFact]
    public void CreateOrCheckOnAPopulatedDatabaseCreatesNoHistoryTableEitherWay()
    {
        using (Open(SpoSchemaMode.CreateOrCheck)) { }
        using (Open(SpoSchemaMode.CreateOrCheck)) { }

        Assert.DoesNotContain(HistoryTable, Db.TableNames());
    }

    [ConformanceFact]
    public void TheInstallStampHasOneRowPerStreamWithTheModelHash()
    {
        Stamp();

        Assert.Single(History());
        var row = History()[0];
        Assert.Equal("app", row[0]?.ToString());
        Assert.Equal("0", row[1]?.ToString());
        Assert.Equal("install", row[2]?.ToString());
        Assert.Equal("install", row[3]?.ToString());
        Assert.Equal("applied", row[4]?.ToString());
        Assert.Matches("^[0-9a-f]{64}$", row[5]?.ToString() ?? "");
    }

    [ConformanceFact]
    public void RequireCurrentOpensADatabaseStampedFromTheSameModel()
    {
        Stamp();

        using var space = Open(SpoSchemaMode.RequireCurrent);
        Assert.NotNull(space);
    }

    [ConformanceFact]
    public void RequireCurrentReadsTheHistoryOnceByDefault()
    {
        Stamp();
        var model = BuildModel(mode: SpoSchemaMode.RequireCurrent);
        using (model.OpenObjectSpace(Db)) { }
        Assert.Equal(1, model.CheckedSchemaCount);

        // Another process applied a newer migration while the application runs: by default the history is read at the first open only (D-122).
        Insert("app", 5, "newer", "migration");

        using (model.OpenObjectSpace(Db)) { }
        var restarted = BuildModel(mode: SpoSchemaMode.RequireCurrent);
        var ex = Assert.Throws<SpoMigrationStateException>(() => restarted.OpenObjectSpace(Db).Dispose());
        Assert.Equal(SpoMigrationStateKind.Newer, ex.Kind);
    }

    [ConformanceFact]
    public void RequireCurrentThatFailedIsCheckedAgainAfterTheMigrationsWereApplied()
    {
        var model = BuildModel(mode: SpoSchemaMode.RequireCurrent);
        Assert.Throws<SpoMigrationStateException>(() => model.OpenObjectSpace(Db).Dispose());
        Assert.Equal(0, model.CheckedSchemaCount);

        Db.ApplyMigrations(model);

        using (model.OpenObjectSpace(Db)) { }
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [ConformanceFact]
    public void MigrateReadsTheHistoryOnceByDefault()
    {
        var model = BuildModel(mode: SpoSchemaMode.Migrate);
        using (model.OpenObjectSpace(Db)) { }
        Assert.Equal(1, model.CheckedSchemaCount);

        Insert("app", 5, "newer", "migration");

        using (model.OpenObjectSpace(Db)) { }
        var restarted = BuildModel(mode: SpoSchemaMode.Migrate);
        Assert.Throws<SpoMigrationStateException>(() => restarted.OpenObjectSpace(Db).Dispose());
    }

    [ConformanceFact]
    public void RequireCurrentReadsTheHistoryAtEveryOpenOfTheSameModelWithTheOptIn()
    {
        Stamp();
        var model = BuildModel(mode: SpoSchemaMode.RequireCurrent, everyOpen: true);
        using (model.OpenObjectSpace(Db)) { }
        using (model.OpenObjectSpace(Db)) { }

        // Another process applied a newer, data-only migration: one history row and no schema change, so no schema token can show it.
        Insert("app", 5, "newer", "migration");

        var ex = Assert.Throws<SpoMigrationStateException>(() => model.OpenObjectSpace(Db).Dispose());
        Assert.Equal(SpoMigrationStateKind.Newer, ex.Kind);
    }

    [ConformanceFact]
    public void RequireCurrentOnAnEmptyDatabaseFailsWithPendingAndCreatesNothing()
    {
        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent).Dispose());

        Assert.Equal("SPO1042", ex.Code);
        Assert.Equal(SpoMigrationStateKind.Pending, ex.Kind);
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void RequireCurrentOnTablesWithoutHistoryFailsWithNotUnderMigrations()
    {
        using (Open(SpoSchemaMode.CreateOrCheck)) { }

        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent).Dispose());

        Assert.Equal("SPO1041", ex.Code);
        Assert.Equal(SpoMigrationStateKind.NotUnderMigrations, ex.Kind);
        Assert.Contains("Visit", Db.TableNames());
    }

    [ConformanceFact]
    public void RequireCurrentFailsWithPendingWhenTheModelChangedSinceTheStamp()
    {
        Stamp();

        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent, withDispatch: true).Dispose());

        Assert.Equal("SPO1042", ex.Code);
        Assert.Equal(SpoMigrationStateKind.Pending, ex.Kind);
        Assert.Equal("app", ex.Name);
        Assert.Equal(1L, HistoryCount());
    }

    [ConformanceFact]
    public void RequireCurrentFailsWithPendingWhenAStreamHasNoRow()
    {
        Stamp();
        Db.Execute($"DELETE FROM \"{HistoryTable}\"");

        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent).Dispose());

        Assert.Equal("SPO1042", ex.Code);
        Assert.Equal(0L, HistoryCount());
    }

    [ConformanceFact]
    public void RequireCurrentFailsWithNewerWhenARowIsAheadOfTheApplication()
    {
        Stamp();
        Insert("app", 5, "AddSomething", "migration");

        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent).Dispose());

        Assert.Equal("SPO1043", ex.Code);
        Assert.Equal(SpoMigrationStateKind.Newer, ex.Kind);
        Assert.Equal(5L, ex.Version);
        Assert.Equal(2L, HistoryCount());
    }

    [ConformanceFact]
    public void RequireCurrentFailsWithNewerForARowOfAStreamTheApplicationDoesNotKnow()
    {
        Stamp();
        Insert("crm", 1, "AddCustomer", "migration");

        var ex = Assert.Throws<SpoMigrationStateException>(() => Open(SpoSchemaMode.RequireCurrent).Dispose());

        Assert.Equal("SPO1043", ex.Code);
        Assert.Equal("crm", ex.Name);
    }

    private sealed class BumpVisitVersion(string provider, string sql) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder migration) => migration.Sql(provider, sql);
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.RequireCurrent)]
    [InlineData(SpoSchemaMode.Migrate)]
    public async Task AnOlderApplicationCannotWriteAfterADataOnlyUpgrade(SpoSchemaMode mode)
    {
        Stamp();
        using (var baseline = Open(SpoSchemaMode.RequireCurrent))
        {
            var visit = baseline.CreateObject<Visit>();
            visit.Day = new DateOnly(2026, 12, 1);
            visit.Start = new TimeOnly(9, 0);
            baseline.CommitChanges();
        }

        var provider = NewProvider();
        var bump = new BumpVisitVersion(provider.Name, Db.NativeSql("UPDATE \"Visit\" SET \"Version\" = \"Version\" + 1"));
        var registration = new SpoMigrationRegistration("app", 1, "BumpVisitVersion", bump);
        var newer = new SpoModelBuilder().AddModule<VisitModule>().UseMigrations([registration]).Build(provider);
        await Db.ApplyMigrationsAsync(newer);

        var schema = Db.SchemaFingerprint();
        var historySql = $"SELECT * FROM \"{HistoryTable}\" ORDER BY \"stream\", \"version\"";
        var history = Db.Rows(historySql);
        var dataSql = "SELECT * FROM \"Visit\" ORDER BY \"Id\"";
        var data = Assert.Single(Db.Rows(dataSql));
        Assert.Equal(2, history.Count);
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT \"Version\" FROM \"Visit\"")));

        ISpoObjectSpaceFactory Older() =>
            Db.CreateFactory(new SpoModelBuilder().AddModule<VisitModule>().Define(), options => options.SchemaMode = mode);

        void AssertDatabaseUnchanged()
        {
            Assert.Equal(schema, Db.SchemaFingerprint());
            Assert.Equal(data.ToArray(), Assert.Single(Db.Rows(dataSql)).ToArray());
            var after = Db.Rows(historySql);
            Assert.Equal(history.Count, after.Count);
            for (var i = 0; i < history.Count; i++)
                Assert.Equal(history[i].ToArray(), after[i].ToArray());
            Assert.Equal(SpoMigrationState.Current, Db.GetMigrationStatus(newer).State);
        }

        using (var older = Older())
        {
            Assert.Equal(SpoMigrationState.Newer, (await older.GetMigrationStatusAsync()).State);
            AssertNewer(await Assert.ThrowsAsync<SpoMigrationStateException>(() => older.ActivateAsync()));
        }
        AssertDatabaseUnchanged();

        using (var writeFirst = Older())
        {
            AssertNewer(await Assert.ThrowsAsync<SpoMigrationStateException>(async () =>
            {
                await using var space = writeFirst.CreateObjectSpace();
                var visit = space.CreateObject<Visit>();
                visit.Day = new DateOnly(2026, 12, 2);
                visit.Start = new TimeOnly(10, 0);
                await space.CommitChangesAsync();
            }));
        }
        AssertDatabaseUnchanged();
    }

    private static void AssertNewer(SpoMigrationStateException error)
    {
        Assert.Equal(SpoMigrationStateException.NewerCode, error.Code);
        Assert.Equal(SpoMigrationStateKind.Newer, error.Kind);
        Assert.Equal("app", error.Name);
        Assert.Equal(1L, error.Version);
    }

    [ConformanceFact]
    public void CheckOnlyIgnoresTheHistoryTableWhetherOrNotItHasRows()
    {
        Stamp();
        Db.Execute($"DELETE FROM \"{HistoryTable}\"");
        using (var space = Open(SpoSchemaMode.CheckOnly))
            Assert.NotNull(space);

        Db.Execute($"DROP TABLE \"{HistoryTable}\"");
        using var again = Open(SpoSchemaMode.CheckOnly);
        Assert.NotNull(again);
    }

    [ConformanceFact]
    public void ApplicationPrefixIsAppliedToTheHistoryTable()
    {
        Stamp("app_");

        Assert.Contains("app_spo_migrations", Db.TableNames());
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
        using var space = Open(SpoSchemaMode.RequireCurrent, prefix: "app_");
        Assert.NotNull(space);
    }

    // The application prefix is an identifier, so a hostile one is refused at activation and nothing is created (D-60).
    [ConformanceFact]
    public void AHostileApplicationPrefixIsRejectedBeforeAnyTableIsCreated()
    {
        var ex = Assert.Throws<SpoModelException>(() => Open(SpoSchemaMode.CreateOrCheck, prefix: "x\"; DROP TABLE \"Visit\"; --"));

        Assert.Equal("SPO1003", ex.Code);
        Assert.Empty(Db.TableNames());
    }
}
