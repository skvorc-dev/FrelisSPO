using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A company-owned order with a sequential number in one series per device.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5f01")]
public partial class CcOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40), SpoAuditExclude] public string Device { get => field; set => SetPropertyValue(nameof(Device), ref field, value); } = "";
    [SpoField(2), SpoSequential(SeriesBy = new[] { nameof(Device) })] public long Number { get => GetPropertyValue(nameof(Number), ref field); set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoAssociation("CcLine-Order"), SpoAggregated] public partial SpoCollection<CcLine> Lines { get; }
}

/// <summary>A line owned by its order, with a sequential number of its own.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5f02")]
public partial class CcLine : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("CcLine-Order")] public partial CcOrder? Order { get; set; }
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A class that is not company-owned, with a sequential number: one series for the whole tenant.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5f03")]
public partial class CcTicket : SPOLiteObject<int>
{
    [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class CompanyCounterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CcOrder.SpoMetadata, CcLine.SpoMetadata, CcTicket.SpoMetadata];
}

/// <summary>
/// Counters per company (card P1.F10.5a-3, D-88, D-157 (4)): the counter table has the company column behind the tenant column in its
/// key, so two companies of one tenant number independently, and the number a series starts behind is read from the company's own rows
/// only. A class that is not company-owned has one series per tenant (the empty company). Company A has the ids 1 to 3, company B the
/// ids 11 and above (D-156).
/// </summary>
public abstract class CompanyCounterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000002a1");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000002ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000002cb");

    private readonly RecordingTrace _trace = new();

    // The administrative number calls of a user ObjectSpace need a gate that allows them (card P1.F10.11).
    private SpoModel Model(bool tenantMode, bool numberGate = true)
    {
        var builder = new SpoModelBuilder().AddModule<CompanyCounterModule>().UseCompanyMode().UseTrace(_trace);
        if (numberGate)
            builder.UseWriteGate(NumberAdministrationGate.Instance);
        return (tenantMode ? builder.UseTenantMode() : builder).Build(NewProvider());
    }

    private ISpoObjectSpace Open(SpoModel model, Guid current, params Guid[] alsoActive) => OpenIn(model, Tenant, current, alsoActive);

    private ISpoObjectSpace OpenIn(SpoModel model, Guid tenant, Guid current, params Guid[] alsoActive) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            if (model.TenantMode)
                b.TenantId = tenant;
            b.CurrentCompanyId = current;
            foreach (var company in alsoActive)
                b.ActiveCompanyIds.Add(company);
        }));

    private static long[] Numbers(IEnumerable<CcOrder> orders) => [.. orders.Select(o => o.Number)];

    private int Counters(string where) =>
        Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"spo_sequence\" WHERE {where}"), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoCompaniesNumberIndependentlyAndEachGoesOnFromItsOwnCounter(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB);

        var ofA = Enumerable.Range(1, 3).Select(i => a.CreateObject<CcOrder>(i)).ToList();
        a.CommitChanges();
        // B starts at 1 although A numbered three orders: its counter is its own.
        var ofB = Enumerable.Range(11, 2).Select(i => b.CreateObject<CcOrder>(i)).ToList();
        b.CommitChanges();
        var nextA = a.CreateObject<CcOrder>(4);
        a.CommitChanges();
        var nextB = b.CreateObject<CcOrder>(13);
        b.CommitChanges();

        Assert.Equal([1L, 2L, 3L], Numbers(ofA).Order());
        Assert.Equal([1L, 2L], Numbers(ofB).Order());
        Assert.Equal((4L, 3L), (nextA.Number, nextB.Number));
        Assert.Equal(1, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
        Assert.Equal(1, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASeriesStartsBehindTheHighestNumberOfItsOwnCompanyOnly(bool tenantMode)
    {
        var model = Model(tenantMode);
        using (var b = Open(model, CompanyB))
        using (b.AcceptSuppliedNumbers())
        {
            // B imports number 50; A numbers two orders, with its counter row forged away afterwards so that the next number is
            // seeded from the stored rows again.
            var imported = b.CreateObject<CcOrder>(11);
            imported.Number = 50;
            b.CommitChanges();
        }
        using var a = Open(model, CompanyA);
        a.CreateObject<CcOrder>(1);
        a.CreateObject<CcOrder>(2);
        a.CommitChanges();
        Db.Execute("DELETE FROM \"spo_sequence\"");

        var nextA = a.CreateObject<CcOrder>(3);
        a.CommitChanges();
        using var b2 = Open(model, CompanyB);
        var nextB = b2.CreateObject<CcOrder>(12);
        b2.CommitChanges();

        // Isolation both ways: A's seed ignores B's 50, and B's ignores A's 1 and 2.
        Assert.Equal((3L, 51L), (nextA.Number, nextB.Number));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachDeviceIsItsOwnSeriesInsideTheCompany(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB);

        var first = a.CreateObject<CcOrder>(1);
        first.Device = "d1";
        var second = a.CreateObject<CcOrder>(2);
        second.Device = "d2";
        a.CommitChanges();
        var other = b.CreateObject<CcOrder>(11);
        other.Device = "d1";
        b.CommitChanges();

        Assert.Equal((1L, 1L, 1L), (first.Number, second.Number, other.Number));
        Assert.Equal(2, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAggregatedChildIsNumberedInItsOwnersCompanyEvenWhenTheCurrentCompanyDiffers(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var space = Open(model, CompanyA, CompanyB);

        var order = space.CreateObject<CcOrder>(11);
        space.SetCompanyOf(order, CompanyB);
        var line = space.CreateObject<CcLine>(11);
        order.Lines.Add(line);
        space.CommitChanges();

        Assert.Equal((1L, 1L), (order.Number, line.Number));
        Assert.Equal(2, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        Assert.Equal(0, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClassThatIsNotCompanyOwnedHasOneSeriesWithTheEmptyCompany(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB);

        var first = a.CreateObject<CcTicket>(1);
        a.CommitChanges();
        var second = b.CreateObject<CcTicket>(2);
        b.CommitChanges();

        Assert.Equal((1L, 2L), (first.Number, second.Number));
        Assert.Equal(1, Counters($"\"CompanyId\" = {Db.GuidLiteral(Guid.Empty)}"));
    }

    [ConformanceFact]
    public void StartingAndCheckingASeriesWorkOnTheCurrentCompanysCounterAndRowsOnly()
    {
        var model = Model(tenantMode: true);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB, CompanyA);
        b.CreateObject<CcOrder>(11);
        b.CommitChanges();

        // A starts its series at 100 although B stored number 1 already, and B's series does not move.
        a.SetNextNumber(CcOrder.NumberSeries(""), 100);
        var ofA = a.CreateObject<CcOrder>(1);
        a.CommitChanges();
        var ofB = b.CreateObject<CcOrder>(12);
        b.CommitChanges();
        Assert.Equal((100L, 2L), (ofA.Number, ofB.Number));

        // B sees A's rows too (A is active for it), but checks its own series only: its counter (3) is in order for its numbers.
        var checkedB = b.CheckNumbers<CcOrder>(o => o.Number);
        Assert.Equal((1, 0), (checkedB.SeriesChecked, checkedB.Entries.Count));

        // Forged: A's counter row is gone. A's check lists its series without a counter, behind A's number only; B's stays clean.
        Db.Execute($"DELETE FROM \"spo_sequence\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyA)}");
        var entry = Assert.Single(a.CheckNumbers<CcOrder>(o => o.Number).Entries);
        Assert.Equal((100L, (long?)null), (entry.HighestNumber, entry.NextNumber));
        Assert.Empty(b.CheckNumbers<CcOrder>(o => o.Number).Entries);
    }

    [ConformanceFact]
    public void CountersBindTheCompanyAsATypedParameter()
    {
        var model = Model(tenantMode: true);
        using (var space = Open(model, CompanyA))
        {
            space.CreateObject<CcOrder>(1);
            space.CommitChanges();
            space.SetNextNumber(CcOrder.NumberSeries(""), 50);
            _ = space.CheckNumbers<CcOrder>(o => o.Number);
        }

        var commands = _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!).ToList();
        Assert.Contains(commands, c => c.Sql.Contains("spo_sequence", StringComparison.Ordinal));
        foreach (var id in new[] { CompanyA, Tenant })
            Assert.DoesNotContain(commands, c => c.Sql.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.Sql.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("x'; DELETE FROM \"spo_sequence\"; --")]
    [InlineData("x/* comment */")]
    public void AHostileSeriesValueStaysDataInTheCompanysCounter(string hostile)
    {
        var model = Model(tenantMode: true);
        using (var a = Open(model, CompanyA))
        {
            var first = a.CreateObject<CcOrder>(1);
            first.Device = hostile;
            a.CommitChanges();
            var second = a.CreateObject<CcOrder>(2);
            second.Device = hostile;
            a.CommitChanges();
            Assert.Equal((1L, 2L), (first.Number, second.Number));
            Assert.Equal(1, a.CheckNumbers<CcOrder>(o => o.Number).SeriesChecked);
        }

        using var b = Open(model, CompanyB);
        var other = b.CreateObject<CcOrder>(11);
        other.Device = hostile;
        b.CommitChanges();
        Assert.Equal(1L, other.Number);
        Assert.Equal(1, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
        Assert.Equal(1, Counters($"\"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
    }

    [ConformanceTheory]
    [InlineData(false, 432)]
    [InlineData(true, 424)]
    public void TheSeriesKeyIsShorterByTheHiddenColumnsInFrontOfIt(bool tenantMode, int length)
    {
        var counters = Model(tenantMode).Schema.Tables.Single(t => t.Name == "spo_sequence");

        Assert.Equal(length, counters.Columns.Single(c => c.Name == "series_key").MaxLength);
        Assert.Equal(tenantMode ? 5 : 4, counters.PrimaryKey.Count);
    }

    // Card P1.F10.11, numbers: tenant and company are the leading parts of every series, and the administrative calls are scoped and gated.
    private static readonly Guid OtherTenant = new("0195f3a0-0000-7000-8000-0000000002a2");

    [ConformanceFact]
    public void EveryTenantAndCompanyNumbersFromOneIndependently()
    {
        var model = Model(tenantMode: true);
        var numbers = new List<long>();
        var id = 0;
        foreach (var tenant in new[] { Tenant, OtherTenant })
            foreach (var company in new[] { CompanyA, CompanyB })
            {
                using var space = OpenIn(model, tenant, company);
                var orders = Enumerable.Range(0, 2).Select(_ => space.CreateObject<CcOrder>(++id)).ToList();
                space.CommitChanges();
                numbers.AddRange(Numbers(orders));
            }

        Assert.Equal([1L, 2L, 1L, 2L, 1L, 2L, 1L, 2L], numbers);
        Assert.Equal(4, Counters("1 = 1"));
    }

    [ConformanceFact]
    public void AdministrativeNumberCallsWithoutAGateAreRefused()
    {
        var model = Model(tenantMode: true, numberGate: false);
        using var space = Open(model, CompanyA);
        space.CreateObject<CcOrder>(1);
        space.CommitChanges();

        AssertDenied(() => space.SetNextNumber(CcOrder.NumberSeries(""), 50));
        AssertDenied(() => space.CheckNumbers<CcOrder>(o => o.Number));
        using (space.AcceptSuppliedNumbers())
        {
            space.CreateObject<CcOrder>(2).Number = 7;
            AssertDenied(space.CommitChanges);
        }
        Assert.Equal(1L, Assert.Single(space.Query<CcOrder>().Select(o => o.Number).ToList()));
    }

    [ConformanceFact]
    public void AGateThatDeniesAdministrationRefusesTheCallsAndAllowsTheRest()
    {
        var model = new SpoModelBuilder().AddModule<CompanyCounterModule>().UseCompanyMode().UseTenantMode()
            .UseWriteGate(NumberAdministrationGate.Instance).UseWriteGate(new WritesOnly()).Build(NewProvider());
        using var space = Open(model, CompanyA);
        var order = space.CreateObject<CcOrder>(1);
        space.CommitChanges();

        Assert.Equal(1L, order.Number);
        AssertDenied(() => space.SetNextNumber(CcOrder.NumberSeries(""), 50));
    }

    [ConformanceFact]
    public void AdministrativeCallsNeverTouchAnotherTenantsCounters()
    {
        var model = Model(tenantMode: true);
        using (var other = OpenIn(model, OtherTenant, CompanyA))
        {
            other.CreateObject<CcOrder>(1);
            other.CommitChanges();
        }
        using (var own = Open(model, CompanyA))
        {
            own.CreateObject<CcOrder>(2);
            own.CommitChanges();
            own.SetNextNumber(CcOrder.NumberSeries(""), 100);
            // The other tenant's counter row is gone; the own check stays clean and repairs nothing of it.
            Db.Execute($"DELETE FROM \"spo_sequence\" WHERE \"TenantId\" = {Db.GuidLiteral(OtherTenant)}");
            var check = own.CheckNumbers<CcOrder>(o => o.Number, repair: true);
            Assert.Equal((1, 0), (check.SeriesChecked, check.Entries.Count));
        }
        Assert.Equal(0, Counters($"\"TenantId\" = {Db.GuidLiteral(OtherTenant)}"));

        using var next = OpenIn(model, OtherTenant, CompanyA);
        var third = next.CreateObject<CcOrder>(3);
        next.CommitChanges();
        Assert.Equal(2L, third.Number); // seeded from the other tenant's own highest number, never from the 100 of the first
    }

    [ConformanceFact]
    public void ARefusedImportIsAuditedInTheCompanyOfItsRow()
    {
        var model = new SpoModelBuilder().AddModule<CompanyCounterModule>().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Security, o => o.NoSeals()).UseWriteGate(new WritesOnly()).Build(NewProvider());
        using (var space = Open(model, CompanyA, CompanyB))
        {
            var order = space.CreateObject<CcOrder>(11);
            space.SetCompanyOf(order, CompanyB);
            using (space.AcceptSuppliedNumbers())
            {
                order.Number = 40;
                AssertDenied(space.CommitChanges);
            }
        }

        var row = Assert.Single(Db.Rows($"SELECT \"company_id\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));
        Assert.Equal(CompanyB, Db.ToGuid(Assert.IsAssignableFrom<object>(row[0])));
    }

    private static void AssertDenied(Action action) =>
        Assert.Equal(SpoObjectSpaceException.NumberAdministrationDenied, Assert.Throws<SpoObjectSpaceException>(action).Code);

    private static void AssertDenied(Func<object?> action) => AssertDenied(() => { _ = action(); });

    private sealed class WritesOnly : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;
    }

    private sealed class NumberAuditReadAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken) =>
            Task.FromResult(permission == SpoAuditPermission.Read);
    }

    private sealed class NumberFieldAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == CcOrder.SpoMetadata.Id && field.Number == 2 && operation == SpoOperation.Read && context.UserId == "invoice reader"
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public async Task AdministeringAnOwnedCounterIsAuditedInItsOwnCompany()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyCounterModule>().UseTenantMode().UseCompanyMode()
            .UseWriteGate(NumberAdministrationGate.Instance).UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals()).Define();
        using var factory = Db.CreateFactory(definition, options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseFieldAccess(new NumberFieldAccess());
            options.UseAuditAccess(new NumberAuditReadAccess());
        });
        using var issuer = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(context =>
            {
                (context.TenantId, context.CurrentCompanyId, context.UserId) = (Tenant, CompanyA, "invoice issuer");
                context.ActiveCompanyIds.Add(CompanyB);
            }),
        });

        await issuer.SetNextNumberAsync(CcOrder.NumberSeries("private device"), 50);

        using var same = factory.CreateSystemObjectSpace("verify company audit", SpoTenantScope.ForTenant(Tenant, [CompanyA]));
        var audit = Assert.Single(await same.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        Assert.Equal(CompanyA, audit.CompanyId);
        Assert.Equal("invoice issuer", audit.Actor);
        Assert.Contains("Device=\"[withheld]\"", audit.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("private device", audit.Reason, StringComparison.Ordinal);

        using var restricted = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(context =>
                (context.TenantId, context.CurrentCompanyId, context.UserId) = (Tenant, CompanyA, "invoice reader")),
        });
        var withheld = Assert.Single(await restricted.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        Assert.Equal("[denied]", withheld.Reason);

        using var other = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(context =>
                (context.TenantId, context.CurrentCompanyId, context.UserId) = (Tenant, CompanyB, "other company reader")),
        });
        Assert.Empty(await other.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
    }

    [ConformanceFact]
    public void ASystemObjectSpaceStartsASeriesWithoutAGateInItsOwnTenantOnly()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyCounterModule>().UseCompanyMode().UseTenantMode().Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));

        using (var system = factory.CreateSystemObjectSpace("numbers", SpoTenantScope.ForTenant(Tenant)))
            system.SetNextNumber(CcTicket.NumberSeries(), 10);
        using (var user = factory.CreateObjectSpace(new SpoObjectSpaceOptions
            { Context = SpoExecutionContext.Create(b => (b.TenantId, b.CurrentCompanyId) = (Tenant, CompanyA)) }))
        {
            AssertDenied(() => user.SetNextNumber(CcTicket.NumberSeries(), 20)); // no gate on this layer
            var ticket = user.CreateObject<CcTicket>(1);
            user.CommitChanges();
            Assert.Equal(10L, ticket.Number);
        }
        using var other = factory.CreateObjectSpace(new SpoObjectSpaceOptions
            { Context = SpoExecutionContext.Create(b => (b.TenantId, b.CurrentCompanyId) = (OtherTenant, CompanyA)) });
        var first = other.CreateObject<CcTicket>(2);
        other.CommitChanges();
        Assert.Equal(1L, first.Number);
    }
}
