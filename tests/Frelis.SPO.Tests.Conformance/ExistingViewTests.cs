using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc71", Existing = true, Name = "v_external_items", IdColumn = "item_key")]
public partial class ExistingItemView : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc72", Existing = true, Name = "v_external_items", IdColumn = "item_key")]
[SpoViewUnrestricted("Application owns the source view")]
public partial class UnrestrictedExistingItemView : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc73", Existing = true, Name = "v_external_items", Schema = "reporting", IdColumn = "item_key")]
public partial class NamedExistingItemView : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc75", Existing = true, Name = "app_v_external_items", IdColumn = "item_key")]
public partial class PrefixedExistingItemView : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc76", Existing = true, Name = "v_external_prices", IdColumn = "item_key")]
public partial class DecimalExistingItemView : SPOBaseView<int>
{
    [SpoColumn("price")]
    public partial decimal Price { get; init; }
}

public sealed class DecimalExistingViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [DecimalExistingItemView.SpoMetadata];
}

public sealed class PrefixedExistingViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExternalViewMigrationItem.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [PrefixedExistingItemView.SpoMetadata];
}

public sealed class ExistingItemsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [ExistingItemView.SpoMetadata];
}

public sealed class UnrestrictedExistingItemsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [UnrestrictedExistingItemView.SpoMetadata];
}

public sealed class NamedExistingItemsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [NamedExistingItemView.SpoMetadata];
}

[SpoEntity("0b53b44f-443e-44cd-8168-d156702ecc74")]
public partial class ExternalViewMigrationItem : SPOLiteObject<int>;

public sealed class ExistingViewMigrationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExternalViewMigrationItem.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [ExistingItemView.SpoMetadata];
}

public sealed class PreviouslyManagedViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExternalViewMigrationItem.SpoMetadata];

    public IEnumerable<ViewMetadata> Views =>
    [
        new(ExistingItemView.SpoMetadata.Id, ExistingItemView.SpoMetadata.ClrName, ExistingItemView.SpoMetadata.Properties,
            static source => source.Query<ExternalViewMigrationItem>().Select(row => new ExistingItemView { Id = row.Id, Amount = row.Id }),
            ExistingItemView.SpoMetadata.Read, name: "v_external_items"),
    ];
}

public abstract class ExistingViewTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    protected abstract string GuidType { get; }
    protected abstract bool SupportsNamedViews { get; }
    protected virtual string DefaultViewAddress => "\"v_external_items\"";

    private const string ViewName = "v_external_items";
    private const string Data =
        """
        SELECT 9 AS "raw_amount", 1 AS "item_key" UNION ALL
        SELECT 2 AS "raw_amount", 2 AS "item_key" UNION ALL
        SELECT 7 AS "raw_amount", 3 AS "item_key"
        """;

    private SpoModel Model(SpoSchemaMode mode, RecordingTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<ExistingItemsModule>().UseSchemaMode(mode);
        if (trace is not null)
            builder.UseTrace(trace);
        return builder.Build(NewProvider());
    }

    private void Create(string select, string? name = null) => Db.Execute($"CREATE VIEW {name ?? DefaultViewAddress} AS {select}");

    [ConformanceFact]
    public async Task TheApplicationViewFiltersPagesAndComputesTotalsWithoutTracking()
    {
        Create(Data);
        using var space = Open(Model(SpoSchemaMode.CheckOnly));
        var query = space.Query<ExistingItemView>().Where(static row => row.Amount >= 7).OrderBy(static row => row.Amount);

        var page = query.ToPage(1, 1, total => new { Sum = total.Sum(row => row.Amount) });
        var item = Assert.Single(page.Items);
        Assert.Equal((3, 7), (item.Id, item.Amount));
        Assert.Equal(16, page.Totals.Sum);
        Assert.True(page.HasNext);
        Assert.Equal(2, query.Count());
        Assert.NotSame(item, space.GetObjectByKey<ExistingItemView>(item.Id));
        Assert.Empty(space.ModifiedObjects);
        await space.AssertUniqueIdsAsync<ExistingItemView>();
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CheckOnly)]
    [InlineData(SpoSchemaMode.CreateOrCheck)]
    [InlineData(SpoSchemaMode.Migrate)]
    [InlineData(SpoSchemaMode.RequireCurrent)]
    public void AViewIsCheckedInEveryModeAndItIsNeverCreated(SpoSchemaMode mode)
    {
        var trace = new RecordingTrace();
        if (mode == SpoSchemaMode.RequireCurrent)
        {
            Create(Data);
            Db.ApplyMigrations(Model(SpoSchemaMode.Migrate));
            Db.Execute($"DROP VIEW {DefaultViewAddress}");
        }
        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(mode, trace)));
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.MissingView && d.Table == ViewName);
        Assert.DoesNotContain(trace.Entries, static e => e.Command?.Sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase) == true);

        Create("""SELECT 1 AS "item_key", 2 AS "different_amount" """);
        var differs = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(mode)));
        Assert.Contains(differs.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == ViewName);
    }

    [ConformanceFact]
    public void MigrationAndScaffoldLeaveTheApplicationViewIntact()
    {
        Create(Data);
        var trace = new RecordingTrace();
        using (var created = Open(Model(SpoSchemaMode.CreateOrCheck, trace)))
            Assert.Equal(3, created.Query<ExistingItemView>().Count());
        Db.ApplyMigrations(Model(SpoSchemaMode.Migrate, trace));
        using (var required = Open(Model(SpoSchemaMode.RequireCurrent, trace)))
            Assert.Equal(3, required.Query<ExistingItemView>().Count());
        Assert.DoesNotContain(trace.Entries, static e => e.Command?.Sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase) == true
            || e.Command?.Sql.Contains("DROP VIEW", StringComparison.OrdinalIgnoreCase) == true);

        var definition = new SpoModelBuilder().AddModule<ExistingViewMigrationModule>().Define();
        var result = SpoMigrationScaffolder.Scaffold(definition, NewProvider(), null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial", Namespace = "TestMigrations" });
        Assert.DoesNotContain(ViewName, result.Script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ViewName, result.Snapshot, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void TakingOwnershipAwayFromTheModelDoesNotScaffoldADrop()
    {
        var provider = NewProvider();
        var before = new SpoModelBuilder().AddModule<PreviouslyManagedViewModule>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(before, provider, null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial", Namespace = "TestMigrations" });
        Assert.Contains("CREATE VIEW", initial.Script, StringComparison.OrdinalIgnoreCase);
        var after = new SpoModelBuilder().AddModule<ExistingViewMigrationModule>().Define();

        var changed = SpoMigrationScaffolder.Scaffold(after, provider, initial.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "ExternalOwnership", Namespace = "TestMigrations" });
        Assert.Empty(changed.Refused);
        Assert.Empty(changed.Changes);
        Assert.Empty(changed.Script);
    }

    [ConformanceFact]
    public void TakingOwnershipAwayUnderATablePrefixDoesNotScaffoldADrop()
    {
        var provider = NewProvider();
        var before = new SpoModelBuilder().UseTablePrefix("app_").AddModule<PreviouslyManagedViewModule>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(before, provider, null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial", Namespace = "TestMigrations" });
        Assert.Contains("CREATE VIEW", initial.Script, StringComparison.OrdinalIgnoreCase);
        // The application's view carries its physical name, which is the prefixed name the migration would have dropped.
        var after = new SpoModelBuilder().UseTablePrefix("app_").AddModule<PrefixedExistingViewModule>().Define();

        var changed = SpoMigrationScaffolder.Scaffold(after, provider, initial.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "ExternalOwnership", Namespace = "TestMigrations" });
        Assert.DoesNotContain("DROP VIEW", changed.Script, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ADecimalColumnOfAnExistingViewCannotBeAScaledInteger()
    {
        // A view column declares no scale, so a scaled integer could not be read back (D-46).
        var builder = new SpoModelBuilder().AddModule<DecimalExistingViewModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger });

        var error = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));

        Assert.Equal(SpoModelException.DecimalScaledIntegerNeedsPrecision, error.Code);
    }

    [ConformanceFact]
    public void TheExistingViewUsesTenantAndCompanyColumns()
    {
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        string Row(int id, Guid tenant, Guid company) => $"""
            SELECT {id} AS "item_key", {id} AS "raw_amount",
                   CAST({Db.GuidLiteral(tenant)} AS {GuidType}) AS "TenantId",
                   CAST({Db.GuidLiteral(company)} AS {GuidType}) AS "CompanyId"
            """;
        Create(string.Join(" UNION ALL ", Row(1, tenantA, companyA), Row(2, tenantA, companyB), Row(3, tenantB, companyA)));
        var model = new SpoModelBuilder().AddModule<ExistingItemsModule>().UseTenantMode().UseCompanyMode()
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

        Assert.Equal(1, Read(tenantA, companyA));
        Assert.Equal(2, Read(tenantA, companyB));
        Assert.Equal(3, Read(tenantB, companyA));

        int Read(Guid tenant, Guid company)
        {
            using var space = Db.OpenObjectSpace(model, Context(tenant, company));
            return space.Query<ExistingItemView>().Single().Id;
        }
    }

    [ConformanceFact]
    public void AnUnrestrictedViewStillNeedsBothScopeColumns()
    {
        Create(Data);
        var model = new SpoModelBuilder().AddModule<UnrestrictedExistingItemsModule>().UseTenantMode().UseCompanyMode()
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(model, Context(Guid.CreateVersion7(), Guid.CreateVersion7())));
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == ViewName);
    }

    [ConformanceFact]
    public void AProviderChecksAViewInItsExplicitSchemaOrRefusesNamedViews()
    {
        var builder = new SpoModelBuilder().AddModule<NamedExistingItemsModule>().UseSchemaMode(SpoSchemaMode.CheckOnly);
        if (!SupportsNamedViews)
        {
            var error = Assert.Throws<SpoCapabilityMissingException>(() => builder.Build(NewProvider()));
            Assert.Equal(SpoCapability.Schemas, error.Capability);
            return;
        }

        Db.Execute("CREATE SCHEMA reporting");
        try
        {
            Create(Data, "reporting." + ViewName);
            try
            {
                using var space = Open(builder.Build(NewProvider()));
                Assert.Equal(3, space.Query<NamedExistingItemView>().Count());
            }
            finally
            {
                Db.Execute("DROP VIEW reporting." + ViewName);
            }
        }
        finally
        {
            Db.Execute("DROP SCHEMA reporting");
        }
    }

    private static ISpoExecutionContext Context(Guid tenant, Guid company) => SpoExecutionContext.Create(b =>
    {
        b.UserId = "alice";
        b.TenantId = tenant;
        b.CurrentCompanyId = company;
        b.ActiveCompanyIds.Add(company);
    });
}
