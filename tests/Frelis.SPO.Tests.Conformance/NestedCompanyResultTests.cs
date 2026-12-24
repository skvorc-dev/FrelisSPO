using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A choice of a company alone in a child or a non-persistent ObjectSpace: what the commit reports, and what happens when the object is
/// saved meanwhile (D-82, D-157).
/// </summary>
public abstract class NestedCompanyResultTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000003da");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000003db");

    private ISpoObjectSpace Root() => Db.OpenObjectSpace(new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().Build(NewProvider()),
        SpoExecutionContext.Create(static b =>
        {
            b.CurrentCompanyId = CompanyA;
            b.ActiveCompanyIds.Add(CompanyB);
        }));

    [ConformanceFact]
    public void ACompanyChosenAloneIsInTheUpdatedListsOfTheNestedCommit()
    {
        using var root = Root();
        var invoice = root.CreateObject<CmInvoice>(1);
        var other = root.CreateObject<CmInvoice>(2);
        using var child = root.CreateNestedObjectSpace();
        var copy = child.GetObjectByKey<CmInvoice>(1)!;
        _ = child.GetObjectByKey<CmInvoice>(2);
        child.SetCompanyOf(copy, CompanyB);

        SpoNestedCommittingEventArgs? committing = null;
        SpoNestedCommittedEventArgs? committed = null;
        root.NestedCommitting += (_, e) => committing = e;
        root.NestedCommitted += (_, e) => committed = e;
        var result = child.CommitChanges();

        Assert.True(result.IsNestedCommit);
        Assert.Same(invoice, Assert.Single(result.Updated));
        Assert.Same(result, committed!.Result);
        Assert.Same(invoice, Assert.Single(committed.Updated));
        Assert.Same(copy, Assert.Single(committing!.Updated));
        Assert.DoesNotContain(other, result.Updated);
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));

        Assert.True(child.CommitChanges().IsEmpty);
    }

    [ConformanceFact]
    public void AGrandchildsChoiceAloneIsReportedAtEachCommit()
    {
        using var root = Root();
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        grandchild.SetCompanyOf(grandchild.GetObjectByKey<CmInvoice>(1)!, CompanyB);

        var middle = Assert.Single(grandchild.CommitChanges().Updated);
        Assert.Same(child.GetObjectByKey<CmInvoice>(1), middle);
        Assert.Same(invoice, Assert.Single(child.CommitChanges().Updated));
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));
    }

    [ConformanceFact]
    public void AChoiceForAnObjectTheParentDeletedIsOneConflict()
    {
        using var root = Root();
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        child.SetCompanyOf(child.GetObjectByKey<CmInvoice>(1)!, CompanyB);
        root.Delete(invoice);

        var error = Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());
        Assert.Equal(SpoNestedConflictKind.Deleted, Assert.Single(error.Conflicts).Kind);
    }

    [ConformanceFact]
    public void ANonPersistentChoiceForAnObjectTheRootSavedMeanwhileWritesNothing()
    {
        using var root = Root();
        var invoice = root.CreateObject<CmInvoice>(1);
        using var preview = root.CreateNonPersistentObjectSpace();
        var copy = preview.GetObjectByKey<CmInvoice>(1)!;
        preview.SetCompanyOf(copy, CompanyB);
        root.CommitChanges();

        Assert.Equal(CompanyA, preview.GetCompanyOf(copy));
        Assert.Equal(CompanyA, root.GetCompanyOf(invoice));
        Assert.Equal("SPO1162", Assert.Throws<SpoObjectSpaceException>(() => preview.SetCompanyOf(copy, CompanyB)).Code);
        preview.CommitChanges();
        Assert.False(preview.IsModified);
        Assert.Equal(CompanyA, preview.GetCompanyOf(copy));
        Assert.Equal(CompanyA, root.GetCompanyOf(invoice));
    }
}
