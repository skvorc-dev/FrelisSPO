using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A view that reads a class whose ownership and tenant column a switch changes.</summary>
[SpoView("9c2e7b14-5d0a-4e63-a1f8-3b6c90d2e511")]
public partial class CoCustomerView : SPOBaseView<int>, ISpoView<CoCustomerView>
{
    public partial string Code { get; init; }

    public static IQueryable<CoCustomerView> Define(ISpoViewSource s) =>
        s.Query<CoCustomer>().Select(c => new CoCustomerView { Id = c.Id, Code = c.Code });
}

/// <summary><see cref="CompanySchemaModule"/> with <see cref="CoCustomerView"/>.</summary>
public sealed class CompanyViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new CompanySchemaModule().Entities;

    public IEnumerable<ViewMetadata> Views => [CoCustomerView.SpoMetadata];
}

/// <summary>The same view over the classes while none is company-owned.</summary>
public sealed class CompanyPlainViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new CompanySchemaTestsPlainModule().Entities;

    public IEnumerable<ViewMetadata> Views => [CoCustomerView.SpoMetadata];
}

/// <summary>
/// Migrations that mark and unmark company-owned classes that have rows (cards P1.F10.5c-1 and P1.F10.5c-2, D-159): every existing row
/// gets the given company, keys, references and indexes are rebuilt in the company shape, counters move to the company or merge at their
/// highest number, a failed check rolls everything back, and replay equals create. Rows are written by raw SQL.
/// </summary>
public abstract class CompanySwitchTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000cb");
    private static readonly Guid OrderEntity = CoOrder.SpoMetadata.Id.Value;

    /// <summary>Replays scaffolded operations through the public builder, as the scaffolded class does, with tenant and company filled in.</summary>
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
                    SpoMigrationOperationKind.CreateView => m.CreateView(o.Table, o.Sql!),
                    SpoMigrationOperationKind.DropView => m.DropView(o.Table),
                    SpoMigrationOperationKind.EnableTenantMode => m.EnableTenantMode(TenantA, o.Name!, o.Tables),
                    SpoMigrationOperationKind.MarkCompanyOwned => m.MarkCompanyOwned(CompanyA, o.Name!, o.Tables, o.Links, o.EntityIds),
                    SpoMigrationOperationKind.UnmarkCompanyOwned => m.UnmarkCompanyOwned(o.Name!, o.Tables, o.Links, o.EntityIds),
                    SpoMigrationOperationKind.EnableCompanyMode => m.EnableCompanyMode(o.Name!),
                    SpoMigrationOperationKind.DisableCompanyMode => m.DisableCompanyMode(o.Name!),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private static SpoModelBuilder Owned(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<CompanySchemaModule>().UseCompanyMode();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    // The same classes, none company-owned, in a model without company mode.
    private static SpoModelBuilder Shared(bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<CompanySchemaTestsPlainModule>();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    // Orders and branches company-owned, customers and tags shared: an owned class that refers to one the next release marks.
    private static SpoModelBuilder OrdersOwned() => new SpoModelBuilder().AddModule<CompanyOrdersOwnedModule>().UseCompanyMode();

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

    // The structure only: an ObjectSpace of company mode needs companies in its context, which this card does not use.
    private void CheckOnly(SpoModelBuilder builder)
    {
        using var connection = OpenConnection();
        connection.EnsureSchema(builder.Build(NewProvider()).Schema, SpoSchemaMode.CheckOnly);
    }

    private void ReplayMatchesModel(SpoModel model) =>
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    // SQLite enforces foreign keys only when the connection switches them on; a raw connection of the tests does not.
    private void Run(string sql) => Db.Execute((NewProvider().Name == "SQLite" ? "PRAGMA foreign_keys = ON; " : string.Empty) + sql);

    // The hidden columns in front of the values of a row: the tenant when there is one, and the company when there is one.
    private string Hidden(bool tenantMode, Guid? company) =>
        string.Concat(new[] { tenantMode ? Db.GuidLiteral(TenantA) : null, company is { } c ? Db.GuidLiteral(c) : null }.OfType<string>().Select(static v => v + ", "));

    private static string Columns(bool tenantMode, bool company) =>
        string.Concat(new[] { tenantMode ? "\"TenantId\"" : null, company ? "\"CompanyId\"" : null }.OfType<string>().Select(static v => v + ", "));

    private long InCompany(string table, Guid company) => Scalar($"SELECT count(*) FROM \"{table}\" WHERE \"CompanyId\" = {Db.GuidLiteral(company)}");

    private long Count(string table) => Scalar($"SELECT count(*) FROM \"{table}\"");

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkingClassesWithRowsGivesEveryRowTheCompanyAndRebuildsTheCompanyShape(bool tenantMode)
    {
        var first = Scaffold(Shared(tenantMode), null, 1);
        Db.ApplyMigrations(Migrating(Shared(tenantMode), Registration(first, 1)));
        string H() => Hidden(tenantMode, null);
        string C() => Columns(tenantMode, false);
        Run($"""
            INSERT INTO "CoCountry" ({C()}"Id", "Name") VALUES ({H()}1, 'Land');
            INSERT INTO "CoCustomer" ({C()}"Id", "Code", "Parent", "Country") VALUES ({H()}1, 'C-1', NULL, 1);
            INSERT INTO "CoCustomer" ({C()}"Id", "Code", "Parent", "Country") VALUES ({H()}2, 'C-2', 1, 1);
            INSERT INTO "CoTag" ({C()}"Id", "Name") VALUES ({H()}'t1', 'Tag');
            INSERT INTO "CoCustomerTags" ({C()}"CoCustomer", "CoTag") VALUES ({H()}1, 't1');
            INSERT INTO "CoOrder" ({C()}"Id", "Customer", "Number") VALUES ({H()}1, 2, 1);
            INSERT INTO "CoBranch" ({C()}"Id", "Country") VALUES ({H()}1, 1);
            INSERT INTO "spo_sequence" ({C()}"entity_id", "field_no", "series_key", "next_value") VALUES ({H()}{Db.GuidLiteral(OrderEntity)}, 2, '', 2);
            """);

        // The counter table gets its company column first, then the classes are marked (D-159); the company is filled in by Replay.
        var second = Scaffold(Owned(tenantMode), first.Snapshot, 2);
        Assert.Equal([SpoMigrationOperationKind.EnableCompanyMode, SpoMigrationOperationKind.MarkCompanyOwned], second.Operations.Select(static o => o.Kind));
        var mark = second.Operations[^1];
        Assert.Equal(["CoCustomer", "CoTag", "CoOrder", "CoBranch"], mark.Tables);
        Assert.Equal(["CoCustomerTags"], mark.Links);
        Assert.Equal([OrderEntity], mark.EntityIds);
        Assert.Contains("#error", second.MigrationCode, StringComparison.Ordinal);
        Assert.False(second.LosesData);

        Db.ApplyMigrations(Migrating(Owned(tenantMode), Registration(first, 1), Registration(second, 2)));

        CheckOnly(Owned(tenantMode));
        foreach (var (table, rows) in new[] { ("CoCustomer", 2L), ("CoTag", 1L), ("CoCustomerTags", 1L), ("CoOrder", 1L), ("CoBranch", 1L) })
        {
            Assert.Equal(rows, Count(table));
            Assert.Equal(rows, InCompany(table, CompanyA));
        }
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("CoCountry"));
        Assert.Equal(1L, Scalar($"SELECT count(*) FROM \"spo_sequence\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyA)} AND \"next_value\" = 2"));
        Assert.Equal(1L, Scalar("SELECT \"Parent\" FROM \"CoCustomer\" WHERE \"Id\" = 2"));

        // The database now refuses a reference across companies.
        var error = Assert.ThrowsAny<Exception>(() => Run(
            $"INSERT INTO \"CoOrder\" ({Columns(tenantMode, true)}\"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyB)}2, 1, 2)"));
        Assert.Contains("foreign key", error.Message, StringComparison.OrdinalIgnoreCase);

    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnmarkingMergesEachCounterSeriesAtItsHighestNumberAndDropsTheCompany(bool tenantMode)
    {
        var first = Scaffold(Owned(tenantMode), null, 1);
        Db.ApplyMigrations(Migrating(Owned(tenantMode), Registration(first, 1)));
        InstallTwoCompanies(tenantMode, secondNumber: 2);

        // The classes are unmarked first, then the counter table loses its company column; both lose data.
        var second = Scaffold(Shared(tenantMode), first.Snapshot, 2);
        Assert.Equal([SpoMigrationOperationKind.UnmarkCompanyOwned, SpoMigrationOperationKind.DisableCompanyMode], second.Operations.Select(static o => o.Kind));
        Assert.Equal(["CoCustomerTags"], second.Operations[0].Links);
        Assert.True(second.LosesData);

        Db.ApplyMigrations(Migrating(Shared(tenantMode), Registration(first, 1), Registration(second, 2)));

        CheckOnly(Shared(tenantMode));
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("CoCustomer"));
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("spo_sequence"));
        Assert.Equal((2L, 2L, 1L), (Count("CoCustomer"), Count("CoOrder"), Count("CoCustomerTags")));
        // One series per entity, field and key, at the highest next number of the two companies: no number is given twice.
        Assert.Equal((1L, 3L), (Count("spo_sequence"), Scalar("SELECT \"next_value\" FROM \"spo_sequence\"")));

    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AViewOfAMarkedClassIsWrittenAgainWhenItIsMarkedAndUnmarked(bool tenantMode)
    {
        SpoModelBuilder Views(bool owned)
        {
            var builder = owned
                ? new SpoModelBuilder().AddModule<CompanyViewModule>().UseCompanyMode()
                : new SpoModelBuilder().AddModule<CompanyPlainViewModule>();
            return tenantMode ? builder.UseTenantMode() : builder;
        }

        var first = Scaffold(Views(owned: false), null, 1);
        Db.ApplyMigrations(Migrating(Views(owned: false), Registration(first, 1)));
        Run($"""INSERT INTO "CoCustomer" ({Columns(tenantMode, false)}"Id", "Code") VALUES ({Hidden(tenantMode, null)}1, 'C-1')""");

        var second = Scaffold(Views(owned: true), first.Snapshot, 2);
        Db.ApplyMigrations(Migrating(Views(owned: true), Registration(first, 1), Registration(second, 2)));
        CheckOnly(Views(owned: true));
        Assert.Equal(1L, Count("v_CoCustomerView"));

        var third = Scaffold(Views(owned: false), second.Snapshot, 3);
        Db.ApplyMigrations(Migrating(Views(owned: false), Registration(first, 1), Registration(second, 2), Registration(third, 3)));
        CheckOnly(Views(owned: false));
        Assert.Equal(1L, Count("v_CoCustomerView"));
    }

    [ConformanceFact]
    public void UnmarkingIsRefusedWhenTwoCompaniesUsedTheSameNumberAndNothingChanges()
    {
        var first = Scaffold(Owned(tenantMode: false), null, 1);
        Db.ApplyMigrations(Migrating(Owned(tenantMode: false), Registration(first, 1)));
        InstallTwoCompanies(tenantMode: false, secondNumber: 1);
        var second = Scaffold(Shared(tenantMode: false), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(Shared(tenantMode: false), Registration(first, 1), Registration(second, 2))));

        var cause = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationFailureKind.TableNotConvertible, SpoMigrationOperationException.TableNotConvertibleCode), (cause.Kind, cause.Code));
        Assert.Contains("CoOrder", cause.Message, StringComparison.Ordinal);
        Assert.Contains("CompanyId", Db.ColumnNames("CoOrder"));
        Assert.Equal(2L, Count("spo_sequence"));
        CheckOnly(Owned(tenantMode: false));
    }

    [ConformanceFact]
    public void AnOwnedTableThatRefersToAMarkedClassIsRebuiltAndARowOfAnotherCompanyRollsEverythingBack()
    {
        var first = Scaffold(OrdersOwned(), null, 1);
        Db.ApplyMigrations(Migrating(OrdersOwned(), Registration(first, 1)));
        Run($"""
            INSERT INTO "CoCustomer" ("Id", "Code") VALUES (1, 'C-1');
            INSERT INTO "CoOrder" ("CompanyId", "Id", "Customer", "Number") VALUES ({Db.GuidLiteral(CompanyA)}, 1, 1, 1);
            INSERT INTO "CoOrder" ("CompanyId", "Id", "Customer", "Number") VALUES ({Db.GuidLiteral(CompanyB)}, 2, 1, 2);
            """);
        var second = Scaffold(Owned(tenantMode: false), first.Snapshot, 2);
        Assert.Equal(["CoCustomer", "CoTag"], Assert.Single(second.Operations).Tables);

        // Order 2 belongs to company B, its customer becomes company A's: the reference breaks, and nothing is changed.
        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(Owned(tenantMode: false), Registration(first, 1), Registration(second, 2))));
        Assert.Equal(SpoMigrationOperationFailureKind.ForeignKeysViolated, Assert.IsType<SpoMigrationOperationException>(error.InnerException).Kind);
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("CoCustomer"));
        CheckOnly(OrdersOwned());

        Db.Execute("DELETE FROM \"CoOrder\" WHERE \"Id\" = 2");
        Db.ApplyMigrations(Migrating(Owned(tenantMode: false), Registration(first, 1), Registration(second, 2)));
        CheckOnly(Owned(tenantMode: false));
        Assert.Equal(1L, InCompany("CoCustomer", CompanyA));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModelThatMarkedItsClassesReplaysToTheModel(bool tenantMode)
    {
        var first = Scaffold(Shared(tenantMode), null, 1);
        var second = Scaffold(Owned(tenantMode), first.Snapshot, 2);

        // On a fresh database the counter table is created in the model's shape, so turning its column on finds it there.
        ReplayMatchesModel(Migrating(Owned(tenantMode), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModelThatMarkedAndThenUnmarkedItsClassesReplaysToTheModel(bool tenantMode)
    {
        var first = Scaffold(Shared(tenantMode), null, 1);
        var second = Scaffold(Owned(tenantMode), first.Snapshot, 2);
        var third = Scaffold(Shared(tenantMode), second.Snapshot, 3);

        ReplayMatchesModel(Migrating(Shared(tenantMode), Registration(first, 1), Registration(second, 2), Registration(third, 3)));
    }

    [ConformanceFact]
    public void AModelThatMarkedAClassAnOwnedClassRefersToReplaysToTheModel()
    {
        var first = Scaffold(OrdersOwned(), null, 1);
        var second = Scaffold(Owned(tenantMode: false), first.Snapshot, 2);

        ReplayMatchesModel(Migrating(Owned(tenantMode: false), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceTheory]
    [InlineData("CoCustomer\"; DROP TABLE \"CoCountry\"; --")]
    [InlineData("CoCustomer' OR '1'='1")]
    [InlineData("CoCustomer /* comment */")]
    public void AHostileTableOrLinkNameInASwitchIsRefusedBeforeAnythingRuns(string name)
    {
        var mark = new SpoMigrationRegistration("app", 1, "Mark", new Hostile(m => m.MarkCompanyOwned(CompanyA, "CompanyId", [name], [], [])), null, false);
        var link = new SpoMigrationRegistration("app", 1, "Link", new Hostile(m => m.UnmarkCompanyOwned("CompanyId", ["CoCustomer"], [name], [])), null, true);
        var column = new SpoMigrationRegistration("app", 1, "Column", new Hostile(m => m.EnableCompanyMode(name)), null, false);

        foreach (var migration in new[] { mark, link, column })
            Assert.Equal(SpoModelException.InvalidName, Assert.Throws<SpoModelException>(() => Migrating(Owned(tenantMode: false), migration)).Code);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TurningCompanyModeOnAndOffSwitchesTheCounterTableAlone(bool tenantMode)
    {
        var shared = () => Shared(tenantMode);
        var sharedCompanyMode = () => Shared(tenantMode).UseCompanyMode();
        var first = Scaffold(shared(), null, 1);
        Db.ApplyMigrations(Migrating(shared(), Registration(first, 1)));
        Run($"INSERT INTO \"spo_sequence\" ({Columns(tenantMode, false)}\"entity_id\", \"field_no\", \"series_key\", \"next_value\") " +
            $"VALUES ({Hidden(tenantMode, null)}{Db.GuidLiteral(OrderEntity)}, 2, 's4:2026', 5)");
        var beforeLength = Db.ColumnLength("spo_sequence", "series_key");

        var enable = Scaffold(sharedCompanyMode(), first.Snapshot, 2);
        Assert.Equal([SpoMigrationOperationKind.EnableCompanyMode], enable.Operations.Select(static o => o.Kind));
        Db.ApplyMigrations(Migrating(sharedCompanyMode(), Registration(first, 1), Registration(enable, 2)));

        CheckOnly(sharedCompanyMode());
        Assert.Contains("CompanyId", Db.ColumnNames("spo_sequence"));
        Assert.Equal(1L, Scalar($"SELECT count(*) FROM \"spo_sequence\" WHERE \"CompanyId\" = {Db.GuidLiteral(RowScope.NoCompany)} AND \"next_value\" = 5"));
        var companyLength = Db.ColumnLength("spo_sequence", "series_key");
        if (beforeLength is not null)
            Assert.Equal(tenantMode ? 424 : 432, companyLength);

        var disable = Scaffold(shared(), enable.Snapshot, 3);
        Assert.Equal([SpoMigrationOperationKind.DisableCompanyMode], disable.Operations.Select(static o => o.Kind));
        Assert.True(disable.LosesData);
        Db.ApplyMigrations(Migrating(shared(), Registration(first, 1), Registration(enable, 2), Registration(disable, 3)));

        CheckOnly(shared());
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("spo_sequence"));
        Assert.Equal(5L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\""));
        Assert.Equal(beforeLength, Db.ColumnLength("spo_sequence", "series_key"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnableCompanyModeRefusesASeriesKeyLongerThanTheCompanyLimit(bool tenantMode)
    {
        var shared = () => Shared(tenantMode);
        var sharedCompanyMode = () => Shared(tenantMode).UseCompanyMode();
        var first = Scaffold(shared(), null, 1);
        Db.ApplyMigrations(Migrating(shared(), Registration(first, 1)));
        var tooLong = new string('x', tenantMode ? 425 : 433);
        Run($"INSERT INTO \"spo_sequence\" ({Columns(tenantMode, false)}\"entity_id\", \"field_no\", \"series_key\", \"next_value\") " +
            $"VALUES ({Hidden(tenantMode, null)}{Db.GuidLiteral(OrderEntity)}, 2, '{tooLong}', 2)");
        var enable = Scaffold(sharedCompanyMode(), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(sharedCompanyMode(), Registration(first, 1), Registration(enable, 2))));

        var cause = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationFailureKind.KeyTooLong, SpoMigrationOperationException.KeyTooLongCode, "spo_sequence", "series_key"),
            (cause.Kind, cause.Code, cause.Table, cause.Column));
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("spo_sequence"));
        CheckOnly(shared());
    }

    [ConformanceFact]
    public void DisableCompanyModeIsRefusedWhileACounterHasACompany()
    {
        var shared = () => Shared(tenantMode: false);
        var sharedCompanyMode = () => Shared(tenantMode: false).UseCompanyMode();
        var first = Scaffold(sharedCompanyMode(), null, 1);
        Db.ApplyMigrations(Migrating(sharedCompanyMode(), Registration(first, 1)));
        Run($"INSERT INTO \"spo_sequence\" (\"CompanyId\", \"entity_id\", \"field_no\", \"series_key\", \"next_value\") " +
            $"VALUES ({Db.GuidLiteral(CompanyA)}, {Db.GuidLiteral(OrderEntity)}, 2, '', 4)");
        var disable = Scaffold(shared(), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(shared(), Registration(first, 1), Registration(disable, 2))));

        var cause = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationFailureKind.TableNotConvertible, SpoMigrationOperationException.TableNotConvertibleCode, "spo_sequence", "CompanyId"),
            (cause.Kind, cause.Code, cause.Table, cause.Column));
        Assert.Contains("CompanyId", Db.ColumnNames("spo_sequence"));
        CheckOnly(sharedCompanyMode());
    }

    [ConformanceFact]
    public void UnmarkingMergesCountersWithAnExistingSharedRowAtTheHighestNumber()
    {
        var first = Scaffold(Owned(tenantMode: false), null, 1);
        Db.ApplyMigrations(Migrating(Owned(tenantMode: false), Registration(first, 1)));
        Run($"""
            INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") VALUES ({Db.GuidLiteral(RowScope.NoCompany)}, {Db.GuidLiteral(OrderEntity)}, 2, 'keep', 7);
            INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") VALUES ({Db.GuidLiteral(CompanyA)}, {Db.GuidLiteral(OrderEntity)}, 2, 'keep', 5);
            INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") VALUES ({Db.GuidLiteral(CompanyB)}, {Db.GuidLiteral(OrderEntity)}, 2, 'keep', 2);
            INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") VALUES ({Db.GuidLiteral(RowScope.NoCompany)}, {Db.GuidLiteral(OrderEntity)}, 2, 'raise', 4);
            INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") VALUES ({Db.GuidLiteral(CompanyA)}, {Db.GuidLiteral(OrderEntity)}, 2, 'raise', 9);
            """);
        var second = Scaffold(Shared(tenantMode: false), first.Snapshot, 2);

        Db.ApplyMigrations(Migrating(Shared(tenantMode: false), Registration(first, 1), Registration(second, 2)));

        CheckOnly(Shared(tenantMode: false));
        Assert.Equal(2L, Count("spo_sequence"));
        Assert.Equal(7L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"series_key\" = 'keep'"));
        Assert.Equal(9L, Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"series_key\" = 'raise'"));
    }

    // SQL Server: an undeclared key text is 450 characters (442 in tenant mode), shortens to 442 (434 in tenant mode) in company
    // mode, and grows back when company mode turns off; a declared 442 stays 442.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeyTextsTakeTheCompanyLengthAndADeclaredLengthStays(bool tenantMode)
    {
        SpoModelBuilder Plain() => tenantMode
            ? new SpoModelBuilder().AddModule<CompanyLabelPlainModule>().UseTenantMode()
            : new SpoModelBuilder().AddModule<CompanyLabelPlainModule>();
        SpoModelBuilder Company() => tenantMode
            ? new SpoModelBuilder().AddModule<CompanyLabelModule>().UseCompanyMode().UseTenantMode()
            : new SpoModelBuilder().AddModule<CompanyLabelModule>().UseCompanyMode();

        var first = Scaffold(Plain(), null, 1);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1)));
        Run($"INSERT INTO \"CoLabel\" ({Columns(tenantMode, false)}\"Id\", \"Declared\") VALUES ({Hidden(tenantMode, null)}'a', 'b')");
        var (idBefore, declaredBefore) = (Db.ColumnLength("CoLabel", "Id"), Db.ColumnLength("CoLabel", "Declared"));

        var mark = Scaffold(Company(), first.Snapshot, 2);
        Db.ApplyMigrations(Migrating(Company(), Registration(first, 1), Registration(mark, 2)));
        var idCompany = Db.ColumnLength("CoLabel", "Id");
        Assert.Equal(declaredBefore, Db.ColumnLength("CoLabel", "Declared"));
        CheckOnly(Company());

        var unmark = Scaffold(Plain(), mark.Snapshot, 3);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1), Registration(mark, 2), Registration(unmark, 3)));

        var expectedCompany = idBefore switch
        {
            450 => 442,
            442 when tenantMode => 434,
            _ => idBefore,
        };
        Assert.Equal(expectedCompany, idCompany);
        Assert.Equal((idBefore, declaredBefore), (Db.ColumnLength("CoLabel", "Id"), Db.ColumnLength("CoLabel", "Declared")));
        CheckOnly(Plain());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarkCompanyOwnedRefusesAKeyTextLongerThanTheCompanyLimitOnSqlServer(bool tenantMode)
    {
        if (NewProvider().Name != "SQL Server")
            return;
        SpoModelBuilder Plain() => tenantMode
            ? new SpoModelBuilder().AddModule<CompanyLabelPlainModule>().UseTenantMode()
            : new SpoModelBuilder().AddModule<CompanyLabelPlainModule>();
        SpoModelBuilder Company() => tenantMode
            ? new SpoModelBuilder().AddModule<CompanyLabelModule>().UseCompanyMode().UseTenantMode()
            : new SpoModelBuilder().AddModule<CompanyLabelModule>().UseCompanyMode();

        var first = Scaffold(Plain(), null, 1);
        Db.ApplyMigrations(Migrating(Plain(), Registration(first, 1)));
        var tooLong = new string('k', tenantMode ? 435 : 443);
        Run($"INSERT INTO \"CoLabel\" ({Columns(tenantMode, false)}\"Id\", \"Declared\") VALUES ({Hidden(tenantMode, null)}'{tooLong}', 'b')");
        var mark = Scaffold(Company(), first.Snapshot, 2);

        var error = Assert.Throws<SpoMigrationRunException>(() =>
            Db.ApplyMigrations(Migrating(Company(), Registration(first, 1), Registration(mark, 2))));

        var cause = Assert.IsType<SpoMigrationOperationException>(error.InnerException);
        Assert.Equal((SpoMigrationOperationFailureKind.KeyTooLong, SpoMigrationOperationException.KeyTooLongCode, "CoLabel", "Id"),
            (cause.Kind, cause.Code, cause.Table, cause.Column));
        Assert.DoesNotContain("CompanyId", Db.ColumnNames("CoLabel"));
        CheckOnly(Plain());
    }

    private sealed class Hostile(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    // Customers, tags, links and orders of two companies; the order of company B has number secondNumber, each company its counter.
    private void InstallTwoCompanies(bool tenantMode, long secondNumber)
    {
        string H(Guid company) => Hidden(tenantMode, company);
        var c = Columns(tenantMode, true);
        var t = Columns(tenantMode, false);
        Run($"""
            INSERT INTO "CoCountry" ({t}"Id", "Name") VALUES ({Hidden(tenantMode, null)}1, 'Land');
            INSERT INTO "CoCustomer" ({c}"Id", "Code", "Parent", "Country") VALUES ({H(CompanyA)}1, 'C-1', NULL, 1);
            INSERT INTO "CoCustomer" ({c}"Id", "Code", "Parent", "Country") VALUES ({H(CompanyB)}2, 'C-2', NULL, 1);
            INSERT INTO "CoTag" ({c}"Id", "Name") VALUES ({H(CompanyA)}'t1', 'Tag');
            INSERT INTO "CoCustomerTags" ({c}"CoCustomer", "CoTag") VALUES ({H(CompanyA)}1, 't1');
            INSERT INTO "CoOrder" ({c}"Id", "Customer", "Number") VALUES ({H(CompanyA)}1, 1, 1);
            INSERT INTO "CoOrder" ({c}"Id", "Customer", "Number") VALUES ({H(CompanyB)}2, 2, {secondNumber.ToString(CultureInfo.InvariantCulture)});
            INSERT INTO "spo_sequence" ({c}"entity_id", "field_no", "series_key", "next_value") VALUES ({H(CompanyA)}{Db.GuidLiteral(OrderEntity)}, 2, '', 2);
            INSERT INTO "spo_sequence" ({c}"entity_id", "field_no", "series_key", "next_value") VALUES ({H(CompanyB)}{Db.GuidLiteral(OrderEntity)}, 2, '', 3);
            """);
    }
}

/// <summary>
/// A company-owned class with an undeclared string key (450 characters on SQL Server, 442 in company or tenant mode, 434 in both)
/// and an indexed text declared as 442 (card P1.F10.5c-3).
/// </summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5df1")]
[SpoIndex(nameof(Declared))]
public partial class CoLabel : SPOLiteObject<string>
{
    [SpoField(2), SpoMaxLength(442)] public string Declared { get => field; set => SetPropertyValue(nameof(Declared), ref field, value); } = "";
}

public sealed class CompanyLabelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoLabel.SpoMetadata];
}

public sealed class CompanyLabelPlainModule : ISpoModule
{
    private static EntityMetadata Shared(EntityMetadata owned) =>
        new(owned.Id, owned.ClrName, owned.Properties, owned.CreateInstance, owned.TableName, owned.BaseObject, owned.TablePrefix)
        {
            Associations = owned.Associations,
            Indexes = owned.Indexes,
        };

    public IEnumerable<EntityMetadata> Entities => [Shared(CoLabel.SpoMetadata)];
}

/// <summary>Orders and branches company-owned; customers and tags shared (as a release before they were marked).</summary>
public sealed class CompanyOrdersOwnedModule : ISpoModule
{
    private static EntityMetadata Shared(EntityMetadata owned) =>
        new(owned.Id, owned.ClrName, owned.Properties, owned.CreateInstance, owned.TableName, owned.BaseObject, owned.TablePrefix)
        {
            Associations = owned.Associations,
            Indexes = owned.Indexes,
        };

    public IEnumerable<EntityMetadata> Entities =>
        [Shared(CoCustomer.SpoMetadata), CoCountry.SpoMetadata, Shared(CoTag.SpoMetadata), CoOrder.SpoMetadata, CoBranch.SpoMetadata];
}
