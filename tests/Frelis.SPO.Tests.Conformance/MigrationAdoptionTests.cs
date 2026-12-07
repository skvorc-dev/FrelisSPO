using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Baseline and adoption (D-68, MG-12) and the upgrade lock (MG-07) on a real database. The baseline is the schema of the Visit-only model at
/// version 10; the next release adds Dispatch with migration 11.
/// </summary>
public abstract class MigrationAdoptionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string History = "spo_migrations";
    private const string Foreign = "legacy_version";

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModel Plain(bool withDispatch, SpoSchemaMode mode = SpoSchemaMode.Migrate)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        if (withDispatch)
            builder = builder.AddModule<DispatchModule>();
        return builder.UseSchemaMode(mode).Build(NewProvider());
    }

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    // The release after the baseline: Visit plus Dispatch, with migration 11 creating Dispatch.
    private SpoModel Release(string? baselineSnapshot = null, SpoAdoptionSource? source = null, bool baseline = true)
    {
        var template = Plain(true);
        var table = template.Schema.Tables.Single(t => t.Name == "Dispatch");
        var migration = new SpoMigrationRegistration("app", 11, "AddDispatch", new Ops(m => m.CreateTable(table.Name,
            table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) }), table.PrimaryKey)));
        var builder = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>().UseMigrations([migration]).UseSchemaMode(SpoSchemaMode.Migrate);
        if (baseline)
            builder = builder.UseBaseline(new SpoBaselineRegistration("app", 10, "FromInterim", baselineSnapshot ?? Plain(false).ExportSchemaSnapshot(), source));
        return builder.Build(NewProvider());
    }

    private SpoAdoptionSource Interim(params string[] versions) => new("interim", Foreign,
        reader => reader.ReadText(Db.NativeSql($"SELECT \"version\" FROM \"{Foreign}\"")), versions.Length == 0 ? ["42"] : versions);

    // An existing database: the Visit table (as a CheckOnly user or an interim migrator would have it) and, optionally, a foreign version table.
    private void ExistingDatabase(string? foreignVersion = null)
    {
        Go(Plain(false, SpoSchemaMode.CreateOrCheck));
        if (foreignVersion is not null)
        {
            Db.Execute(Db.Ddl($"CREATE TABLE \"{Foreign}\" (\"version\" TEXT NOT NULL)"));
            Db.Execute($"INSERT INTO \"{Foreign}\" (\"version\") VALUES ('{foreignVersion}')");
        }
    }

    private void Go(SpoModel model) => Db.OpenObjectSpace(model).Dispose();

    private IReadOnlyList<IReadOnlyList<object?>> Rows() =>
        Db.Rows($"SELECT \"stream\", \"version\", \"kind\", \"adopted_from\" FROM \"{History}\" ORDER BY \"version\"");

    private void NothingWritten()
    {
        Assert.DoesNotContain(History, Db.TableNames());
        Assert.DoesNotContain("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AFormerCheckOnlyUserIsAdoptedByTheStructureCheckAloneAndUpgraded()
    {
        ExistingDatabase();

        Go(Release());

        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("adopted", 10L, "structure"), ((string)rows[0][2]!, Convert.ToInt64(rows[0][1]), (string)rows[0][3]!));
        Assert.Equal(("migration", 11L), ((string)rows[1][2]!, Convert.ToInt64(rows[1][1])));
        Assert.Contains("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AnInterimMigratorDatabaseIsAdoptedThenUpgradedAndItsVersionTableIsUntouched()
    {
        ExistingDatabase("42");
        var before = Db.Rows($"SELECT * FROM \"{Foreign}\"");
        var fingerprint = Db.ColumnNames(Foreign);

        Go(Release(source: Interim("41x", "42")));

        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Equal("interim:42", rows[0][3]);
        Assert.Contains("Dispatch", Db.TableNames());
        Assert.Equal(before.Select(r => r[0]), Db.Rows($"SELECT * FROM \"{Foreign}\"").Select(r => r[0]));
        Assert.Equal(fingerprint, Db.ColumnNames(Foreign));
    }

    [ConformanceTheory]
    [InlineData("41")]
    [InlineData("43")]
    [InlineData("")]
    public void AnUnknownForeignVersionFailsClosedWithNothingWritten(string version)
    {
        ExistingDatabase(version);

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Go(Release(source: Interim())));

        Assert.Equal("SPO1060", ex.Code);
        Assert.Equal(SpoMigrationAdoptionKind.UnknownForeignVersion, ex.Kind);
        Assert.Equal(version, ex.ForeignVersion);
        NothingWritten();
        Assert.Equal(version, Db.Scalar($"SELECT \"version\" FROM \"{Foreign}\"")?.ToString());
    }

    [ConformanceFact]
    public void AMissingForeignTableFailsClosedWithNothingWritten()
    {
        ExistingDatabase();

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Go(Release(source: Interim())));

        Assert.Equal("SPO1060", ex.Code);
        Assert.Null(ex.ForeignVersion);
        NothingWritten();
    }

    [ConformanceFact]
    public void AMissingColumnFailsTheAdoptionWithNothingWritten()
    {
        ExistingDatabase("42");
        Db.Execute("ALTER TABLE \"Visit\" DROP COLUMN \"Ends\"");

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Go(Release(source: Interim())));

        Assert.Equal("SPO1059", ex.Code);
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.MismatchKind);
        Assert.Equal(("Visit", "Ends"), (ex.Table, ex.Column));
        NothingWritten();
    }

    [ConformanceFact]
    public void AWrongColumnTypeFailsTheAdoptionWithNothingWritten()
    {
        ExistingDatabase("42");
        Db.Execute("ALTER TABLE \"Visit\" DROP COLUMN \"Planned\"");
        Db.Execute(Db.Ddl("ALTER TABLE \"Visit\" ADD COLUMN \"Planned\" INTEGER"));

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Go(Release(source: Interim())));

        Assert.Equal("SPO1059", ex.Code);
        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, ex.MismatchKind);
        Assert.Equal("Planned", ex.Column);
        NothingWritten();
    }

    [ConformanceFact]
    public void AMissingTableFailsTheAdoptionWithNothingWritten()
    {
        ExistingDatabase();

        // The baseline claims Dispatch already exists at version 10.
        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Go(Release(Plain(true).ExportSchemaSnapshot())));

        Assert.Equal(SpoSchemaMismatchKind.MissingTable, ex.MismatchKind);
        Assert.Equal("Dispatch", ex.Table);
        NothingWritten();
    }

    [ConformanceFact]
    public void ExtraNullableColumnsAndExtraTablesAreTolerated()
    {
        ExistingDatabase("42");
        Db.Execute("ALTER TABLE \"Visit\" ADD COLUMN \"extra\" " + Db.Ddl("TEXT"));

        Go(Release(source: Interim()));

        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void ADatabaseWithTablesButNoBaselineStillFailsAsNotUnderMigrations()
    {
        ExistingDatabase();

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Release(baseline: false)));

        Assert.Equal("SPO1041", ex.Code);
        NothingWritten();
    }

    [ConformanceFact]
    public void AFreshDatabaseIsCreatedFromTheModelAndTheBaselineChangesNothing()
    {
        Go(Release());

        var row = Assert.Single(Rows());
        Assert.Equal("install", row[2]);
        Assert.Contains("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void TwoProcessesAdoptOnlyOnce()
    {
        ExistingDatabase("42");
        var first = Release(source: Interim());
        var second = Release(source: Interim());

        Task.WaitAll(Task.Run(() => Db.ApplyMigrations(first)), Task.Run(() => Db.ApplyMigrations(second)));

        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, r => (string)r[2]! == "adopted");
    }

    [ConformanceFact]
    public void AnExportedSnapshotRegisteredAsTheBaselineAdoptsTheDatabaseItWasExportedFrom()
    {
        var model = Plain(false, SpoSchemaMode.CreateOrCheck);
        Go(model);
        var exported = model.ExportSchemaSnapshot();

        var adopting = new SpoModelBuilder().AddModule<VisitModule>().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseBaseline(new SpoBaselineRegistration("app", 1, "Exported", exported)).Build(NewProvider());
        Go(adopting);

        var row = Assert.Single(Rows());
        Assert.Equal(("adopted", "structure"), ((string)row[2]!, (string)row[3]!));
        Assert.Equal(exported, model.ExportSchemaSnapshot("app"));
    }

    [ConformanceFact]
    public void ExistingCounterAndTypeTablesAreAdoptedWithTheBaselineAndASecondRunChangesNothing()
    {
        // D-175: a hierarchy with sequential numbers created by CreateOrCheck already has FrankenSPO's counter and type tables.
        var model = new SpoModelBuilder().AddModule<HierarchyCounterModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());
        Go(model);
        SpoModel Adopting() => new SpoModelBuilder().AddModule<HierarchyCounterModule>().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseBaseline(new SpoBaselineRegistration("app", 1, "Exported", model.ExportSchemaSnapshot())).Build(NewProvider());

        Go(Adopting());

        IReadOnlyList<(string, long, string, string)> HistoryRows() =>
            [.. Db.Rows($"SELECT \"stream\", \"version\", \"kind\", \"adopted_from\" FROM \"{History}\" ORDER BY \"stream\"")
                .Select(static r => ((string)r[0]!, Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture), (string)r[2]!, (string)r[3]!))];
        Assert.Equal([("app", 1L, "adopted", "structure"), ("frankenspo", 1L, "adopted", "structure"), ("frankenspo-types", 1L, "adopted", "structure")], HistoryRows());
        var before = HistoryRows();
        Go(Adopting());
        Assert.Equal(before, HistoryRows());
    }

    [ConformanceFact]
    public void AdoptIsTheExplicitFormAndNeedsABaseline()
    {
        ExistingDatabase();

        Assert.Throws<InvalidOperationException>(() => Db.Adopt(Release(baseline: false)));
        NothingWritten();

        Db.Adopt(Release());
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void AnUpgradeThatCannotGetTheLockFailsWithItsCodeAndChangesNothing()
    {
        ExistingDatabase();
        using (Db.HoldMigrationLock())
        {
            var ex = Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(Release()));

            Assert.Equal("SPO1057", ex.Code);
            Assert.Equal(SpoMigrationRunKind.LockNotAcquired, ex.Kind);
        }
        NothingWritten();
    }
}
