using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoView("0b53b44f-443e-44cd-8168-d156702ecc81", Existing = true, Name = "v_security_items", IdColumn = "item_key")]
public partial class SecurityExistingItemView : SPOBaseView<int>
{
    [SpoColumn("raw_amount")]
    public partial int Amount { get; init; }
}

// A managed view over the existing view: it states no rule of its own.
[SpoView("0b53b44f-443e-44cd-8168-d156702ecc82")]
public partial class SecurityOuterItemView : SPOBaseView<int>, ISpoView<SecurityOuterItemView>
{
    public partial int Amount { get; init; }

    public static IQueryable<SecurityOuterItemView> Define(ISpoViewSource s) =>
        s.Query<SecurityExistingItemView>().Select(v => new SecurityOuterItemView { Id = v.Id, Amount = v.Amount });
}

public sealed class SecurityExistingItemsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [SecurityExistingItemView.SpoMetadata, SecurityOuterItemView.SpoMetadata];
}

/// <summary>An existing view is the end of the chain: the rules declared for it apply to a managed view over it.</summary>
public abstract class ExistingViewSecurityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Data =
        """
        SELECT 9 AS "raw_amount", 1 AS "item_key" UNION ALL
        SELECT 2 AS "raw_amount", 2 AS "item_key"
        """;

    private sealed class DenyExistingAmount : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == SecurityExistingItemView.SpoMetadata.ClrName && field.ClrName == "Amount"
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private sealed class LargeAmountsOnly : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == SecurityExistingItemView.SpoMetadata.ClrName ? SpoFilter.FromLambda<SecurityExistingItemView>(v => v.Amount >= 5) : null;
    }

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<SecurityExistingItemsModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck);

    [ConformanceFact]
    public void AFieldDeniedOnTheExistingViewStaysDeniedThroughAViewOverIt()
    {
        CreateExistingView();
        var model = Builder().UseFieldAccess(new DenyExistingAmount()).Build(NewProvider());
        using var space = Open(model);

        Assert.All(space.Query<SecurityExistingItemView>().ToList(), row => Assert.Equal(0, row.Amount));
        Assert.All(space.Query<SecurityOuterItemView>().ToList(), row => Assert.Equal(0, row.Amount));
    }

    [ConformanceFact]
    public void ARowRuleOfTheExistingViewIsRefusedAtActivationForAViewOverItWithoutARule()
    {
        CreateExistingView();

        var error = Assert.Throws<SpoModelException>(() => Builder().UseQueryFilter(new LargeAmountsOnly()).Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, error.Code);
    }

    // Both tests use the same view name, and some providers share one database per test class.
    // SQL Server tests run in a schema of their own; the view must live where the model looks for it.
    protected virtual string ViewAddress => "\"v_security_items\"";

    private void CreateExistingView()
    {
        Db.Execute($"DROP VIEW IF EXISTS {ViewAddress}");
        Db.Execute($"CREATE VIEW {ViewAddress} AS {Data}");
    }
}
