using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A company-owned document with an amount.</summary>
[SpoCompanyOwned]
[SpoEntity("6c2d8e3f-9b4a-4f7e-a1d0-3e5f7a9b2d01")]
public partial class SyDoc : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => GetPropertyValue(nameof(Text), ref field); set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

/// <summary>A role: its rows decide what users may do, so a commit that changes them tells the security-change sinks.</summary>
[SpoSecurityRelevant]
[SpoEntity("6c2d8e3f-9b4a-4f7e-a1d0-3e5f7a9b2d02")]
public partial class SyRole : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class SystemObjectSpaceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SyDoc.SpoMetadata, SyRole.SpoMetadata];
}

/// <summary>
/// The system ObjectSpace (card P1.F10.10, D-88): it skips the query filters, the write gates and field access, keeps the tenant, and
/// sees all or the chosen companies of that tenant. Rows are seeded through a data layer without seams on the same database.
/// </summary>
public abstract class SystemObjectSpaceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantOne = new("0195f3a0-0000-7000-8000-0000000003a1");
    private static readonly Guid TenantTwo = new("0195f3a0-0000-7000-8000-0000000003a2");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000003ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000003cb");

    /// <summary>Hides documents with an amount of 100 or more.</summary>
    private sealed class HideBig : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            SpoFilter.FromLambda<SyDoc>(x => x.Amount < 100);
    }

    private sealed class DenyAll : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Deny("everything");
    }

    private sealed class NoTextRead : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(SyDoc.Text) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private ISpoObjectSpaceFactory Factory(bool tenantMode, bool seams, Action<SpoDataLayerOptions>? more = null)
    {
        var builder = new SpoModelBuilder().AddModule<SystemObjectSpaceModule>().UseCompanyMode();
        var definition = (tenantMode ? builder.UseTenantMode() : builder).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            if (seams)
                o.UseQueryFilter(new HideBig()).UseWriteGate(new DenyAll()).UseFieldAccess(new NoTextRead());
            more?.Invoke(o);
        }));
    }

    private static ISpoObjectSpace User(ISpoObjectSpaceFactory factory, Guid? tenant, Guid company) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => (b.TenantId, b.CurrentCompanyId) = (tenant, company)) });

    // Tenant one: 1 (A, 10), 2 (A, 500), 3 (B, 20); tenant two: 4 (A, 30). Without tenant mode the tenant-two row is left out.
    private void Seed(bool tenantMode)
    {
        using var factory = Factory(tenantMode, seams: false);
        Guid? one = tenantMode ? TenantOne : null;
        foreach (var (tenant, company, id, amount) in new[] { (one, CompanyA, 1, 10), (one, CompanyA, 2, 500), (one, CompanyB, 3, 20) })
        {
            using var space = User(factory, tenant, company);
            var doc = space.CreateObject<SyDoc>(id);
            (doc.Text, doc.Amount) = ("d" + id, amount);
            space.CommitChanges();
        }
        if (!tenantMode)
            return;
        using var other = User(factory, TenantTwo, CompanyA);
        var four = other.CreateObject<SyDoc>(4);
        (four.Text, four.Amount) = ("d4", 30);
        other.CommitChanges();
    }

    private static List<int> Ids(ISpoObjectSpace space) => [.. space.Query<SyDoc>().OrderBy(x => x.Id).Select(x => x.Id)];

    [ConformanceFact]
    public void ASystemObjectSpaceSkipsTheSeamsButKeepsItsTenant()
    {
        Seed(tenantMode: true);
        using var factory = Factory(tenantMode: true, seams: true);

        using (var user = User(factory, TenantOne, CompanyA))
            Assert.Equal([1], Ids(user)); // the filter hides 2, the company hides 3

        using (var system = factory.CreateSystemObjectSpace("maintenance", SpoTenantScope.ForTenant(TenantOne)))
        {
            Assert.Equal([1, 2, 3], Ids(system)); // every company of tenant one; never tenant two's row 4
            var big = system.GetObjectByKey<SyDoc>(2)!;
            Assert.Equal("d2", big.Text); // field access is off
            big.Amount = 600; // the gate would deny it
            var five = system.CreateObject<SyDoc>(5);
            five.Text = "d5";
            system.SetCompanyOf(five, CompanyB);
            system.CommitChanges();
            Assert.Null(system.GetObjectByKey<SyDoc>(4));
        }

        using var check = factory.CreateSystemObjectSpace("check", SpoTenantScope.ForTenant(TenantTwo));
        Assert.Equal([4], Ids(check));
        using var plain = Factory(tenantMode: true, seams: false);
        using var b = User(plain, TenantOne, CompanyB);
        Assert.Equal([3, 5], Ids(b));
    }

    [ConformanceFact]
    public void ChosenCompaniesLimitWhatASystemObjectSpaceSees()
    {
        Seed(tenantMode: true);
        using var factory = Factory(tenantMode: true, seams: true);

        using var system = factory.CreateSystemObjectSpace("company b", SpoTenantScope.ForTenant(TenantOne, [CompanyB]));

        Assert.Equal([3], Ids(system));
        Assert.Null(system.GetObjectByKey<SyDoc>(1));
    }

    [ConformanceFact]
    public void WithoutATenantInTenantModeASystemObjectSpaceCannotBeCreated()
    {
        using var factory = Factory(tenantMode: true, seams: false);

        Assert.Throws<SpoExecutionContextException>(() => factory.CreateSystemObjectSpace("no tenant"));
    }

    [ConformanceFact]
    public void CompanyModeWithoutTenantModeSeesEveryCompany()
    {
        Seed(tenantMode: false);
        using var factory = Factory(tenantMode: false, seams: true);

        using (var all = factory.CreateSystemObjectSpace("all companies"))
            Assert.Equal([1, 2, 3], Ids(all));
        using var some = factory.CreateSystemObjectSpace("company a", SpoTenantScope.ForCompanies([CompanyA]));
        Assert.Equal([1, 2], Ids(some));
    }

    [ConformanceFact]
    public void AScopeThatDoesNotFitTheModelIsRefused()
    {
        using var factory = Factory(tenantMode: false, seams: false);

        var error = Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("tenant", SpoTenantScope.ForTenant(TenantOne)));

        Assert.Equal(SpoModelException.SystemScopeInvalid, error.Code);
    }

    [ConformanceFact]
    public void ALayerThatForbidsSystemObjectSpacesRefusesTheScopedFormToo()
    {
        using var factory = Factory(tenantMode: true, seams: false, o => o.AllowSystemObjectSpace = false);

        var error = Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("x", SpoTenantScope.ForTenant(TenantOne)));

        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, error.Code);
    }

    private sealed class CreationSink(Action<SpoSystemObjectSpaceCreation>? also = null) : ISpoSystemObjectSpaceSink
    {
        public List<SpoSystemObjectSpaceCreation> Seen { get; } = [];

        public void SystemObjectSpaceCreated(SpoSystemObjectSpaceCreation creation)
        {
            Seen.Add(creation);
            also?.Invoke(creation);
        }
    }

    [ConformanceFact]
    public void ASystemObjectSpaceIsRefusedUntilTheLayerOptsIn()
    {
        var definition = new SpoModelBuilder().AddModule<SystemObjectSpaceModule>().UseCompanyMode().UseTenantMode().Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));

        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("x", SpoTenantScope.ForTenant(TenantOne))).Code);
        Assert.Equal(SpoModelException.SystemObjectSpaceNotAllowed, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("x", SpoTenantScope.AllTenants)).Code);
    }

    [ConformanceFact]
    public void TheCreationSinkIsToldOncePerCreationWithTheKindOfScopeAndTheReasonButNoId()
    {
        var sink = new CreationSink();
        using var factory = Factory(tenantMode: true, seams: true, o => o.UseSystemObjectSpaceSink(sink));

        using (factory.CreateSystemObjectSpace(" one\r\n tenant ", SpoTenantScope.ForTenant(TenantOne)))
            Assert.Single(sink.Seen);
        using (factory.CreateSystemObjectSpace("some companies", SpoTenantScope.ForTenant(TenantOne, [CompanyA])))
        {
        }
        using (factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants))
        {
        }

        Assert.Equal([("one tenant", SpoSystemScopeKind.Tenant), ("some companies", SpoSystemScopeKind.Companies), ("report", SpoSystemScopeKind.AllTenants)],
            sink.Seen.Select(c => (c.Reason, c.ScopeKind)));
        Assert.All(sink.Seen, c => Assert.Equal("(default)", c.DataLayer));
        var text = string.Concat(sink.Seen.Select(c => $"{c.DataLayer}|{c.ScopeKind}|{c.Reason}"));
        Assert.DoesNotContain(TenantOne.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CompanyA.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void TheCreationSinkIsNotToldOfARefusalAndAFailingSinkFailsTheCreation()
    {
        var sink = new CreationSink();
        using (var closed = Factory(tenantMode: true, seams: false, o => o.UseSystemObjectSpaceSink(sink).AllowSystemObjectSpace = false))
        {
            Assert.Throws<SpoModelException>(() => closed.CreateSystemObjectSpace("x", SpoTenantScope.ForTenant(TenantOne)));
        }
        using (var open = Factory(tenantMode: true, seams: false, o => o.UseSystemObjectSpaceSink(sink)))
        {
            Assert.Throws<SpoModelException>(() => open.CreateSystemObjectSpace(" ", SpoTenantScope.ForTenant(TenantOne)));
            Assert.Throws<SpoExecutionContextException>(() => open.CreateSystemObjectSpace("no tenant"));
        }
        using (var plain = Factory(tenantMode: false, seams: false, o => o.UseSystemObjectSpaceSink(sink)))
            Assert.Throws<SpoModelException>(() => plain.CreateSystemObjectSpace("x", SpoTenantScope.ForTenant(TenantOne)));
        Assert.Empty(sink.Seen);

        var failing = new CreationSink(_ => throw new InvalidOperationException("sink failed"));
        using var failed = Factory(tenantMode: true, seams: false, o => o.UseSystemObjectSpaceSink(failing));
        Assert.Equal("sink failed", Assert.Throws<InvalidOperationException>(() => failed.CreateSystemObjectSpace("x", SpoTenantScope.ForTenant(TenantOne))).Message);
        Assert.Single(failing.Seen);
    }

    // Card P1.F10.10, all tenants: read-only projections across tenants, each row with its tenant.
    [ConformanceFact]
    public void AnAllTenantsProjectionReturnsEveryTenantWithItsTenant()
    {
        Seed(tenantMode: true);
        using var factory = Factory(tenantMode: true, seams: true);

        using var all = factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants);
        var rows = all.Query<SyDoc>().OrderBy(x => x.Id).Select(x => new { x.Id, Tenant = SpoFilterContext.RowTenant, x.Amount }).ToList();

        Assert.Equal([1, 2, 3, 4], rows.Select(r => r.Id));
        Assert.Equal([TenantOne, TenantOne, TenantOne, TenantTwo], rows.Select(r => r.Tenant));
        Assert.Equal([10, 500, 20, 30], rows.Select(r => r.Amount));
        Assert.Equal(4, all.Query<SyDoc>().Count());
        Assert.Equal([1, 2, 3, 4], Ids(all));
    }

    [ConformanceFact]
    public void AnAllTenantsObjectSpaceHoldsNoObjectsAndWritesNothing()
    {
        Seed(tenantMode: true);
        using var factory = Factory(tenantMode: true, seams: false);

        using var all = factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants);

        AssertReadOnly(() => all.Query<SyDoc>().ToList());
        AssertReadOnly(() => all.GetObjectByKey<SyDoc>(1));
        AssertReadOnly(() => all.CreateObject<SyRole>());
        AssertReadOnly(all.CommitChanges);
        Assert.Equal(4, all.Query<SyDoc>().Count()); // still usable for reads
    }

    [ConformanceFact]
    public void AllTenantsWithoutTenantModeIsRefused()
    {
        using var factory = Factory(tenantMode: false, seams: false);

        var error = Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants));

        Assert.Equal(SpoModelException.SystemScopeInvalid, error.Code);
    }

    [ConformanceFact]
    public void TheTenantOfARowCannotBeProjectedWithoutTenantMode()
    {
        Seed(tenantMode: false);
        using var factory = Factory(tenantMode: false, seams: false);

        using var system = factory.CreateSystemObjectSpace("report");

        Assert.Throws<SpoQueryNotSupportedException>(() => system.Query<SyDoc>().Select(x => new { x.Id, SpoFilterContext.RowTenant }).ToList());
    }

    private static void AssertReadOnly(Action action) =>
        Assert.Equal(SpoObjectSpaceException.AllTenantsReadOnly, Assert.Throws<SpoObjectSpaceException>(action).Code);

    private static void AssertReadOnly(Func<object?> action) => AssertReadOnly(() => { _ = action(); });

    // Card P1.F10.10, the security-change notice.
    private sealed class Sink : ISpoSecurityChangeSink
    {
        public List<(Guid? Tenant, string[] Types)> Calls { get; } = [];

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types) =>
            Calls.Add((tenantId, [.. types.Select(t => t.ClrName)]));
    }

    [ConformanceFact]
    public void TheSecurityChangeSinkHearsOfACommitThatChangedAMarkedType()
    {
        var sink = new Sink();
        using var factory = Factory(tenantMode: true, seams: false, o => o.UseSecurityChangeSink(sink));

        using var space = User(factory, TenantOne, CompanyA);
        var role = space.CreateObject<SyRole>(1);
        role.Name = "admin";
        var doc = space.CreateObject<SyDoc>(1);
        doc.Text = "d1";
        space.CommitChanges();
        var call = Assert.Single(sink.Calls);
        Assert.Equal(TenantOne, call.Tenant);
        Assert.Equal([SyRole.SpoMetadata.ClrName], call.Types);

        doc.Amount = 5; // an unmarked type alone is not told
        space.CommitChanges();
        Assert.Single(sink.Calls);

        space.Delete(role);
        space.CommitChanges();
        Assert.Equal(2, sink.Calls.Count);
    }

    [ConformanceFact]
    public void AFailedCommitDoesNotTellTheSecurityChangeSink()
    {
        var sink = new Sink();
        using var factory = Factory(tenantMode: true, seams: false, o => o.UseSecurityChangeSink(sink).UseWriteGate(new DenyAll()));

        using var space = User(factory, TenantOne, CompanyA);
        space.CreateObject<SyRole>(1).Name = "admin";

        Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        Assert.Empty(sink.Calls);
    }

    [ConformanceFact]
    public void AFailingSinkLeavesTheCommitStanding()
    {
        using var factory = Factory(tenantMode: true, seams: false, o => o.UseSecurityChangeSink(new Throwing()));

        using (var space = User(factory, TenantOne, CompanyA))
        {
            space.CreateObject<SyRole>(1).Name = "admin";
            Assert.Throws<SpoAfterCommitException>(space.CommitChanges);
        }
        using var check = User(factory, TenantOne, CompanyA);
        Assert.NotNull(check.GetObjectByKey<SyRole>(1));
    }

    private sealed class Throwing : ISpoSecurityChangeSink
    {
        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types) => throw new InvalidOperationException("sink");
    }
}
