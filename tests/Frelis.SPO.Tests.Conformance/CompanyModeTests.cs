using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A company-owned customer with a reference to a shared country.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e01")]
public partial class CmCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("CmCustomer-Country")] public partial CmCountry? Country { get; set; }
}

/// <summary>A shared class: every company of the tenant sees its rows.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e02")]
public partial class CmCountry : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A company-owned invoice: a customer, aggregated lines and tags linked many-to-many.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e03")]
public partial class CmInvoice : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoAssociation("CmInvoice-Customer")] public partial CmCustomer? Customer { get; set; }
    [SpoField(4), SpoAssociation("CmInvoice-Note"), SpoAggregated] public partial CmNote? Note { get; set; }

    [SpoAssociation("CmLine-Invoice"), SpoAggregated] public partial SpoCollection<CmLine> Lines { get; }
    [SpoAssociation("CmInvoice-Tags")] public partial SpoCollection<CmTag> Tags { get; }
}

/// <summary>A line owned by its invoice.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e04")]
public partial class CmLine : SPOLiteObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("CmLine-Invoice")] public partial CmInvoice? Invoice { get; set; }
}

/// <summary>A company-owned tag with a string key.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e05")]
[SpoMaxLength(40)]
public partial class CmTag : SPOLiteObject<string>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("CmInvoice-Tags")] public partial SpoCollection<CmInvoice> Invoices { get; }
}

/// <summary>A note owned by its invoice through the invoice's aggregated reference.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5e06")]
public partial class CmNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoAssociation("CmInvoice-Note")] public partial SpoCollection<CmInvoice> Invoices { get; }
}

public sealed class CompanyModeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [CmCustomer.SpoMetadata, CmCountry.SpoMetadata, CmInvoice.SpoMetadata, CmLine.SpoMetadata, CmTag.SpoMetadata, CmNote.SpoMetadata];
}

/// <summary>
/// Company mode in every path (card P1.F10.5a-2, D-88, D-156, D-157): two companies of one tenant hold rows in the same tables; an
/// ObjectSpace reads, counts, sums, updates and deletes only the rows of its active companies, keyed paths included, and stamps a new
/// row with the current company, or with its owner's for an aggregated child and a link row. Company A has the ids 1 and 2, company B
/// the ids 11 and 12, as an Id belongs to one company (D-156).
/// </summary>
public abstract class CompanyModeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000001a1");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000001ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000001cb");
    private static readonly Guid CompanyC = new("0195f3a0-0000-7000-8000-0000000001cc");

    private readonly RecordingTrace _trace = new();
    private readonly bool remote = fixture.IsRemote;

    private SpoModel Model(bool tenantMode = false)
    {
        var builder = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTrace(_trace);
        return (tenantMode ? builder.UseTenantMode() : builder).Build(NewProvider());
    }

    // An ObjectSpace whose current company is the first; the others are active too.
    private ISpoObjectSpace Open(SpoModel model, Guid current, params Guid[] alsoActive) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            if (model.TenantMode)
                b.TenantId = Tenant;
            b.CurrentCompanyId = current;
            foreach (var company in alsoActive)
                b.ActiveCompanyIds.Add(company);
        }));

    // Per company: customer, invoice with two lines (one for B) and a tag linked to the invoice; a shared country.
    private SpoModel Seeded(bool tenantMode = false)
    {
        var model = Model(tenantMode);
        using (var shared = Open(model, CompanyA))
        {
            shared.CreateObject<CmCountry>(1).Name = "shared";
            shared.CommitChanges();
        }
        foreach (var (company, prefix, at, amount) in new[] { (CompanyA, "a", 1, 10), (CompanyB, "b", 11, 100) })
        {
            using var space = Open(model, company);
            var customer = space.CreateObject<CmCustomer>(at);
            customer.Name = prefix + "-customer";
            customer.Country = space.GetObjectByKey<CmCountry>(1);
            var invoice = space.CreateObject<CmInvoice>(at);
            invoice.Text = prefix + "1";
            invoice.Amount = amount;
            invoice.Customer = customer;
            var second = space.CreateObject<CmInvoice>(at + 1);
            second.Text = prefix + "2";
            second.Amount = amount + 1;
            invoice.Lines.Add(space.CreateObject<CmLine>(at));
            if (company == CompanyA)
                invoice.Lines.Add(space.CreateObject<CmLine>(at + 1));
            var tag = space.CreateObject<CmTag>(prefix + "-tag");
            tag.Name = prefix;
            invoice.Tags.Add(tag);
            space.CommitChanges();
        }
        return model;
    }

    private bool InCompany(string table, string id, Guid company) =>
        Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\" WHERE \"Id\" = {id} AND \"CompanyId\" = {Db.GuidLiteral(company)}"),
            System.Globalization.CultureInfo.InvariantCulture) == 1;

    private int Rows(string sql) => Convert.ToInt32(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void CloningUsesTheCurrentTenantAndCompany()
    {
        var model = Seeded(tenantMode: true);
        using var space = Open(model, CompanyB, CompanyA);
        var source = Assert.IsType<CmCustomer>(space.GetObjectByKey<CmCustomer>(1));
        var copy = space.Clone(source, new SpoCloneOptions { KeyFactory = _ => 47 });
        space.CommitChanges();
        Assert.Equal(CompanyA, space.GetCompanyOf(source));
        Assert.Equal(CompanyB, space.GetCompanyOf(copy));
        Assert.Equal(Tenant, space.GetTenantOf(copy));
        Assert.Equal(source.Name, copy.Name);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQuerySeesTheActiveCompaniesOnly(bool tenantMode)
    {
        var model = Seeded(tenantMode);
        using var a = Open(model, CompanyA);
        using var both = Open(model, CompanyA, CompanyB);
        using var b = Open(model, CompanyB);

        Assert.Equal(["a1", "a2"], a.Query<CmInvoice>().OrderBy(x => x.Id).Select(x => x.Text).ToList());
        Assert.Equal(["a1", "a2", "b1", "b2"], both.Query<CmInvoice>().OrderBy(x => x.Id).Select(x => x.Text).ToList());
        Assert.Equal(["b1", "b2"], b.Query<CmInvoice>().OrderBy(x => x.Id).Select(x => x.Text).ToList());
        // An OR in the filter cannot widen the scope.
        Assert.Equal(["a1", "a2"], a.Query<CmInvoice>().Where(x => x.Text == "b1" || x.Amount > 0).OrderBy(x => x.Id).Select(x => x.Text).ToList());
        Assert.Null(a.FindObject<CmInvoice>(x => x.Text == "b1"));
        Assert.Equal("b1", both.FindObject<CmInvoice>(x => x.Text == "b1")!.Text);
        // A shared class is seen by every company.
        Assert.Equal(1, a.Query<CmCountry>().Count());
        Assert.Equal(1, b.Query<CmCountry>().Count());
    }

    [ConformanceFact]
    public void AHandleFollowsTheReadersActiveCompanySet()
    {
        var model = Seeded(tenantMode: true);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB);
        using var both = Open(model, CompanyA, CompanyB);
        var invoiceB = b.GetObjectByKey<CmInvoice>(11)!;
        var handle = b.GetObjectHandle(invoiceB);
        Assert.Null(a.GetObjectByHandle(handle));
        Assert.Same(invoiceB, b.GetObjectByHandle(handle));
        Assert.Equal(11, Assert.IsType<CmInvoice>(both.GetObjectByHandle(handle)).Id);
    }

    [ConformanceFact]
    public void ChildTotalsUseTheSameCompanyScopeAsTheInvoiceQuery()
    {
        var model = Seeded(tenantMode: true);
        using var a = Open(model, CompanyA);
        using var b = Open(model, CompanyB);
        using var both = Open(model, CompanyA, CompanyB);
        a.GetObjectByKey<CmLine>(1)!.Amount = 10;
        a.CommitChanges();
        b.GetObjectByKey<CmLine>(11)!.Amount = 100;
        b.CommitChanges();

        var filter = SpoFilter.FromLambda<CmInvoice>(invoice => invoice.Lines.Sum(line => line.Amount) >= 100);
        Assert.Empty(a.Query<CmInvoice>().Where(filter).Select(invoice => invoice.Id).ToList());
        Assert.Equal([11], b.Query<CmInvoice>().Where(filter).Select(invoice => invoice.Id).ToList());
        Assert.Equal([11], both.Query<CmInvoice>().Where(filter).Select(invoice => invoice.Id).ToList());

        var sorted = both.Query<CmInvoice>().OrderByDescending(invoice => invoice.Lines.Sum(line => line.Amount))
            .ThenBy(invoice => invoice.Id).Take(2)
            .Select(invoice => new { invoice.Id, Total = invoice.Lines.Sum(line => line.Amount) }).ToList();
        Assert.Equal([(11, 100), (1, 10)], sorted.Select(row => (row.Id, row.Total)).ToArray());

        if (!remote)
        {
            var sql = both.Query<CmInvoice>().Where(filter).Select(invoice => new { invoice.Id }).ToSqlString().Text;
            var identifiers = sql.Replace("\"", "", StringComparison.Ordinal)
                .Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            Assert.Contains("_c1.CompanyId", identifiers, StringComparison.Ordinal);
            Assert.Contains("_c1.TenantId", identifiers, StringComparison.Ordinal);
        }
    }

    [ConformanceFact]
    public void CountAnySumGroupByAndPagingCoverTheActiveCompaniesOnly()
    {
        var model = Seeded();
        using var a = Open(model, CompanyA);
        using var both = Open(model, CompanyB, CompanyA);

        Assert.Equal(2, a.Query<CmInvoice>().Count());
        Assert.Equal(4, both.Query<CmInvoice>().Count());
        Assert.False(a.Query<CmInvoice>().Any(x => x.Amount >= 100));
        Assert.Equal(21, a.Query<CmInvoice>().Sum(x => x.Amount));
        Assert.Equal(222, both.Query<CmInvoice>().Sum(x => x.Amount));
        Assert.Equal(11, a.Query<CmInvoice>().Max(x => x.Amount));
        Assert.Equal([(10, 1), (11, 1)], a.Query<CmInvoice>().GroupBy(x => x.Amount).Select(g => new { g.Key, Count = g.Count() })
            .ToList().Select(g => (g.Key, g.Count)).OrderBy(g => g.Key).ToList());
        Assert.Equal(["a2"], a.Query<CmInvoice>().OrderBy(x => x.Id).Skip(1).Take(5).Select(x => x.Text).ToList());
        Assert.Equal(10.5, a.Query<CmInvoice>().Average(x => x.Amount));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeyedReadOfARowOfAnInactiveCompanyFindsNoRow(bool tenantMode)
    {
        var model = Seeded(tenantMode);
        using var a = Open(model, CompanyA);

        Assert.Equal("a1", a.GetObjectByKey<CmInvoice>(1)!.Text);
        Assert.Null(a.GetObjectByKey<CmInvoice>(11));
        Assert.Null(a.GetObjectByKey<CmTag>("b-tag"));
        a.ExecuteInTransaction(_ => Assert.Null(a.GetForUpdate<CmInvoice>(11, SpoLockMode.Exclusive)));
        using var both = Open(model, CompanyA, CompanyB);
        Assert.Equal("b1", both.GetObjectByKey<CmInvoice>(11)!.Text);
        both.ExecuteInTransaction(_ => Assert.Equal("b1", both.GetForUpdate<CmInvoice>(11, SpoLockMode.Exclusive)!.Text));
    }

    [ConformanceFact]
    public void ReferencesCollectionsAndLinksLoadTheActiveCompaniesRows()
    {
        var model = Seeded();
        using var a = Open(model, CompanyA);

        var invoice = a.GetObjectByKey<CmInvoice>(1)!;
        Assert.Equal("a-customer", invoice.Customer!.Name);
        Assert.Equal("shared", invoice.Customer.Country!.Name);
        Assert.Equal([1, 2], invoice.Lines.Select(l => l.Id).Order());
        Assert.Equal(["a-tag"], invoice.Tags.Select(t => t.Id));
        Assert.Equal([1], a.GetObjectByKey<CmTag>("a-tag")!.Invoices.Select(i => i.Id));
        using var included = Open(model, CompanyA);
        Assert.Equal(["a-customer"], included.Query<CmInvoice>().Include(x => x.Customer).Where(x => x.Id == 1).ToList().Select(x => x.Customer!.Name));
        using var b = Open(model, CompanyB);
        Assert.Equal([11], b.GetObjectByKey<CmInvoice>(11)!.Lines.Select(l => l.Id));
        Assert.Equal(["b-tag"], b.GetObjectByKey<CmInvoice>(11)!.Tags.Select(t => t.Id));
    }

    [ConformanceFact]
    public void ReloadAndRefreshReadTheActiveCompaniesRows()
    {
        var model = Seeded();
        using var a = Open(model, CompanyA);
        var one = a.GetObjectByKey<CmInvoice>(1)!;
        one.Text = "changed";

        a.ReloadObject(one);
        Assert.Equal("a1", one.Text);
        // The row moves to company B behind the ObjectSpace's back: it is gone for an ObjectSpace of company A.
        var two = a.GetObjectByKey<CmInvoice>(2)!;
        Db.Execute($"UPDATE \"CmInvoice\" SET \"CompanyId\" = {Db.GuidLiteral(CompanyB)} WHERE \"Id\" = 2");
        Assert.Equal(SpoObjectSpaceException.ReloadRowGone, Assert.Throws<SpoObjectSpaceException>(() => a.ReloadObject(two)).Code);
        a.Refresh();
        Assert.Equal(["a1"], a.Query<CmInvoice>().Select(x => x.Text).ToList());
    }

    [ConformanceFact]
    public void AnUpdateOrDeleteOfARowNowInAnInactiveCompanyChangesNoRow()
    {
        var model = Seeded();
        using var a = Open(model, CompanyA);
        var invoice = a.GetObjectByKey<CmInvoice>(2)!;
        // Forged: the row moves to company C, which the ObjectSpace does not see.
        Db.Execute($"UPDATE \"CmInvoice\" SET \"CompanyId\" = {Db.GuidLiteral(CompanyC)} WHERE \"Id\" = 2");

        invoice.Text = "stolen";
        Assert.Equal(SpoObjectSpaceException.RowMissing, Assert.Throws<SpoObjectSpaceException>(a.CommitChanges).Code);
        a.Rollback();
        a.Delete(invoice);
        Assert.Equal(SpoObjectSpaceException.RowMissing, Assert.Throws<SpoObjectSpaceException>(a.CommitChanges).Code);
        Assert.Equal("a2", Db.Scalar("SELECT \"Text\" FROM \"CmInvoice\" WHERE \"Id\" = 2"));
    }

    [ConformanceFact]
    public void UpdateAndDeleteReachRowsOfEveryActiveCompany()
    {
        var model = Seeded();
        using (var both = Open(model, CompanyA, CompanyB))
        {
            both.GetObjectByKey<CmInvoice>(12)!.Text = "b2-changed";
            both.Delete(both.GetObjectByKey<CmInvoice>(2)!);
            both.CommitChanges();
        }

        Assert.Equal("b2-changed", Db.Scalar("SELECT \"Text\" FROM \"CmInvoice\" WHERE \"Id\" = 12"));
        Assert.Equal(0, Rows("SELECT COUNT(*) FROM \"CmInvoice\" WHERE \"Id\" = 2"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewTopLevelRowGetsTheCurrentCompany(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var space = Open(model, CompanyB, CompanyA);
        var invoice = space.CreateObject<CmInvoice>(5);
        invoice.Text = "new";

        Assert.Equal(CompanyB, space.GetCompanyOf(invoice));
        space.CommitChanges();

        Assert.True(InCompany("CmInvoice", "5", CompanyB));
        Assert.Equal(CompanyB, space.GetCompanyOf(invoice));
        using var other = Open(model, CompanyA, CompanyB);
        Assert.Equal(CompanyB, other.GetCompanyOf(other.GetObjectByKey<CmInvoice>(5)!));
    }

    // Card P1.F26.35: after a commit the company of an inserted row is known without asking (a remote client needs no round trip, so a browser or
    // an async-only host can ask).
    [ConformanceFact]
    public async Task TheCompanyOfARowSavedByAnAsyncCommitIsKnownWithoutARoundTrip()
    {
        var model = Seeded();
        using var space = Open(model, CompanyB, CompanyA);
        var invoice = space.CreateObject<CmInvoice>(5);
        invoice.Text = "new";
        var child = space.CreateObject<CmLine>(6);
        child.Invoice = space.GetObjectByKey<CmInvoice>(1); // company A, the owner's
        var trips = Db.SyncRoundTrips;

        await space.CommitChangesAsync();

        Assert.Equal(CompanyB, space.GetCompanyOf(invoice));
        Assert.Equal(CompanyA, space.GetCompanyOf(child));
        Assert.Equal(trips, Db.SyncRoundTrips);
    }

    [ConformanceFact]
    public void AnAggregatedChildGetsItsOwnersCompanyEvenWhenTheCurrentOneDiffers()
    {
        var model = Seeded();
        using (var space = Open(model, CompanyA, CompanyB))
        {
            // A saved owner of company B: its company is read from its row.
            var invoice = space.GetObjectByKey<CmInvoice>(11)!;
            var line = space.CreateObject<CmLine>(15);
            line.Amount = 5;
            invoice.Lines.Add(line);
            Assert.Equal(CompanyB, space.GetCompanyOf(line));

            // A new owner put into company B, with a new line.
            var owner = space.CreateObject<CmInvoice>(16);
            space.SetCompanyOf(owner, CompanyB);
            var child = space.CreateObject<CmLine>(16);
            owner.Lines.Add(child);
            space.CommitChanges();
        }

        Assert.True(InCompany("CmLine", "15", CompanyB));
        Assert.True(InCompany("CmInvoice", "16", CompanyB));
        Assert.True(InCompany("CmLine", "16", CompanyB));
    }

    [ConformanceFact]
    public void AnObjectOwnedThroughAnAggregatedReferenceGetsItsOwnersCompany()
    {
        var model = Seeded();
        using (var space = Open(model, CompanyA, CompanyB))
        {
            var owner = space.CreateObject<CmInvoice>(17);
            space.SetCompanyOf(owner, CompanyB);
            var note = space.CreateObject<CmNote>(17);
            owner.Note = note;
            Assert.Equal(CompanyB, space.GetCompanyOf(note));
            Assert.Equal(SpoObjectSpaceException.CompanyOfOwnedRow, Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(note, CompanyA)).Code);
            space.CommitChanges();
        }

        Assert.True(InCompany("CmNote", "17", CompanyB));
        Assert.True(InCompany("CmInvoice", "17", CompanyB));
    }

    [ConformanceFact]
    public void ALinkRowGetsItsEndsCompany()
    {
        var model = Seeded();
        using (var space = Open(model, CompanyA, CompanyB))
        {
            var invoice = space.GetObjectByKey<CmInvoice>(12)!;
            invoice.Tags.Add(space.GetObjectByKey<CmTag>("b-tag")!);
            space.CommitChanges();
        }

        Assert.Equal(1, Rows($"SELECT COUNT(*) FROM \"CmInvoiceTags\" WHERE \"CmInvoice\" = 12 AND \"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        using (var b = Open(model, CompanyB))
        {
            var tag = b.GetObjectByKey<CmTag>("b-tag")!;
            Assert.Equal([11, 12], tag.Invoices.Select(i => i.Id).Order());
            // Removing the link and deleting an end find the link rows by their company.
            var invoice = b.GetObjectByKey<CmInvoice>(12)!;
            invoice.Tags.Remove(tag);
            b.CommitChanges();
            b.Delete(b.GetObjectByKey<CmInvoice>(11)!);
            b.CommitChanges();
        }
        Assert.Equal(0, Rows($"SELECT COUNT(*) FROM \"CmInvoiceTags\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        Assert.Equal(1, Rows($"SELECT COUNT(*) FROM \"CmInvoiceTags\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
    }

    [ConformanceFact]
    public void SetCompanyOfPutsANewTopLevelRowIntoAnotherActiveCompany()
    {
        var model = Model();
        using (var space = Open(model, CompanyA, CompanyB))
        {
            var invoice = space.CreateObject<CmInvoice>(7);
            space.SetCompanyOf(invoice, CompanyB);
            Assert.Equal(CompanyB, space.GetCompanyOf(invoice));
            space.CommitChanges();
        }

        Assert.True(InCompany("CmInvoice", "7", CompanyB));
        using var a = Open(model, CompanyA);
        Assert.Null(a.GetObjectByKey<CmInvoice>(7));
    }

    [ConformanceFact]
    public void SetCompanyOfIsRefusedForAnInactiveCompanyASavedRowAnOwnedRowAndASharedClass()
    {
        var model = Seeded();
        using var space = Open(model, CompanyA);
        var fresh = space.CreateObject<CmInvoice>(8);
        var saved = space.GetObjectByKey<CmInvoice>(1)!;
        var line = space.CreateObject<CmLine>(8);
        saved.Lines.Add(line);
        var country = space.GetObjectByKey<CmCountry>(1)!;

        var inactive = Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(fresh, CompanyB));
        Assert.Equal(SpoObjectSpaceException.CompanyNotActive, inactive.Code);
        Assert.DoesNotContain(CompanyB.ToString(), inactive.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("SPO1162", Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(saved, CompanyA)).Code);
        Assert.Equal(SpoObjectSpaceException.CompanyOfOwnedRow, Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(line, CompanyA)).Code);
        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(country, CompanyA)).Code);
        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, Assert.Throws<SpoObjectSpaceException>(() => space.GetCompanyOf(country)).Code);

        // Nothing was written by the refusals; the new rows go to the current company.
        Assert.Equal(0, Rows("SELECT COUNT(*) FROM \"CmInvoice\" WHERE \"Id\" = 8"));
        Assert.Equal(CompanyA, space.GetCompanyOf(fresh));
        space.CommitChanges();
        Assert.True(InCompany("CmInvoice", "8", CompanyA));
        Assert.True(InCompany("CmLine", "8", CompanyA));
    }

    [ConformanceFact]
    public async Task CompanyOfCallsWithoutCompanyModeAreRefused()
    {
        var model = new SpoModelBuilder().AddModule<CountryOnlyModule>().Build(NewProvider());
        using var space = Db.OpenObjectSpace(model);
        var country = space.CreateObject<CmCountry>(1);

        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, Assert.Throws<SpoObjectSpaceException>(() => space.GetCompanyOf(country)).Code);
        var asyncError = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetCompanyOfAsync(country).AsTask());
        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, asyncError.Code);
        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, Assert.Throws<SpoObjectSpaceException>(() => space.SetCompanyOf(country, CompanyA)).Code);
    }

    [ConformanceFact]
    public void TheSameIdInASecondCompanyIsRefusedByTheDatabase()
    {
        var model = Seeded();
        using var b = Open(model, CompanyB);
        // Invoice 1 is company A's: company B does not see it, and the database refuses a second row with its Id (D-156).
        Assert.Null(b.GetObjectByKey<CmInvoice>(1));
        b.CreateObject<CmInvoice>(1).Text = "b-dup";

        Assert.ThrowsAny<Exception>(b.CommitChanges);
        Assert.Equal("a1", Db.Scalar("SELECT \"Text\" FROM \"CmInvoice\" WHERE \"Id\" = 1"));
    }

    [ConformanceFact]
    public void ANewRowThatReferencesARowOfAnotherCompanyIsRefusedByTheDatabase()
    {
        var model = Seeded();
        using var space = Open(model, CompanyA, CompanyB);
        var invoice = space.CreateObject<CmInvoice>(9);
        invoice.Customer = space.GetObjectByKey<CmCustomer>(11); // company B's customer, the invoice is company A's

        Assert.ThrowsAny<Exception>(space.CommitChanges);
        Assert.Equal(0, Rows("SELECT COUNT(*) FROM \"CmInvoice\" WHERE \"Id\" = 9"));
    }

    [ConformanceFact]
    public void TheCompaniesAreAlwaysTypedParametersAndNeverLiterals()
    {
        var model = Seeded();
        using (var space = Open(model, CompanyA, CompanyB))
        {
            _ = space.GetObjectByKey<CmInvoice>(1)!.Customer;
            _ = space.Query<CmInvoice>().Where(x => x.Amount > 0).Count();
            space.GetObjectByKey<CmInvoice>(11)!.Text = "x";
            space.GetObjectByKey<CmInvoice>(12)!.Tags.Add(space.GetObjectByKey<CmTag>("b-tag")!);
            space.CommitChanges();
        }

        var commands = _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!).ToList();
        Assert.NotEmpty(commands);
        foreach (var company in new[] { CompanyA, CompanyB })
            Assert.DoesNotContain(commands, c => c.Sql.Contains(company.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.Sql.Contains(company.ToString("N"), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("x'; DELETE FROM \"CmInvoiceTags\"; --")]
    [InlineData("x/* comment */")]
    public void HostileValuesStayDataInCompanyScopedStatements(string hostile)
    {
        var model = Seeded();
        using (var a = Open(model, CompanyA))
        {
            var tag = a.CreateObject<CmTag>(hostile);
            tag.Name = hostile;
            a.GetObjectByKey<CmInvoice>(1)!.Tags.Add(tag);
            a.CommitChanges();
            Assert.Null(a.FindObject<CmInvoice>(x => x.Text == hostile));
            Assert.Equal(0, a.Query<CmTag>().Count(t => t.Name == hostile + "b"));
        }
        using (var a = Open(model, CompanyA))
        {
            var invoice = a.GetObjectByKey<CmInvoice>(1)!;
            Assert.Equal(new[] { "a-tag", hostile }.Order(StringComparer.Ordinal), invoice.Tags.Select(t => t.Id).Order(StringComparer.Ordinal));
            invoice.Tags.Remove(invoice.Tags.Single(t => t.Id == hostile));
            a.CommitChanges();
        }
        Assert.Equal(1, Rows($"SELECT COUNT(*) FROM \"CmInvoiceTags\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyB)}"));
        Assert.Equal(1, Rows($"SELECT COUNT(*) FROM \"CmInvoiceTags\" WHERE \"CompanyId\" = {Db.GuidLiteral(CompanyA)}"));
    }

    [ConformanceFact]
    public void ARawQueryOrKeyedReadOnACompanyTableIsRefused()
    {
        var model = Model();
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        var table = model.Schema.Tables.First(t => t.Name == "CmInvoice");

        Assert.Equal(SpoObjectSpaceException.UnscopedStatement,
            Assert.Throws<SpoObjectSpaceException>(() => connection.Query(new SpoQuery(table, null, [], null, null))).Code);
        Assert.Equal(SpoObjectSpaceException.UnscopedStatement,
            Assert.Throws<SpoObjectSpaceException>(() => connection.ReadRow(table, new SpoKeyValue(1))).Code);
    }

    [ConformanceFact]
    public void AnEmptySetOfCompaniesFindsNothing()
    {
        var model = Seeded();
        using var connection = OpenConnection();
        var table = RowScope.View(model.Schema.Tables.First(t => t.Name == "CmInvoice"));

        var none = RowScope.ForCompanies(null, []);
        Assert.Empty(connection.Query(none.Query(new SpoQuery(table, null, [], null, null))));
        Assert.Equal(0, connection.Count(none.Query(new SpoQuery(table, null, [], null, null))));
        Assert.Null(none.ReadRow(connection, table, new SpoKeyValue(1)));
        Assert.Equal(2, connection.Count(RowScope.ForCompanies(null, [CompanyA]).Query(new SpoQuery(table, null, [], null, null))));
    }

    [ConformanceFact]
    public async Task TheAsyncPathsAreScopedAndStampedToo()
    {
        var model = Seeded();
        await using (var space = Open(model, CompanyB, CompanyA))
        {
            await using (var other = Open(model, CompanyA))
                Assert.Null(await other.GetObjectByKeyAsync<CmInvoice>(11));
            var invoice = (await space.GetObjectByKeyAsync<CmInvoice>(1))!;
            var line = space.CreateObject<CmLine>(20);
            invoice.Lines.Add(line);
            var top = space.CreateObject<CmInvoice>(20);
            top.Text = "async";
            await space.CommitChangesAsync();
            await space.ReloadObjectAsync(invoice);
        }

        Assert.True(InCompany("CmLine", "20", CompanyA));
        Assert.True(InCompany("CmInvoice", "20", CompanyB));
        using var a = Open(model, CompanyA);
        Assert.Equal(2, await a.Query<CmInvoice>().CountAsync());
    }
}

public sealed class CountryOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CmCountry.SpoMetadata];
}
