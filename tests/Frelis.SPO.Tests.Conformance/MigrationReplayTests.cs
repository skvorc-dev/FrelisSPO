using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The squash point and the replay-equals-create helper (migrations.md, Fresh installs; MG-08). Visit is the application's first release;
/// Dispatch is added by a migration.
/// </summary>
public abstract class MigrationReplayTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Reg(long version, Action<SpoMigrationBuilder> up) =>
        new("app", version, $"M{version}", new Ops(up), null, false);

    private SpoModel Model(bool withDispatch, SpoSchemaMode mode = SpoSchemaMode.Migrate, int? squash = null, params SpoMigrationRegistration[] migrations)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        if (withDispatch)
            builder = builder.AddModule<DispatchModule>();
        builder = builder.UseMigrations(migrations).UseSchemaMode(mode);
        if (squash is { } oldest)
            builder = builder.UseSquashPoint("app", oldest);
        return builder.Build(NewProvider());
    }

    // A migration that creates one of the model's tables, written from the model's own table, minus the columns the test leaves out.
    private static Action<SpoMigrationBuilder> CreateTable(SpoModel model, string name, Func<SpoMigrationColumn, bool>? keep = null) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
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

    // A provider that owns its connection source takes no connection string (PostgreSQL); the others take the test database's.
    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private void Go(SpoModel model) => Db.OpenObjectSpace(model).Dispose();

    private IReadOnlyList<IReadOnlyList<object?>> Rows() =>
        Db.Rows("SELECT \"stream\", \"version\", \"kind\" FROM \"spo_migrations\" ORDER BY \"version\"");

    [ConformanceFact]
    public void AMigrationSetThatBuildsTheModelReplaysToIt()
    {
        var plain = Model(true);
        // The history builds the whole model from empty: Visit in release 1, Dispatch in release 2.
        var model = Model(true, SpoSchemaMode.Migrate, null, Reg(1, CreateTable(plain, "Visit")), Reg(2, CreateTable(plain, "Dispatch")));

        SpoMigrationVerifier.ReplayMatchesModel(model, Source);

        Assert.Contains("Visit", Db.TableNames());
        Assert.Contains("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AMigrationThatLeavesOutAColumnFailsWithTheDifferenceListed()
    {
        var plain = Model(true);
        var model = Model(true, SpoSchemaMode.Migrate, null,
            Reg(1, CreateTable(plain, "Visit")), Reg(2, CreateTable(plain, "Dispatch", c => c.Name != "Due")));

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(model, Source));

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Dispatch", "Due")], ex.Differences);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void ReplayNeedsAnEmptyDatabase()
    {
        // Visit is already in the database, so the replay cannot start from empty.
        new SpoModelBuilder().AddModule<VisitModule>().Build(NewProvider()).OpenObjectSpace(Db).Dispose();
        var model = Model(false);

        Assert.Throws<InvalidOperationException>(() => SpoMigrationVerifier.ReplayMatchesModel(model, Source));
    }

    [ConformanceFact]
    public void ADatabaseBelowTheSquashPointFailsClosedWithNothingWritten()
    {
        // The application's first release: Visit only, installed at version 0.
        Go(Model(false));
        var plain = Model(true);
        var squashed = () => Model(true, SpoSchemaMode.Migrate, 2,
            Reg(1, CreateTable(plain, "Dispatch")),
            Reg(2, m => m.AddColumn("Visit", new SpoMigrationColumn("Note", SpoStorageType.String, true))));
        var before = Db.SchemaFingerprint();

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(squashed()));

        Assert.Equal(("SPO1066", SpoMigrationStateKind.BelowOldestSupported), (ex.Code, ex.Kind));
        Assert.Equal((0L, 2L), (ex.Version, ex.OldestSupported));
        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.Equal("0", Convert.ToString(Rows()[0][1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Single(Rows());

        // RequireCurrent refuses the same database with the same code, and the status reports the state without changing anything.
        var current = Assert.Throws<SpoMigrationStateException>(() => Go(Model(true, SpoSchemaMode.RequireCurrent, 2,
            Reg(1, CreateTable(plain, "Dispatch")),
            Reg(2, m => m.AddColumn("Visit", new SpoMigrationColumn("Note", SpoStorageType.String, true))))));
        Assert.Equal("SPO1066", current.Code);
        Assert.Equal(SpoMigrationState.BelowOldestSupported, squashed().GetMigrationStatus(Source).State);
        Assert.Equal(before, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void ASquashPointAboveTheLatestMigrationIsRefusedAtBuild()
    {
        var plain = Model(true);
        Assert.Throws<InvalidOperationException>(() => Model(true, SpoSchemaMode.Migrate, 3, Reg(1, CreateTable(plain, "Dispatch")), Reg(2, m => { })));
    }

    [ConformanceFact]
    public void AStreamWithASquashPointIsNotReplayedFromEmpty()
    {
        var plain = Model(true);
        var model = Model(true, SpoSchemaMode.Migrate, 2, Reg(1, CreateTable(plain, "Dispatch")), Reg(2, m => { }));

        Assert.Throws<InvalidOperationException>(() => SpoMigrationVerifier.ReplayMatchesModel(model, Source));
        Assert.Empty(Db.TableNames());
    }
}
