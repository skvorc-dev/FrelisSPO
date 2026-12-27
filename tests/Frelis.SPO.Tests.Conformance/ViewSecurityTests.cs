using System.ComponentModel;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000001")]
[SpoCompanyOwned]
public partial class VsCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000002")]
[SpoCompanyOwned]
public partial class VsInvoice : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(3)] public int Amount { get => GetPropertyValue(nameof(Amount), ref field); set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(4), SpoMaxLength(20)] public string SecretCode { get => GetPropertyValue(nameof(SecretCode), ref field); set => SetPropertyValue(nameof(SecretCode), ref field, value); } = "";
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000003")]
[SpoCompanyOwned]
public partial class VsTicket : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoAssociation("VsTicket-Customer")] public partial VsCustomer? Customer { get; set; }
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000004")]
[SpoCompanyOwned]
public partial class VsRestrictedDoc : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public bool IsPublic { get => field; set => SetPropertyValue(nameof(IsPublic), ref field, value); }

    [SpoGlobalFilter("PublicOnly")]
    public static SpoFilter PublicOnly => SpoFilter.FromLambda<VsRestrictedDoc>(d => d.IsPublic);
}

// Grouped view over company-owned VsInvoice with RowCompany in group key and Id.
[SpoView("0199e3b0-19a4-7c00-8000-000000000010")]
public partial class VsYearlyTotalView : SPOBaseView<string>, ISpoView<VsYearlyTotalView>
{
    public partial int Year { get; init; }
    public partial int Total { get; init; }

    public static IQueryable<VsYearlyTotalView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>()
         .GroupBy(i => new { CompanyId = SpoFilterContext.RowCompany, i.Year })
         .Select(g => new VsYearlyTotalView
         {
             Id = SpoViewKey.Of(g.Key.CompanyId, g.Key.Year),
             Year = g.Key.Year,
             Total = g.Sum(i => i.Amount),
         });
}

// Grouped view over company-owned VsInvoice MISSING RowCompany in group key (must fail SPO1391).
[SpoView("0199e3b0-19a4-7c00-8000-000000000011")]
public partial class VsBadGroupedView : SPOBaseView<int>, ISpoView<VsBadGroupedView>
{
    public partial int Total { get; init; }

    public static IQueryable<VsBadGroupedView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>()
         .GroupBy(i => i.Year)
         .Select(g => new VsBadGroupedView
         {
             Id = g.Key,
             Total = g.Sum(i => i.Amount),
         });
}

// A view over a column that can be withheld, of a type a missing value does not convert to.
[SpoView("0199e3b0-19a4-7c00-8000-000000000040")]
public partial class VsCodeView : SPOBaseView<int>, ISpoView<VsCodeView>
{
    public partial string Code { get; init; }

    public static IQueryable<VsCodeView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>().Select(i => new VsCodeView { Id = i.Id, Code = i.SecretCode });
}

public sealed class ViewSecurityCodeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsCustomer.SpoMetadata, VsInvoice.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VsCodeView.SpoMetadata];
}

// View joining a company-owned target (VsCustomer) from a non-company-owned main source (VsTicket).
[DefaultProperty(nameof(Title))]
[SpoView("0199e3b0-19a4-7c00-8000-000000000012")]
public partial class VsTicketView : SPOBaseView<int>, ISpoView<VsTicketView>
{
    public partial string Title { get; init; }
    public partial string? CustomerName { get; init; }

    public static IQueryable<VsTicketView> Define(ISpoViewSource s) =>
        s.Query<VsTicket>().Select(t => new VsTicketView
        {
            Id = t.Id,
            Title = t.Title,
            CustomerName = t.Customer!.Name,
        });
}

// Plain view over VsInvoice (for field-access and query-filter seam tests).
[SpoView("0199e3b0-19a4-7c00-8000-000000000013")]
public partial class VsInvoiceView : SPOBaseView<int>, ISpoView<VsInvoiceView>
{
    public partial string Number { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VsInvoiceView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>().Select(i => new VsInvoiceView
        {
            Id = i.Id,
            Number = i.Number,
            Amount = i.Amount,
        });
}

// View whose WHERE filters on SecretCode (for field-access filter-dependency refusal test).
[SpoView("0199e3b0-19a4-7c00-8000-000000000014")]
public partial class VsFilteredInvoiceView : SPOBaseView<int>, ISpoView<VsFilteredInvoiceView>
{
    public partial string Number { get; init; }

    public static IQueryable<VsFilteredInvoiceView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>()
         .Where(i => i.SecretCode == "VIP")
         .Select(i => new VsFilteredInvoiceView
         {
             Id = i.Id,
             Number = i.Number,
         });
}

// View over VsRestrictedDoc WITHOUT any rule (must fail activation with SPO1339).
[SpoView("0199e3b0-19a4-7c00-8000-000000000015")]
public partial class VsRestrictedDocNoRuleView : SPOBaseView<int>, ISpoView<VsRestrictedDocNoRuleView>
{
    public partial string Title { get; init; }
    public partial bool IsPublic { get; init; }

    public static IQueryable<VsRestrictedDocNoRuleView> Define(ISpoViewSource s) =>
        s.Query<VsRestrictedDoc>().Select(d => new VsRestrictedDocNoRuleView
        {
            Id = d.Id,
            Title = d.Title,
            IsPublic = d.IsPublic,
        });
}

// View over VsRestrictedDoc WITH [SpoViewFilter].
[SpoView("0199e3b0-19a4-7c00-8000-000000000016")]
public partial class VsRestrictedDocFilteredView : SPOBaseView<int>, ISpoView<VsRestrictedDocFilteredView>
{
    public partial string Title { get; init; }
    public partial bool IsPublic { get; init; }

    [SpoViewFilter]
    public static SpoFilter OnlyPublic => SpoFilter.FromLambda<VsRestrictedDocFilteredView>(v => v.IsPublic);

    public static IQueryable<VsRestrictedDocFilteredView> Define(ISpoViewSource s) =>
        s.Query<VsRestrictedDoc>().Select(d => new VsRestrictedDocFilteredView
        {
            Id = d.Id,
            Title = d.Title,
            IsPublic = d.IsPublic,
        });
}

// View over VsRestrictedDoc WITH [SpoViewUnrestricted] (opts out of row/field rules, never tenant/company).
[SpoViewUnrestricted("executive summary counts")]
[SpoView("0199e3b0-19a4-7c00-8000-000000000017")]
public partial class VsRestrictedDocUnrestrictedView : SPOBaseView<int>, ISpoView<VsRestrictedDocUnrestrictedView>
{
    public partial string Title { get; init; }
    public partial bool IsPublic { get; init; }

    public static IQueryable<VsRestrictedDocUnrestrictedView> Define(ISpoViewSource s) =>
        s.Query<VsRestrictedDoc>().Select(d => new VsRestrictedDocUnrestrictedView
        {
            Id = d.Id,
            Title = d.Title,
            IsPublic = d.IsPublic,
        });
}

// View over VsInvoice marked [SpoViewUnrestricted] (for field-access opt-out test).
[SpoViewUnrestricted("billing totals")]
[SpoView("0199e3b0-19a4-7c00-8000-000000000018")]
public partial class VsUnrestrictedInvoiceView : SPOBaseView<int>, ISpoView<VsUnrestrictedInvoiceView>
{
    public partial string Number { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VsUnrestrictedInvoiceView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>().Select(i => new VsUnrestrictedInvoiceView
        {
            Id = i.Id,
            Number = i.Number,
            Amount = i.Amount,
        });
}

// Parent with a collection child that has a global filter (P1.F19.2b).
[SpoEntity("0199e3b0-19a4-7c00-8000-000000000005")]
public partial class VsFolder : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("VsFolder-Items")] public partial SpoCollection<VsRestrictedItem> Items { get; }
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000006")]
public partial class VsRestrictedItem : SPOObject<int>
{
    [SpoField(1), SpoAssociation("VsFolder-Items")] public partial VsFolder? Folder { get; set; }
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }

    [SpoGlobalFilter("VisibleOnly")]
    public static SpoFilter VisibleOnly => SpoFilter.FromLambda<VsRestrictedItem>(x => x.Visible);
}

[SpoView("0199e3b0-19a4-7c00-8000-000000000019")]
public partial class VsFolderWithItemsView : SPOBaseView<int>, ISpoView<VsFolderWithItemsView>
{
    public partial string Name { get; init; }

    public static IQueryable<VsFolderWithItemsView> Define(ISpoViewSource s) =>
        s.Query<VsFolder>()
         .Where(f => f.Items.Any())
         .Select(f => new VsFolderWithItemsView { Id = f.Id, Name = f.Name });
}

[SpoView("0199e3b0-19a4-7c00-8000-000000000020")]
public partial class VsNumberKeyView : SPOBaseView<string>, ISpoView<VsNumberKeyView>
{
    public partial string Number { get; init; }
    public partial int Total { get; init; }

    public static IQueryable<VsNumberKeyView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>()
         .GroupBy(i => new { CompanyId = SpoFilterContext.RowCompany, i.Number })
         .Select(g => new VsNumberKeyView
         {
             Id = SpoViewKey.Of(g.Key.CompanyId, g.Key.Number),
             Number = g.Key.Number,
             Total = g.Sum(i => i.Amount),
         });
}

// A view column computed from a source field: it follows the grant of that field.
[SpoView("0199e3b0-19a4-7c00-8000-000000000021")]
public partial class VsTwiceInvoiceView : SPOBaseView<int>, ISpoView<VsTwiceInvoiceView>
{
    public partial string Number { get; init; }
    public partial int Twice { get; init; }

    public static IQueryable<VsTwiceInvoiceView> Define(ISpoViewSource s) =>
        s.Query<VsInvoice>().Select(i => new VsTwiceInvoiceView
        {
            Id = i.Id,
            Number = i.Number,
            Twice = i.Amount * 2,
        });
}

// Two own-table siblings with a column of the same name: a view narrowed to one of them reads that one's field.
[SpoEntity("0199e3b0-19a4-7c00-8000-000000000030")]
public abstract partial class VsAsset : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000031"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class VsMachine : VsAsset
{
    [SpoField(2)] public int Value { get => GetPropertyValue(nameof(Value), ref field); set => SetPropertyValue(nameof(Value), ref field, value); }
}

[SpoEntity("0199e3b0-19a4-7c00-8000-000000000032"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class VsVehicle : VsAsset
{
    [SpoField(3)] public int Value { get => GetPropertyValue(nameof(Value), ref field); set => SetPropertyValue(nameof(Value), ref field, value); }
}

[SpoView("0199e3b0-19a4-7c00-8000-000000000033")]
public partial class VsVehicleValueView : SPOBaseView<Guid>, ISpoView<VsVehicleValueView>
{
    public partial string Name { get; init; }
    public partial int Value { get; init; }

    public static IQueryable<VsVehicleValueView> Define(ISpoViewSource s) =>
        s.Query<VsAsset>().OfType<VsVehicle>().Select(v => new VsVehicleValueView { Id = v.Id, Name = v.Name, Value = v.Value });
}

public sealed class ViewSecuritySiblingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsAsset.SpoMetadata, VsMachine.SpoMetadata, VsVehicle.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VsVehicleValueView.SpoMetadata];
}

public sealed class ViewSecurityChildFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsFolder.SpoMetadata, VsRestrictedItem.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VsFolderWithItemsView.SpoMetadata];
}

public sealed class ViewSecurityCoreModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsCustomer.SpoMetadata, VsInvoice.SpoMetadata, VsTicket.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VsYearlyTotalView.SpoMetadata, VsTicketView.SpoMetadata, VsInvoiceView.SpoMetadata, VsFilteredInvoiceView.SpoMetadata, VsUnrestrictedInvoiceView.SpoMetadata, VsNumberKeyView.SpoMetadata, VsTwiceInvoiceView.SpoMetadata];
}

public sealed class ViewSecurityBadGroupModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsInvoice.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VsBadGroupedView.SpoMetadata];
}

public sealed class ViewSecurityRestrictedNoRuleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsRestrictedDoc.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VsRestrictedDocNoRuleView.SpoMetadata];
}

public sealed class ViewSecurityRestrictedRulesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VsRestrictedDoc.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VsRestrictedDocFilteredView.SpoMetadata, VsRestrictedDocUnrestrictedView.SpoMetadata];
}

/// <summary>
/// Tenant, company, row and field security rules for read-only database views (card P1.F19.4, D-100, D-88).
/// </summary>
public abstract class ViewSecurityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0199e3b0-19a4-7c00-8000-00000000a001");
    private static readonly Guid TenantB = new("0199e3b0-19a4-7c00-8000-00000000b002");
    private static readonly Guid Co1 = new("0199e3b0-19a4-7c00-8000-00000000c001");
    private static readonly Guid Co2 = new("0199e3b0-19a4-7c00-8000-00000000c002");

    private static ISpoExecutionContext Ctx(Guid tenant, Guid currentCompany, params Guid[] extraCompanies) =>
        SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
            b.CurrentCompanyId = currentCompany;
            foreach (var c in extraCompanies)
                b.ActiveCompanyIds.Add(c);
        });

    private SpoModel BuildCoreModel(ISpoQueryFilter? qf = null, ISpoFieldAccess? fa = null, ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder()
            .AddModule<ViewSecurityCoreModule>()
            .UseTenantMode()
            .UseCompanyMode();
        if (qf is not null)
            builder.UseQueryFilter(qf);
        if (fa is not null)
            builder.UseFieldAccess(fa);
        if (trace is not null)
            builder.UseTrace(trace);
        return builder.Build(NewProvider());
    }

    [ConformanceFact]
    public async Task ACursorPageOfAViewReadsAWithheldColumnAsTheListDoes()
    {
        var model = new SpoModelBuilder().AddModule<ViewSecurityCodeModule>().UseTenantMode().UseCompanyMode()
            .UseFieldAccess(new DenyFields(nameof(VsInvoice.SecretCode))).Build(NewProvider());
        using var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1));
        var invoice = s.CreateObject<VsInvoice>(1);
        (invoice.Number, invoice.Year, invoice.Amount, invoice.SecretCode) = ("INV-1", 2026, 500, "VIP");
        s.CommitChanges();
        var views = s.Query<VsCodeView>().OrderBy(v => v.Id);

        Assert.Equal(string.Empty, Assert.Single(views.ToList()).Code);
        Assert.Equal(string.Empty, Assert.Single(views.ToPageAfter(null, 10).Items).Code);
        Assert.Equal(string.Empty, Assert.Single((await views.ToPageAfterAsync(null, 10)).Items).Code);
    }

    [ConformanceFact]
    public async Task GroupedViewIsolatesTenantsAndCompaniesAndRefusesMissingCompanyInGroupKey()
    {
        // Missing RowCompany in GroupBy fails activation with SPO1391.
        var bad = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ViewSecurityBadGroupModule>().UseTenantMode().UseCompanyMode().Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewGroupedCompanyMissing, bad.Code);
        Assert.Contains(nameof(VsBadGroupedView), bad.Message, StringComparison.Ordinal);

        var model = BuildCoreModel();
        // Hidden tenant & company columns appear in the view's schema DDL, never in the result object.
        var groupedSchema = model.Schema.Views.Single(v => v.ClrName.EndsWith(nameof(VsYearlyTotalView), StringComparison.Ordinal));
        Assert.Contains("tenant", groupedSchema.Select, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("company", groupedSchema.Select, StringComparison.OrdinalIgnoreCase);

        // Seed two tenants × two companies.
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var i1 = s.CreateObject<VsInvoice>(1); (i1.Number, i1.Year, i1.Amount, i1.SecretCode) = ("A1-1", 2026, 100, "VIP");
            var i2 = s.CreateObject<VsInvoice>(2); (i2.Number, i2.Year, i2.Amount, i2.SecretCode) = ("A1-2", 2026, 50, "STD");
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co2)))
        {
            var i3 = s.CreateObject<VsInvoice>(3); (i3.Number, i3.Year, i3.Amount, i3.SecretCode) = ("A2-1", 2026, 300, "VIP");
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantB, Co1)))
        {
            var i4 = s.CreateObject<VsInvoice>(1); (i4.Number, i4.Year, i4.Amount, i4.SecretCode) = ("B1-1", 2026, 900, "VIP");
            s.CommitChanges();
        }

        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var rows = await s.Query<VsYearlyTotalView>().ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal(SpoViewKey.Of(Co1, 2026), row.Id);
            Assert.Equal(2026, row.Year);
            Assert.Equal(150, row.Total);
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co2)))
        {
            var rows = await s.Query<VsYearlyTotalView>().ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal(300, row.Total);
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1, Co2)))
        {
            var rows = await s.Query<VsYearlyTotalView>().OrderBy(v => v.Total).ToListAsync();
            Assert.Equal([150, 300], rows.Select(r => r.Total));
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantB, Co1)))
        {
            var rows = await s.Query<VsYearlyTotalView>().ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal(900, row.Total);
        }
    }

    [ConformanceFact]
    public async Task JoinedCompanyOwnedSourceDropsInactiveCompanyRowsAndKeepsNullJoinRows()
    {
        var model = BuildCoreModel();

        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var c1 = s.CreateObject<VsCustomer>(1); c1.Name = "Co1Cust";
            var t1 = s.CreateObject<VsTicket>(1); (t1.Title, t1.Customer) = ("T1-Co1", c1);
            var t3 = s.CreateObject<VsTicket>(3); (t3.Title, t3.Customer) = ("T3-None", null);
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co2)))
        {
            var c2 = s.CreateObject<VsCustomer>(2); c2.Name = "Co2Cust";
            var t2 = s.CreateObject<VsTicket>(2); (t2.Title, t2.Customer) = ("T2-Co2", c2);
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantB, Co1)))
        {
            var cb = s.CreateObject<VsCustomer>(1); cb.Name = "TenantBCust";
            var t4 = s.CreateObject<VsTicket>(4); (t4.Title, t4.Customer) = ("T4-TenantB", cb);
            s.CommitChanges();
        }

        // As (TenantA, Co1): T1 (Co1) and T3 (null customer) are visible; T2 (Co2) is dropped from rows, count, and GetObjectByKey; T4 (TenantB) is isolated.
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var rows = await s.Query<VsTicketView>().OrderBy(v => v.Id).ToListAsync();
            Assert.Equal([(1, "T1-Co1", "Co1Cust"), (3, "T3-None", (string?)null)], rows.Select(r => (r.Id, r.Title, r.CustomerName)));
            Assert.Equal(2, await s.Query<VsTicketView>().CountAsync());
            Assert.NotNull(await s.GetObjectByKeyAsync<VsTicketView>(1));
            Assert.Null(await s.GetObjectByKeyAsync<VsTicketView>(2));
            Assert.NotNull(await s.GetObjectByKeyAsync<VsTicketView>(3));
            Assert.Null(await s.GetObjectByKeyAsync<VsTicketView>(4));
        }

        // As (TenantA, Co2): T2 (Co2) is visible; T1 (Co1) and T3 (Co1) are dropped.
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co2)))
        {
            var rows = await s.Query<VsTicketView>().OrderBy(v => v.Id).ToListAsync();
            Assert.Equal([(2, "T2-Co2", "Co2Cust")], rows.Select(r => (r.Id, r.Title, r.CustomerName)));
            Assert.Equal(1, await s.Query<VsTicketView>().CountAsync());
            Assert.Null(await s.GetObjectByKeyAsync<VsTicketView>(1));
            Assert.Null(await s.GetObjectByKeyAsync<VsTicketView>(3));
        }
    }

    private sealed class InvoiceOnlyQueryFilter(bool alsoFilterView) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (type.ClrName == VsInvoice.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<VsInvoice>(i => i.Amount >= 100);
            if (alsoFilterView && type.ClrName == VsInvoiceView.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<VsInvoiceView>(v => v.Amount >= 100);
            if (alsoFilterView && type.ClrName == VsYearlyTotalView.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<VsYearlyTotalView>(v => v.Total >= 100);
            if (alsoFilterView && type.ClrName == VsFilteredInvoiceView.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<VsFilteredInvoiceView>(v => v.Number != "");
            return null;
        }
    }

    [ConformanceFact]
    public async Task RowRulesFailClosedAtActivationAndUnrestrictedLogsReasonWhileKeepingTenantAndCompanyScope()
    {
        // Global filter on VsRestrictedDoc without view rule fails closed with SPO1339.
        var noRule = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ViewSecurityRestrictedNoRuleModule>().UseTenantMode().UseCompanyMode().Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, noRule.Code);
        Assert.Contains(nameof(VsRestrictedDoc), noRule.Message, StringComparison.Ordinal);

        // Query filter on VsInvoice without rule for VsInvoiceView fails closed with SPO1339.
        var noSeamRule = Assert.Throws<SpoModelException>(() => BuildCoreModel(qf: new InvoiceOnlyQueryFilter(alsoFilterView: false)));
        Assert.Equal(SpoModelException.ViewSourceRestricted, noSeamRule.Code);
        Assert.Contains(nameof(VsInvoice), noSeamRule.Message, StringComparison.Ordinal);

        // With [SpoViewFilter] and [SpoViewUnrestricted], activation succeeds and logs ViewUnrestricted with the reason.
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder()
            .AddModule<ViewSecurityRestrictedRulesModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTrace(trace)
            .Build(NewProvider());

        var unrestrictedLog = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.ViewUnrestricted);
        Assert.Contains("executive summary counts", unrestrictedLog.Message, StringComparison.Ordinal);

        // Seed TenantA/Co1 (public + private) and TenantB/Co1 (public + private).
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var d1 = s.CreateObject<VsRestrictedDoc>(1); (d1.Title, d1.IsPublic) = ("A-Pub", true);
            var d2 = s.CreateObject<VsRestrictedDoc>(2); (d2.Title, d2.IsPublic) = ("A-Priv", false);
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantB, Co1)))
        {
            var d3 = s.CreateObject<VsRestrictedDoc>(3); (d3.Title, d3.IsPublic) = ("B-Pub", true);
            var d4 = s.CreateObject<VsRestrictedDoc>(4); (d4.Title, d4.IsPublic) = ("B-Priv", false);
            s.CommitChanges();
        }

        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            // [SpoViewFilter] hides private rows.
            var filtered = await s.Query<VsRestrictedDocFilteredView>().OrderBy(v => v.Id).ToListAsync();
            Assert.Equal(["A-Pub"], filtered.Select(v => v.Title));
            Assert.Null(await s.GetObjectByKeyAsync<VsRestrictedDocFilteredView>(2));

            // [SpoViewUnrestricted] sees private rows of TenantA/Co1, but NEVER TenantB's rows!
            var unrestricted = await s.Query<VsRestrictedDocUnrestrictedView>().OrderBy(v => v.Id).ToListAsync();
            Assert.Equal(["A-Pub", "A-Priv"], unrestricted.Select(v => v.Title));
            Assert.Null(await s.GetObjectByKeyAsync<VsRestrictedDocUnrestrictedView>(3));
        }
    }

    private sealed class DenyFields(params string[] denied) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && denied.Contains(field.ClrName) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public async Task FieldAccessWithholdsDeniedSourceFieldsAndRefusesFilterOrSortAndWhereDependencies()
    {
        var trace = new RecordingTrace();
        var model = BuildCoreModel(fa: new DenyFields(nameof(VsInvoice.Amount), nameof(VsInvoice.SecretCode)), trace: trace);

        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var i1 = s.CreateObject<VsInvoice>(1); (i1.Number, i1.Year, i1.Amount, i1.SecretCode) = ("INV-1", 2026, 500, "VIP");
            s.CommitChanges();
        }

        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var before = trace.Entries.Count;
            // Reading VsInvoiceView succeeds; Amount is withheld (not selected in SQL, default on instance).
            var rows = await s.Query<VsInvoiceView>().ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal("INV-1", row.Number);
            Assert.Equal(0, row.Amount);
            var sqls = trace.Entries.Skip(before).Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is not null).Select(e => e.Command!.Sql).ToList();
            Assert.NotEmpty(sqls);
            Assert.All(sqls, sql => Assert.DoesNotContain("Amount", sql, StringComparison.OrdinalIgnoreCase));

            // Filtering or sorting on the withheld view property throws SpoFieldNotGrantedException (SPO1169).
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsInvoiceView>().Where(v => v.Amount > 0).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsInvoiceView>().OrderBy(v => v.Amount).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsInvoiceView>().OrderBy("Amount").ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsInvoiceView>().Where(SpoFilter.Parse<VsInvoiceView>("Amount gt 0")).ToList());

            // A view whose WHERE filters on a denied source field (SecretCode) refuses even Count() and GetObjectByKey!
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsFilteredInvoiceView>().Count());
            Assert.Throws<SpoFieldNotGrantedException>(() => s.GetObjectByKey<VsFilteredInvoiceView>(1));

            // [SpoViewUnrestricted] opts out of field access and reads Amount, while still filtering by tenant & company.
            var un = Assert.Single(await s.Query<VsUnrestrictedInvoiceView>().ToListAsync());
            Assert.Equal(500, un.Amount);
        }
    }

    private sealed class DenyFieldOf(string typeName, string denied) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == typeName && field.ClrName == denied ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // A view narrowed with OfType<T>() follows the grant of T's own field, not of a sibling class's field of the same name.
    [ConformanceFact]
    public async Task AViewNarrowedToAClassFollowsTheGrantOfThatClassesFieldNotOfASiblings()
    {
        var model = new SpoModelBuilder().AddModule<ViewSecuritySiblingModule>()
            .UseFieldAccess(new DenyFieldOf(VsMachine.SpoMetadata.ClrName, nameof(VsMachine.Value))).Build(NewProvider());
        using (var s = Db.OpenObjectSpace(model))
        {
            var vehicle = s.CreateObject<VsVehicle>();
            (vehicle.Name, vehicle.Value) = ("Van", 7);
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model))
        {
            var row = Assert.Single(await s.Query<VsVehicleValueView>().ToListAsync());
            Assert.Equal(7, row.Value);
            Assert.Single(s.Query<VsVehicleValueView>().Where(v => v.Value == 7).ToList());
        }
    }

    [ConformanceFact]
    public async Task AComputedViewColumnFollowsTheGrantOfItsSourceField()
    {
        var model = BuildCoreModel(fa: new DenyFields(nameof(VsInvoice.Amount)));
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var i1 = s.CreateObject<VsInvoice>(1); (i1.Number, i1.Year, i1.Amount, i1.SecretCode) = ("INV-1", 2026, 500, "VIP");
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var row = Assert.Single(await s.Query<VsTwiceInvoiceView>().ToListAsync());
            Assert.Equal("INV-1", row.Number);
            Assert.Equal(0, row.Twice);
            Assert.Throws<SpoFieldNotGrantedException>(() => s.Query<VsTwiceInvoiceView>().Where(v => v.Twice > 0).ToList());
        }
        using (var s = Db.OpenObjectSpace(BuildCoreModel(), Ctx(TenantA, Co1)))
            Assert.Equal(1000, Assert.Single(await s.Query<VsTwiceInvoiceView>().ToListAsync()).Twice);
    }

    [ConformanceFact]
    public async Task CombinedKeyFullWidthCharactersAndChildGlobalFilterFailClosed()
    {
        // A view over a parent whose collection child has a global filter fails closed at activation (SPO1339, card P1.F19.2b).
        var err = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ViewSecurityChildFilterModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, err.Code);
        Assert.Contains(nameof(VsRestrictedItem), err.Message, StringComparison.Ordinal);

        // Full-width pipe/backslash/quote in combined keys stay distinct from ASCII and match SpoViewKey.Of.
        var model = BuildCoreModel();
        string[] numbers = ["a|b", "a\uFF5Cb", "a\\b", "a\uFF3Cb", "a'b", "a\uFF07b"];
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            for (var i = 0; i < numbers.Length; i++)
            {
                var inv = s.CreateObject<VsInvoice>(i + 1);
                (inv.Number, inv.Year, inv.Amount, inv.SecretCode) = (numbers[i], 2026, (i + 1) * 10, "OK");
            }
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1)))
        {
            var rows = await s.Query<VsNumberKeyView>().OrderBy(v => v.Total).ToListAsync();
            Assert.Equal(numbers.Length, rows.Count);
            Assert.Equal(numbers.Length, rows.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
            for (var i = 0; i < numbers.Length; i++)
                Assert.Equal(SpoViewKey.Of(Co1, numbers[i]), rows[i].Id);
        }
    }
}
