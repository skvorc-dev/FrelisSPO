using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Counters are per tenant and a number report names no tenant, so an all-tenants ObjectSpace refuses the number check (D-87, D-88).</summary>
public abstract class AllTenantsNumberTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantOne = new("0195f3a0-0000-7000-8000-0000000004a1");
    private static readonly Guid TenantTwo = new("0195f3a0-0000-7000-8000-0000000004a2");

    private readonly RecordingTrace trace = new();

    private ISpoObjectSpaceFactory Factory()
    {
        var definition = new SpoModelBuilder().AddModule<SequentialModule>().UseTenantMode().UseTrace(trace).Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.AllowSystemObjectSpace = true));
    }

    [ConformanceFact]
    public async Task CheckNumbersIsRefusedBeforeAnyStatementWithAndWithoutRepair()
    {
        using var factory = Factory();
        foreach (var (tenant, count) in new[] { (TenantOne, 3), (TenantTwo, 1) })
        {
            using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.TenantId = tenant) });
            for (var i = 0; i < count; i++)
            {
                var invoice = space.CreateObject<SaInvoice>();
                (invoice.DeviceCode, invoice.Year, invoice.Status) = ("D", 2026, 2);
            }
            space.CommitChanges();
        }

        using var all = factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants);
        trace.Clear();
        Refused(() => all.CheckNumbers<SaInvoice>(i => i.Number));
        Refused(() => all.CheckNumbers<SaInvoice>(i => i.Number, repair: true));
        Refused(() => all.CheckNumbers<SaInvoice>(i => i.Ticket, repair: true));
        Assert.Equal("SPO1172", (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => all.CheckNumbersAsync<SaInvoice>(i => i.Number))).Code);
        Assert.DoesNotContain(trace.Entries, static e => e.Command is not null);

        // A tenant's own ObjectSpace still answers.
        using var one = factory.CreateSystemObjectSpace("check", SpoTenantScope.ForTenant(TenantOne));
        Assert.Equal(1, one.CheckNumbers<SaInvoice>(i => i.Number).SeriesChecked);

        static void Refused(Action call) => Assert.Equal(SpoObjectSpaceException.AllTenantsReadOnly, Assert.Throws<SpoObjectSpaceException>(call).Code);
    }
}
