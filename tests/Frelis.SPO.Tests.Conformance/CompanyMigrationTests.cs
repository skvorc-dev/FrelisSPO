using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The first release of the company-mode model: customers, countries and tags; orders and branches come in the second.</summary>
public sealed class CompanyFirstReleaseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, CoTag.SpoMetadata];
}

/// <summary>A first release that already has the counter table: everything but branches, which come in the second.</summary>
public sealed class CompanyCounterFirstReleaseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, CoTag.SpoMetadata, CoOrder.SpoMetadata];
}

/// <summary>
/// Migrations of a model in company mode (card P1.F10.5b, first part; D-88, D-156, D-157): the scaffolder writes the company shape of
/// every company-owned table it creates, the counter table is created with the company column, the database the migrations build
/// refuses a reference across companies, and replay equals create. Marking or unmarking a class that has a table is in
/// <see cref="CompanySwitchTests"/>.
/// </summary>
public abstract class CompanyMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000cb");

    /// <summary>Replays scaffolded operations through the public builder, as the scaffolded class does, with the tenant filled in.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropTable => m.DropTable(o.Table),
                    SpoMigrationOperationKind.EnableTenantMode => m.EnableTenantMode(TenantA, o.Name!, o.Tables),
                    SpoMigrationOperationKind.EnableCompanyMode => m.EnableCompanyMode(o.Name!),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private static SpoModelBuilder Full(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<CompanySchemaModule>().UseCompanyMode();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    private static SpoModelBuilder First(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<CompanyFirstReleaseModule>().UseCompanyMode();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private void ReplayMatchesModel(SpoModel model) =>
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    // SQLite enforces foreign keys only when the connection switches them on; a raw connection of the tests does not.
    private void Run(string sql) => Db.Execute((NewProvider().Name == "SQLite" ? "PRAGMA foreign_keys = ON; " : string.Empty) + sql);

    private string Hidden(bool tenantMode, Guid company) =>
        (tenantMode ? Db.GuidLiteral(TenantA) + ", " : string.Empty) + Db.GuidLiteral(company);

    private static string Columns(bool tenantMode) => tenantMode ? "\"TenantId\", \"CompanyId\"" : "\"CompanyId\"";

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModelInCompanyModeIsCreatedByItsFirstMigrationAndReplaysToTheModel(bool tenantMode)
    {
        // The first migration of a tenant-mode model creates the tables without the tenant column and turns tenant mode on last
        // (card P1.F10.3b-1), which leads every key and index of the company shape with the tenant column.
        var first = Scaffold(Full(tenantMode), null, 1);
        var order = first.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "CoOrder");
        Assert.Equal("CompanyId", order.Columns[0].Name);
        Assert.Equal(["Id"], order.KeyColumns);
        Assert.Equal(["CompanyId", "Id"], Assert.Single(order.UniqueKeys));
        var customer = Assert.Single(order.ForeignKeys);
        Assert.Equal(["CompanyId", "Customer"], customer.Columns);
        Assert.Equal(["CompanyId", "Id"], customer.ReferencedColumns);
        Assert.Contains("uniqueKeys: [", first.MigrationCode, StringComparison.Ordinal);
        Assert.Equal(tenantMode, first.Operations[^1].Kind == SpoMigrationOperationKind.EnableTenantMode);

        ReplayMatchesModel(Migrating(Full(tenantMode), Registration(first, 1)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnedTablesAddedByALaterMigrationHaveTheCompanyShapeAndReplayToTheModel(bool tenantMode)
    {
        var first = Scaffold(First(tenantMode), null, 1);
        var second = Scaffold(Full(tenantMode), first.Snapshot, 2);
        Assert.Equal(["CoOrder", "CoBranch"], second.Operations.Where(static o => o.Kind == SpoMigrationOperationKind.CreateTable).Select(static o => o.Table));
        // A reference from an owned class to a shared one keeps the plain key; its one-to-one index is unique per company.
        var branch = second.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "CoBranch");
        string[] tenant = tenantMode ? ["TenantId"] : [];
        Assert.Equal([.. tenant, "Country"], Assert.Single(branch.ForeignKeys).Columns);
        Assert.Equal([.. tenant, "Id"], Assert.Single(branch.ForeignKeys).ReferencedColumns);
        Assert.Contains(second.Operations, o => o.Kind == SpoMigrationOperationKind.CreateUniqueIndex && o.Table == "CoBranch"
            && o.KeyColumns.SequenceEqual([.. tenant, "CompanyId", "Country"]));

        ReplayMatchesModel(Migrating(Full(tenantMode), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMigratedDatabaseRefusesAReferenceAcrossCompaniesAndKeepsNumbersUniquePerCompany(bool tenantMode)
    {
        var first = Scaffold(Full(tenantMode), null, 1);
        Db.ApplyMigrations(Migrating(Full(tenantMode), Registration(first, 1)));
        Assert.Contains("CompanyId", Db.ColumnNames("spo_sequence"));

        Run($"INSERT INTO \"CoCustomer\" ({Columns(tenantMode)}, \"Id\", \"Code\") VALUES ({Hidden(tenantMode, CompanyA)}, 1, 'A-1')");
        Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyA)}, 1, 1, 1)");
        var error = Assert.ThrowsAny<Exception>(() =>
            Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyB)}, 2, 1, 1)"));
        Assert.Contains("foreign key", error.Message, StringComparison.OrdinalIgnoreCase);

        // The unique index of the number leads with the company: the same number in another company is allowed.
        Run($"INSERT INTO \"CoCustomer\" ({Columns(tenantMode)}, \"Id\", \"Code\") VALUES ({Hidden(tenantMode, CompanyB)}, 2, 'A-1')");
        Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyB)}, 2, 2, 1)");
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"CoOrder\" WHERE \"Number\" = 1"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void DroppingAnOwnedTableIsScaffoldedAndReplaysToTheModel()
    {
        var first = Scaffold(Full(tenantMode: false), null, 1);
        var second = Scaffold(First(tenantMode: false), first.Snapshot, 2);
        Assert.Equal(["CoBranch", "CoOrder"], second.Operations.Where(static o => o.Kind == SpoMigrationOperationKind.DropTable).Select(static o => o.Table).Order(StringComparer.Ordinal));

        ReplayMatchesModel(Migrating(First(tenantMode: false), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceFact]
    public void TurningCompanyModeOnOnceTheCounterTableExistsIsScaffolded()
    {
        var plain = () => new SpoModelBuilder().AddModule<CompanySchemaTestsPlainModule>();
        var first = Scaffold(plain(), null, 1);
        var scaffold = () => SpoMigrationScaffolder.Scaffold(plain().UseCompanyMode().Define(), NewProvider(), first.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });
        Assert.Equal(SpoMigrationOperationKind.EnableCompanyMode, Assert.Single(scaffold().Operations).Kind);
    }

    [ConformanceFact]
    public void TurningCompanyModeOnWithoutACounterTableIsScaffolded()
    {
        var countries = () => new SpoModelBuilder().AddModule<CompanyCountryOnlyModule>();
        var first = Scaffold(countries(), null, 1);
        var second = Scaffold(First(tenantMode: false), first.Snapshot, 2);
        Assert.Contains("\"companyMode\":true", second.Snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("companyMode", first.Snapshot, StringComparison.Ordinal);

        ReplayMatchesModel(Migrating(First(tenantMode: false), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceFact]
    public void CompanyModeWithAModuleStreamBaselineIsRefusedForNow()
    {
        // Module migrations run since card P1.F9.12 (CompanyModuleStreamTests).
        // Card P1.F10.21: the application's baseline is allowed; a module's stays refused (card P1.F10.18).
        var snapshot = new SpoModelBuilder().AddModule<CompanyCountryOnlyModule>().Build(NewProvider()).ExportSchemaSnapshot();
        var baseline = Full(tenantMode: false).UseBaseline(new SpoBaselineRegistration("module", 1, "Exported", snapshot));
        Assert.Equal(SpoModelException.CompanyModeIncomplete, Assert.Throws<SpoModelException>(() => baseline.Build(NewProvider())).Code);
    }

    // Card P1.F10.21: a database created from the first release by CreateOrCheck, before the application had any migration.
    private void CreatedBeforeMigrations(bool tenantMode)
    {
        var model = First(tenantMode).UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
    }

    // The baseline exported from the first release, and migration 2 scaffolded from it to the full model.
    private SpoModel AdoptingRelease(bool tenantMode, bool baselineTenantMode)
    {
        var exported = First(baselineTenantMode).Build(NewProvider()).ExportSchemaSnapshot();
        var second = Scaffold(Full(tenantMode), exported, 2);
        return Full(tenantMode).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(second, 2)])
            .UseBaseline(new SpoBaselineRegistration("app", 1, "BeforeMigrations", exported)).Build(NewProvider());
    }

    private IReadOnlyList<(string Stream, long Version, string Kind)> HistoryRows() =>
        [.. Db.Rows("SELECT \"stream\", \"version\", \"kind\" FROM \"spo_migrations\" ORDER BY \"stream\", \"version\"")
            .Select(static r => ((string)r[0]!, Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture), (string)r[2]!))];

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportedSnapshotCarriesTheModesAndAnUnchangedModelScaffoldsNoMigration(bool tenantMode)
    {
        var exported = Full(tenantMode).Build(NewProvider()).ExportSchemaSnapshot();
        Assert.Contains("\"companyMode\":true", exported, StringComparison.Ordinal);
        Assert.Equal(tenantMode, exported.Contains("\"tenantMode\":true", StringComparison.Ordinal));

        var result = Scaffold(Full(tenantMode), exported, 2);
        Assert.Empty(result.Operations);
        Assert.Equal(string.Empty, result.MigrationCode);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADatabaseCreatedBeforeMigrationsIsAdoptedByTheBaselineAndUpgradedThenASecondRunChangesNothing(bool tenantMode)
    {
        CreatedBeforeMigrations(tenantMode);
        Run($"INSERT INTO \"CoCustomer\" ({Columns(tenantMode)}, \"Id\", \"Code\") VALUES ({Hidden(tenantMode, CompanyA)}, 1, 'A-1')");
        var release = AdoptingRelease(tenantMode, tenantMode);

        Db.ApplyMigrations(release);

        // Frelis SPO's own stream creates the counter table the full model needs; the application's baseline is adopted, then migration 2.
        Assert.Equal([("app", 1L, "adopted"), ("app", 2L, "migration"), ("frelis-spo", 1L, "migration")], HistoryRows());
        Assert.Contains("CoOrder", Db.TableNames());
        Assert.Contains("CompanyId", Db.ColumnNames("spo_sequence"));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"CoCustomer\""), System.Globalization.CultureInfo.InvariantCulture));
        // The upgraded database has the company shape: a reference across companies is refused.
        var error = Assert.ThrowsAny<Exception>(() =>
            Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyB)}, 1, 1, 1)"));
        Assert.Contains("foreign key", error.Message, StringComparison.OrdinalIgnoreCase);

        Db.ApplyMigrations(AdoptingRelease(tenantMode, tenantMode));
        Assert.Equal(3, HistoryRows().Count);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFreshDatabaseIsCreatedFromTheModelAndStampedWithTheBaselineThenASecondRunChangesNothing(bool tenantMode)
    {
        Db.ApplyMigrations(AdoptingRelease(tenantMode, tenantMode));

        Assert.All(HistoryRows(), static row => Assert.Equal("install", row.Kind));
        Assert.Contains(("app", 2L, "install"), HistoryRows());
        Assert.Contains("CoOrder", Db.TableNames());

        var before = HistoryRows();
        Db.ApplyMigrations(AdoptingRelease(tenantMode, tenantMode));
        Assert.Equal(before, HistoryRows());
    }

    // D-175: a first release with a sequential number, created by CreateOrCheck: the counter table exists before any migration.
    private void CreatedWithCounterBeforeMigrations(bool tenantMode)
    {
        var model = CounterFirst(tenantMode).UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
    }

    private static SpoModelBuilder CounterFirst(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<CompanyCounterFirstReleaseModule>().UseCompanyMode();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    // The baseline exported from that release, and migration 2 scaffolded from it to the full model (it adds branches).
    private SpoModel CounterAdoptingRelease(bool tenantMode)
    {
        var exported = CounterFirst(tenantMode).Build(NewProvider()).ExportSchemaSnapshot();
        var second = Scaffold(Full(tenantMode), exported, 2);
        return Full(tenantMode).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(second, 2)])
            .UseBaseline(new SpoBaselineRegistration("app", 1, "BeforeMigrations", exported)).Build(NewProvider());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExistingCounterTableIsAdoptedWithTheBaselineThenALaterMigrationRunsAndASecondRunChangesNothing(bool tenantMode)
    {
        CreatedWithCounterBeforeMigrations(tenantMode);
        Assert.Contains("spo_sequence", Db.TableNames());

        Db.ApplyMigrations(CounterAdoptingRelease(tenantMode));

        // Frelis SPO's own stream is adopted with the application's baseline, so its migration does not create the table again.
        Assert.Equal([("app", 1L, "adopted"), ("app", 2L, "migration"), ("frelis-spo", 1L, "adopted")], HistoryRows());
        Assert.Contains("CoBranch", Db.TableNames());

        var before = HistoryRows();
        Db.ApplyMigrations(CounterAdoptingRelease(tenantMode));
        Assert.Equal(before, HistoryRows());
    }

    [ConformanceFact]
    public void ACounterTableOfAnotherShapeIsRefusedWithTheBaselinesDifferencesAndNothingStamped()
    {
        CreatedWithCounterBeforeMigrations(tenantMode: false);
        Db.Execute("ALTER TABLE \"CoCountry\" DROP COLUMN \"Name\"");
        Db.Execute("ALTER TABLE \"spo_sequence\" DROP COLUMN \"next_value\"");

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Db.ApplyMigrations(CounterAdoptingRelease(tenantMode: false)));

        Assert.Equal(SpoMigrationAdoptionException.MismatchCode, ex.Code);
        // The baseline's difference comes first; the counter table's is named in the same refusal.
        Assert.Equal(("CoCountry", "Name"), (ex.Table, ex.Column));
        Assert.Contains("next_value", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
        Assert.DoesNotContain("CoBranch", Db.TableNames());
    }

    [ConformanceFact]
    public void ACounterTableOfAnotherShapeIsRefusedEvenWhenTheBaselineMatches()
    {
        CreatedWithCounterBeforeMigrations(tenantMode: true);
        Db.Execute("ALTER TABLE \"spo_sequence\" DROP COLUMN \"next_value\"");

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Db.ApplyMigrations(CounterAdoptingRelease(tenantMode: true)));

        Assert.Equal(SpoMigrationAdoptionException.MismatchCode, ex.Code);
        Assert.Equal("frelis-spo", ex.Stream);
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.MismatchKind);
        Assert.Equal(("spo_sequence", "next_value"), (ex.Table, ex.Column));
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
        Assert.DoesNotContain("CoBranch", Db.TableNames());
    }

    // Card P1.F14.20: a database at head, made from the full model and adopted by its own snapshot as the baseline, so nothing is pending.
    private SpoModel AdoptingAtHead(bool tenantMode)
    {
        var exported = Full(tenantMode).Build(NewProvider()).ExportSchemaSnapshot();
        return Full(tenantMode).UseSchemaMode(SpoSchemaMode.Migrate).UseBaseline(new SpoBaselineRegistration("app", 1, "AtHead", exported)).Build(NewProvider());
    }

    private void CreatedAtHead(bool tenantMode)
    {
        var model = Full(tenantMode).UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADatabaseAtHeadWithItsCompositeForeignKeysIsAdopted(bool tenantMode)
    {
        CreatedAtHead(tenantMode);

        Db.ApplyMigrations(AdoptingAtHead(tenantMode));

        Assert.Contains(("app", 1L, "adopted"), HistoryRows());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADatabaseAtHeadThatLacksACompositeForeignKeyIsRefusedAndNothingStamped(bool tenantMode)
    {
        CreatedAtHead(tenantMode);
        Db.DropForeignKeys("CoOrder");

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Db.ApplyMigrations(AdoptingAtHead(tenantMode)));

        Assert.Contains(ex.Differences, static d => d.Kind == SpoSchemaMismatchKind.ForeignKeyMissing && d.Table == "CoOrder");
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
    }

    [ConformanceFact]
    public void ADatabaseThatDoesNotMatchTheBaselineIsRefusedNamingTheDifferenceWithNothingStamped()
    {
        // The database has the company shape without the tenant column; the baseline says tenant mode.
        CreatedBeforeMigrations(tenantMode: false);

        var ex = Assert.Throws<SpoMigrationAdoptionException>(() => Db.ApplyMigrations(AdoptingRelease(tenantMode: true, baselineTenantMode: true)));

        Assert.Equal(SpoMigrationAdoptionException.MismatchCode, ex.Code);
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.MismatchKind);
        Assert.Equal("TenantId", ex.Column);
        Assert.Contains("TenantId", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
        Assert.DoesNotContain("CoOrder", Db.TableNames());
    }
}

/// <summary>The shared class alone: a model with no company-owned class and no counter table.</summary>
public sealed class CompanyCountryOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoCountry.SpoMetadata];
}

/// <summary>The classes of <see cref="CompanySchemaModule"/>, none of them company-owned (as another assembly would declare them).</summary>
public sealed class CompanySchemaTestsPlainModule : ISpoModule
{
    private static EntityMetadata Shared(EntityMetadata owned) =>
        new(owned.Id, owned.ClrName, owned.Properties, owned.CreateInstance, owned.TableName, owned.BaseObject, owned.TablePrefix)
        {
            Associations = owned.Associations,
            Indexes = owned.Indexes,
        };

    public IEnumerable<EntityMetadata> Entities =>
        [Shared(CoCustomer.SpoMetadata), CoCountry.SpoMetadata, Shared(CoTag.SpoMetadata), Shared(CoOrder.SpoMetadata), Shared(CoBranch.SpoMetadata)];
}
