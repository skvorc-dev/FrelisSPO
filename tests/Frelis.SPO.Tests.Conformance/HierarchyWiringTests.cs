using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The company-owned root of the wiring tests' hierarchy (card P1.F2b.10): every class below it is company-owned too.</summary>
[SpoCompanyOwned, SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fe01")]
public abstract partial class HwDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A parent-table class of the company-owned root.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fe02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HwInvoice : HwDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>An own-table class: its table carries the hidden company column and refers to the root's unique key ([tenant,] company, id).</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fe03"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HwCredit : HwDocument
{
    [SpoField(3), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

/// <summary>An own-table class below an own-table class: its table refers to the credit's table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fe04"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HwRefund : HwCredit
{
    [SpoField(4)] public int Days { get => field; set => SetPropertyValue(nameof(Days), ref field, value); }
}

public sealed class HierarchyWiringModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HwDocument.SpoMetadata, HwInvoice.SpoMetadata, HwCredit.SpoMetadata, HwRefund.SpoMetadata];
}

/// <summary>
/// Classes of a hierarchy with own tables in tenant and company mode (card P1.F2b.10, D-84, D-88, D-156): the own tables carry the hidden
/// columns, every read joins them on the whole key, every write is stamped and scoped, and the database refuses an own-table row of another
/// tenant's or company's object.
/// </summary>
public abstract class HierarchyWiringTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000fa01");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-00000000fb02");
    private static readonly Guid Company1 = new("0195f3a0-0000-7000-8000-00000000fc01");
    private static readonly Guid Company2 = new("0195f3a0-0000-7000-8000-00000000fc02");

    private SpoModel TenantModel() => new SpoModelBuilder().AddModule<HierarchySaveModule>().UseTenantMode().Build(NewProvider());

    private SpoModel CompanyModel() => new SpoModelBuilder().AddModule<HierarchyWiringModule>().UseTenantMode().UseCompanyMode().Build(NewProvider());

    private ISpoObjectSpace As(SpoModel model, Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));

    private ISpoObjectSpace As(SpoModel model, Guid tenant, Guid company) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
    {
        b.TenantId = tenant;
        b.CurrentCompanyId = company;
        b.ActiveCompanyIds.Add(company);
    }));

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void ATenantSavesReadsAndChangesItsOwnTableObjectsAndSeesNoOtherTenants()
    {
        var model = TenantModel();
        Guid mine, theirs;
        using (var space = As(model, TenantA))
        {
            var credit = space.CreateObject<HsPartialCredit>();
            (credit.Number, credit.Reason, credit.Share) = ("C-1", "damaged", 40);
            space.CommitChanges();
            mine = credit.Id;
        }
        using (var space = As(model, TenantB))
        {
            var credit = space.CreateObject<HsPartialCredit>();
            (credit.Number, credit.Reason, credit.Share) = ("C-1", "theirs", 7); // the same number: unique per tenant
            space.CommitChanges();
            theirs = credit.Id;
        }
        Assert.Equal(1, Count($"SELECT count(*) FROM \"HsCreditNote\" WHERE \"TenantId\" = {Db.GuidLiteral(TenantA)} AND \"Id\" = {Db.GuidLiteral(mine)}"));

        using (var space = As(model, TenantA))
        {
            var all = space.Query<HsDocument>().ToList();
            Assert.Equal(mine, Assert.Single(all).Id);
            Assert.Equal(("damaged", 40), (((HsPartialCredit)all[0]).Reason, ((HsPartialCredit)all[0]).Share));
            Assert.Null(space.GetObjectByKey<HsCreditNote>(theirs));
            Assert.Equal(1, space.Query<HsCreditNote>().Count(c => c.Reason != "x"));
            Assert.Empty(space.Query<HsCreditNote>().Where(c => c.Reason == "theirs").ToList());
            var credit = space.GetObjectByKey<HsPartialCredit>(mine)!;
            (credit.Reason, credit.Share) = ("returned", 50);
            space.CommitChanges();
        }
        using (var space = As(model, TenantA))
        {
            var credit = space.GetObjectByKey<HsPartialCredit>(mine)!;
            Db.Execute($"UPDATE \"HsCreditNote\" SET \"Share\" = 51 WHERE \"Id\" = {Db.GuidLiteral(mine)}");
            space.ReloadObject(credit);
            Assert.Equal(("returned", 51), (credit.Reason, credit.Share));
            space.Delete(credit);
            space.CommitChanges();
            Assert.Empty(space.Query<HsDocument>().ToList());
            space.Purge(space.Query<HsDocument>().IncludeDeleted().Single());
            space.CommitChanges();
        }
        Assert.Equal(0, Count($"SELECT count(*) FROM \"HsCreditNote\" WHERE \"Id\" = {Db.GuidLiteral(mine)}"));
        using (var space = As(model, TenantB))
            Assert.Equal(("theirs", 7), (space.GetObjectByKey<HsPartialCredit>(theirs)!.Reason, space.GetObjectByKey<HsPartialCredit>(theirs)!.Share));
    }

    [ConformanceFact]
    public void RawSqlCannotAddAnOwnTableRowForAnotherTenantsObject()
    {
        var model = TenantModel();
        Guid id;
        using (var space = As(model, TenantA))
        {
            var review = space.CreateObject<HsReview>();
            (review.Title, review.Score) = ("R", 1);
            space.CommitChanges();
            id = review.Id;
        }
        Db.ExecuteWithForeignKeys($"DELETE FROM \"HsReview\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

        Assert.ThrowsAny<Exception>(() => Db.ExecuteWithForeignKeys(
            $"INSERT INTO \"HsReview\" (\"TenantId\", \"Id\", \"Score\") VALUES ({Db.GuidLiteral(TenantB)}, {Db.GuidLiteral(id)}, 2)"));
        Db.ExecuteWithForeignKeys($"INSERT INTO \"HsReview\" (\"TenantId\", \"Id\", \"Score\") VALUES ({Db.GuidLiteral(TenantA)}, {Db.GuidLiteral(id)}, 3)");
    }

    [ConformanceFact]
    public void BulkStatementsOfATenantChangeOnlyItsOwnTableRows()
    {
        var model = TenantModel();
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var space = As(model, tenant);
            var credit = space.CreateObject<HsCreditNote>();
            (credit.Number, credit.Reason) = ("C", "old");
            var review = space.CreateObject<HsReview>();
            (review.Title, review.Score) = ("R", 1);
            space.CommitChanges();
        }

        using (var space = As(model, TenantA))
        {
            Assert.Equal(1, space.Query<HsCreditNote>().ExecuteUpdate(s => s.Set(x => x.Reason, "new")));
            Assert.Equal(1, space.Query<HsReview>().Where(r => r.Score == 1).ExecuteUpdate(s => s.Set(x => x.Score, 9)));
            Assert.Equal(1, space.Query<HsTask>().ExecuteDelete()); // a lite root: the own table's row goes first
        }

        using (var space = As(model, TenantB))
        {
            Assert.Equal("old", space.Query<HsCreditNote>().Single().Reason);
            Assert.Equal(1, space.Query<HsReview>().Single().Score);
        }
        using (var space = As(model, TenantA))
        {
            Assert.Equal("new", space.Query<HsCreditNote>().Single().Reason);
            Assert.Empty(space.Query<HsTask>().ToList());
        }
    }

    [ConformanceFact]
    public void OwnTablesOfACompanyOwnedHierarchyHoldTheCompanyAndACompanySeesOnlyItsObjects()
    {
        var model = CompanyModel();
        Guid mine, theirs;
        using (var space = As(model, TenantA, Company1))
        {
            var refund = space.CreateObject<HwRefund>();
            (refund.Number, refund.Reason, refund.Days) = ("F-1", "late", 14);
            var invoice = space.CreateObject<HwInvoice>();
            (invoice.Number, invoice.Total) = ("I-1", 100);
            space.CommitChanges();
            mine = refund.Id;
        }
        using (var space = As(model, TenantA, Company2))
        {
            var refund = space.CreateObject<HwRefund>();
            (refund.Number, refund.Reason, refund.Days) = ("F-1", "other", 3);
            space.CommitChanges();
            theirs = refund.Id;
        }
        foreach (var table in new[] { "HwCredit", "HwRefund" })
            Assert.Equal(1, Count($"SELECT count(*) FROM \"{table}\" WHERE \"CompanyId\" = {Db.GuidLiteral(Company1)} AND \"Id\" = {Db.GuidLiteral(mine)}"));

        using (var space = As(model, TenantA, Company1))
        {
            Assert.Equal(["F-1", "I-1"], space.Query<HwDocument>().OrderBy(d => d.Number).Select(d => d.Number).ToList());
            Assert.Null(space.GetObjectByKey<HwCredit>(theirs));
            var refund = Assert.Single(space.Query<HwCredit>().ToList());
            Assert.Equal(("late", 14), (refund.Reason, ((HwRefund)refund).Days));
            ((HwRefund)refund).Days = 21;
            space.CommitChanges();
            Assert.Equal(1, space.Query<HwRefund>().Where(r => r.Days > 0).ExecuteUpdate(s => s.Set(x => x.Reason, "bulk")));
            space.Refresh();
            Assert.Equal(("bulk", 21), (refund.Reason, ((HwRefund)refund).Days));
        }
        using (var space = As(model, TenantA, Company2))
            Assert.Equal(("other", 3), (space.GetObjectByKey<HwRefund>(theirs)!.Reason, space.GetObjectByKey<HwRefund>(theirs)!.Days));

        // The database refuses an own-table row of another company's object.
        Db.ExecuteWithForeignKeys($"DELETE FROM \"HwRefund\" WHERE \"Id\" = {Db.GuidLiteral(mine)}");
        Assert.ThrowsAny<Exception>(() => Db.ExecuteWithForeignKeys(
            $"INSERT INTO \"HwRefund\" (\"TenantId\", \"CompanyId\", \"Id\", \"Days\") VALUES ({Db.GuidLiteral(TenantA)}, {Db.GuidLiteral(Company2)}, {Db.GuidLiteral(mine)}, 1)"));
    }

    [ConformanceFact]
    public void AReadOfABaseClassReadsOneRowMoreForEachDerivedObjectPendingDelete()
    {
        // Card P1.F2b.10: a derived object pending delete is a row of the base class's read, which is dropped after it.
        var model = new SpoModelBuilder().AddModule<HierarchySaveModule>().Build(NewProvider());
        using (var space = model.OpenObjectSpace(Db))
        {
            var credit = space.CreateObject<HsCreditNote>();
            (credit.Number, credit.Reason) = ("A", "first");
            space.CommitChanges();
            var invoice = space.CreateObject<HsInvoice>();
            (invoice.Number, invoice.Customer) = ("B", "second");
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            space.Delete(space.Query<HsCreditNote>().Single());
            Assert.Equal("B", space.Query<HsDocument>().OrderBy(d => d.Number).FirstOrDefault()?.Number);
            Assert.Equal("B", space.FindObject<HsDocument>(d => d.Number != "")?.Number);
        }
    }
}
