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
