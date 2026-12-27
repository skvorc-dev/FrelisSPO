using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The company of an object a parent has not saved, seen and chosen from a child ObjectSpace (D-82, D-157).</summary>
public abstract class NestedCompanyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000003ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000003cb");

    private SpoModel Model() => new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().Build(NewProvider());

    private ISpoObjectSpace BothCompanies(SpoModel model) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b =>
    {
        b.CurrentCompanyId = CompanyA;
        b.ActiveCompanyIds.Add(CompanyB);
    }));

    private bool InCompany(string table, int id, Guid company) =>
        Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{table}\" WHERE \"Id\" = {id} AND \"CompanyId\" = {Db.GuidLiteral(company)}"),
            System.Globalization.CultureInfo.InvariantCulture) == 1;

    private static CmInvoice Copy(ISpoObjectSpace space, int id) => space.GetObjectByKey<CmInvoice>(id)!;

    [ConformanceFact]
    public void AChildAndAGrandchildSeeTheCompanyOfAnUnsavedObject()
    {
        using var root = BothCompanies(Model());
        var chosen = root.CreateObject<CmInvoice>(1);
        root.SetCompanyOf(chosen, CompanyB);
        chosen.Lines.Add(root.CreateObject<CmLine>(1));
        var note = root.CreateObject<CmNote>(1);
        chosen.Note = note;
        _ = root.CreateObject<CmInvoice>(2);

        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        foreach (var space in new[] { child, grandchild })
        {
            Assert.Equal(CompanyB, space.GetCompanyOf(Copy(space, 1)));
            Assert.Equal(CompanyB, space.GetCompanyOf(space.GetObjectByKey<CmLine>(1)!));
            Assert.Equal(CompanyB, space.GetCompanyOf(space.GetObjectByKey<CmNote>(1)!));
            Assert.Equal(CompanyA, space.GetCompanyOf(Copy(space, 2)));
        }

        // An owned row asked before its owner is copied into the child.
        using (var fresh = root.CreateNestedObjectSpace())
        {
            Assert.Equal(CompanyB, fresh.GetCompanyOf(fresh.GetObjectByKey<CmLine>(1)!));
            var added = fresh.CreateObject<CmLine>(2);
            added.Invoice = Copy(fresh, 1);
            Assert.Equal(CompanyB, fresh.GetCompanyOf(added));
        }

        // The child has not chosen a company of its own, so it follows the parent.
        root.SetCompanyOf(chosen, CompanyA);
        Assert.Equal(CompanyA, child.GetCompanyOf(Copy(child, 1)));
        Assert.Equal(CompanyA, grandchild.GetCompanyOf(Copy(grandchild, 1)));
    }

    [ConformanceFact]
    public async Task AsyncCompanyLookupHonorsCancellationAndReadsTheCompanyOfACopiedSavedRow()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        root.SetCompanyOf(invoice, CompanyB);
        await root.CommitChangesAsync();
        using var child = root.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice)!;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => child.GetCompanyOfAsync(copy, cancelled.Token).AsTask());
        var syncTrips = Db.SyncRoundTrips;
        Assert.Equal(CompanyB, await child.GetCompanyOfAsync(copy));
        Assert.Equal(CompanyB, await child.GetCompanyOfAsync(copy));
        Assert.Equal(syncTrips, Db.SyncRoundTrips);
    }

    [ConformanceFact]
    public void AGrandchildSeesTheCompanyOfAnObjectTheChildMade()
    {
        using var root = BothCompanies(Model());
        using var child = root.CreateNestedObjectSpace();
        var made = child.CreateObject<CmInvoice>(1);
        child.SetCompanyOf(made, CompanyB);
        using var grandchild = child.CreateNestedObjectSpace();
        Assert.Equal(CompanyB, grandchild.GetCompanyOf(Copy(grandchild, 1)));

        child.CommitChanges();
        Assert.Equal(CompanyB, root.GetCompanyOf(Copy(root, 1)));
        Assert.Equal(CompanyB, child.GetCompanyOf(made));
        // The object is the parent's now: a later choice there is what the child and the grandchild see.
        root.SetCompanyOf(Copy(root, 1), CompanyA);
        Assert.Equal(CompanyA, child.GetCompanyOf(made));
        Assert.Equal(CompanyA, grandchild.GetCompanyOf(Copy(grandchild, 1)));
    }

    [ConformanceFact]
    public void ACompanyTheChildChoosesReachesTheParentWithTheChildsCommit()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        root.SetCompanyOf(invoice, CompanyB);

        using var child = root.CreateNestedObjectSpace();
        var copy = Copy(child, 1);
        child.SetCompanyOf(copy, CompanyA);
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));

        child.CommitChanges();
        Assert.Equal(CompanyA, root.GetCompanyOf(invoice));
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));
        root.CommitChanges();
        Assert.True(InCompany("CmInvoice", 1, CompanyA));
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));
    }

    [ConformanceFact]
    public void ACompanyTheGrandchildChoosesGoesUpOneCommitAtATime()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        grandchild.SetCompanyOf(Copy(grandchild, 1), CompanyB);
        Assert.Equal(CompanyA, child.GetCompanyOf(Copy(child, 1)));

        grandchild.CommitChanges();
        Assert.Equal(CompanyB, child.GetCompanyOf(Copy(child, 1)));
        Assert.Equal(CompanyA, root.GetCompanyOf(invoice));
        child.CommitChanges();
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));
        root.CommitChanges();
        Assert.True(InCompany("CmInvoice", 1, CompanyB));
    }

    [ConformanceFact]
    public void AChildThatDiscardsOrReloadsKeepsTheParentsCompany()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        root.SetCompanyOf(invoice, CompanyB);
        using (var discarded = root.CreateNestedObjectSpace())
            discarded.SetCompanyOf(Copy(discarded, 1), CompanyA);
        using var child = root.CreateNestedObjectSpace();
        var copy = Copy(child, 1);
        child.SetCompanyOf(copy, CompanyA);
        child.ReloadObject(copy);
        Assert.Equal(CompanyB, child.GetCompanyOf(copy));
        child.CommitChanges();
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));
    }

    [ConformanceFact]
    public void TheRefusalsOfSetCompanyOfHoldInAChild()
    {
        var model = Model();
        using (var seed = BothCompanies(model))
        {
            _ = seed.CreateObject<CmInvoice>(5);
            seed.CommitChanges();
        }
        using var root = BothCompanies(model);
        var invoice = root.CreateObject<CmInvoice>(1);
        invoice.Lines.Add(root.CreateObject<CmLine>(1));
        invoice.Note = root.CreateObject<CmNote>(1);
        using var child = root.CreateNestedObjectSpace();

        string Code(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;
        Assert.Equal("SPO1162", Code(() => child.SetCompanyOf(Copy(child, 5), CompanyB)));
        Assert.Equal("SPO1163", Code(() => child.SetCompanyOf(child.GetObjectByKey<CmLine>(1)!, CompanyB)));
        // The owner of the note is not copied into the child: the parent knows it.
        Assert.Equal("SPO1163", Code(() => child.SetCompanyOf(child.GetObjectByKey<CmNote>(1)!, CompanyB)));
        Assert.Equal("SPO1160", Code(() => child.SetCompanyOf(Copy(child, 1), Guid.CreateVersion7())));
    }

    [ConformanceFact]
    public void RollbackAndDiscardDropTheCompanyAChildChose()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        root.SetCompanyOf(invoice, CompanyB);
        using var child = root.CreateNestedObjectSpace();
        var copy = Copy(child, 1);

        child.SetCompanyOf(copy, CompanyA);
        child.Rollback();
        Assert.Equal(CompanyB, child.GetCompanyOf(copy));
        Assert.False(child.IsModified);
        child.CommitChanges();
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));

        child.SetCompanyOf(copy, CompanyA);
        child.Discard(copy);
        Assert.Equal(CompanyB, child.GetCompanyOf(copy));
        Assert.False(child.IsModified);
        child.CommitChanges();
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));
    }

    [ConformanceFact]
    public void AChoiceForAnObjectTheParentSavedMeanwhileIsNotReportedAndRefusesTheCommit()
    {
        using var root = BothCompanies(Model());
        _ = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        var copy = Copy(child, 1);
        child.SetCompanyOf(copy, CompanyB);
        var deeper = Copy(grandchild, 1);
        grandchild.SetCompanyOf(deeper, CompanyB);
        root.CommitChanges();

        Assert.True(InCompany("CmInvoice", 1, CompanyA));
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));
        Assert.Equal(CompanyA, grandchild.GetCompanyOf(deeper));
        Assert.Equal("SPO1162", Assert.Throws<SpoObjectSpaceException>(() => grandchild.CommitChanges()).Code);
        Assert.Equal("SPO1162", Assert.Throws<SpoObjectSpaceException>(() => child.CommitChanges()).Code);
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));

        child.Discard(copy);
        child.CommitChanges();
        Assert.Equal(CompanyA, child.GetCompanyOf(copy));
        Assert.True(InCompany("CmInvoice", 1, CompanyA));
    }

    [ConformanceFact]
    public void ACompanyAGrandchildChoosesForACopyTakenFromTheRootStaysVisibleToIt()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        var copy = Copy(grandchild, 1);
        grandchild.SetCompanyOf(copy, CompanyB);
        grandchild.CommitChanges();
        Assert.Equal(CompanyB, grandchild.GetCompanyOf(copy));
        Assert.Equal(CompanyB, child.GetCompanyOf(Copy(child, 1)));
        Assert.Equal(CompanyA, root.GetCompanyOf(invoice));

        // The child's choice made behind the grandchild's copy is what the grandchild sees, too.
        child.SetCompanyOf(Copy(child, 1), CompanyA);
        Assert.Equal(CompanyA, grandchild.GetCompanyOf(copy));
    }

    [ConformanceFact]
    public void AnOwnerTheMiddleObjectSpaceKnowsRefusesAGrandchildsChoice()
    {
        using var root = BothCompanies(Model());
        _ = root.CreateObject<CmInvoice>(1);
        _ = root.CreateObject<CmNote>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        var note = grandchild.GetObjectByKey<CmNote>(1)!;
        Copy(child, 1).Note = child.GetObjectByKey<CmNote>(1)!;

        Assert.Equal("SPO1163", Assert.Throws<SpoObjectSpaceException>(() => grandchild.SetCompanyOf(note, CompanyB)).Code);
    }

    [ConformanceFact]
    public void ACompanyChoiceAloneIsAPendingChange()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        using var grandchild = child.CreateNestedObjectSpace();
        var copy = Copy(grandchild, 1);
        var flips = 0;
        grandchild.ModifiedChanged += (_, _) => flips++;
        var childFlips = 0;
        child.ModifiedChanged += (_, _) => childFlips++;

        grandchild.SetCompanyOf(copy, CompanyB);
        Assert.True(grandchild.IsModified);
        Assert.True(grandchild.IsModifiedObject(copy));
        Assert.Equal(SpoPendingIntent.Update, grandchild.GetPendingIntent(copy));
        Assert.Same(copy, Assert.Single(grandchild.ModifiedObjects));
        Assert.Equal(1, flips);

        grandchild.CommitChanges();
        Assert.False(grandchild.IsModified);
        Assert.Empty(grandchild.ModifiedObjects);
        Assert.Equal(2, flips);
        Assert.True(child.IsModified);
        Assert.Same(Copy(child, 1), Assert.Single(child.ModifiedObjects));
        Assert.Equal(1, childFlips);

        child.CommitChanges();
        Assert.False(child.IsModified);
        Assert.Equal(2, childFlips);
        Assert.Equal(CompanyB, root.GetCompanyOf(invoice));
    }

    [ConformanceFact]
    public void AChoiceForAnObjectTheParentDeletedIsAConflict()
    {
        using var root = BothCompanies(Model());
        var invoice = root.CreateObject<CmInvoice>(1);
        using var child = root.CreateNestedObjectSpace();
        child.SetCompanyOf(Copy(child, 1), CompanyB);
        root.Delete(invoice);

        var conflict = Assert.Single(Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges()).Conflicts);
        Assert.Equal(SpoNestedConflictKind.Deleted, conflict.Kind);
    }

    [ConformanceFact]
    public void ANonPersistentCommitOfAChoiceLeavesNothingPending()
    {
        using var root = BothCompanies(Model());
        _ = root.CreateObject<CmInvoice>(1);
        using var memory = root.CreateNonPersistentObjectSpace();
        var copy = memory.GetObjectByKey<CmInvoice>(1)!;
        memory.SetCompanyOf(copy, CompanyB);
        memory.CommitChanges();
        Assert.False(memory.IsModified);
        Assert.Equal(CompanyB, memory.GetCompanyOf(copy));
    }
}
