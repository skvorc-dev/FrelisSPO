using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Numbers, clones, owned objects and hierarchies under a nested ObjectSpace and beside deleted rows, also through the middle tier.
/// </summary>
public abstract class ChildDataKeepingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Numbered() => new SpoModelBuilder().AddModule<SequenceModule>().Build(NewProvider());

    private static SqInvoice Invoice(ISpoObjectSpace space, string device = "A")
    {
        var invoice = space.CreateObject<SqInvoice>();
        (invoice.DeviceCode, invoice.Year) = (device, 2026);
        return invoice;
    }

    [ConformanceFact]
    public void ACloneTakesTheNextNumberOfItsSeriesAndTheSourceKeepsItsOwn()
    {
        var model = Numbered();
        using var space = Open(model);
        var source = Invoice(space);
        space.CommitChanges();

        var copy = space.Clone(source);
        Assert.Equal((0L, (int?)null, "A", 2026), (copy.Number, copy.Ticket, copy.DeviceCode, copy.Year));
        space.CommitChanges();

        Assert.Equal((1L, 1, 2L, 2), (source.Number, source.Ticket, copy.Number, copy.Ticket));
    }

    [ConformanceFact]
    public void AChildCopiedBeforeTheNumberWasAssignedDoesNotTakeItBack()
    {
        SaInvoice.Server = null;
        var model = new SpoModelBuilder().AddModule<SequentialModule>().Build(NewProvider());
        using var space = Open(model);
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = ("A", 2026, 2);
        using var child = space.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        space.CommitChanges();
        Assert.Equal((1L, 1), (invoice.Number, invoice.Ticket));

        copy.Formatted = "from the child";
        child.CommitChanges();
        space.CommitChanges();

        Assert.Equal((1L, 1), (invoice.Number, invoice.Ticket));
        using var read = Open(model);
        var stored = read.Query<SaInvoice>().Single();
        Assert.Equal((1L, 1, "from the child"), (stored.Number, stored.Ticket, stored.Formatted));
    }

    [ConformanceFact]
    public void ASeriesFieldAChildChangesAfterTheNumberWasAssignedFailsTheRootCommit()
    {
        var model = Numbered();
        using var space = Open(model);
        var invoice = Invoice(space);
        space.CommitChanges();
        using (var child = space.CreateNestedObjectSpace())
        {
            child.GetObject(invoice).DeviceCode = "B";
            child.CommitChanges();
        }

        Assert.Equal(SpoObjectSpaceException.SequentialSeriesChanged, Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        using var read = Open(model);
        Assert.Equal("A", read.Query<SqInvoice>().Single().DeviceCode);
    }

    private SpoModel Cloned() => new SpoModelBuilder().AddModule<CloneTestModule>().Build(NewProvider());

    private static CloneKeyRoot SeedRoot(ISpoObjectSpace space, int notes)
    {
        var root = space.CreateObject<CloneKeyRoot>(new SpoKeyValue("r"));
        root.Title = "root";
        for (var i = 0; i < notes; i++)
            space.CreateObject<CloneKeyNote>().Root = root;
        space.CommitChanges();
        return root;
    }

    private static SpoCloneOptions Keys() => new() { KeyFactory = source => ((SPOLiteObject<string>)source).Id + "-copy" };

    [ConformanceFact]
    public void ACloneLeavesOutOwnedObjectsThatAreDeletedOrBeingRemoved()
    {
        var model = Cloned();
        using var space = Open(model);
        var root = SeedRoot(space, 3);
        var notes = root.Notes.ToList();
        space.Delete(notes[0]);
        space.CommitChanges();
        root.Notes.Remove(notes[1]); // pending

        var copy = space.Clone(root, Keys());

        var kept = Assert.Single(copy.Notes);
        Assert.NotSame(notes[2], kept);
        Assert.Same(notes[2], Assert.Single(root.Notes));
        space.CommitChanges();
        using var read = Open(model);
        Assert.Equal(1, read.Query<CloneKeyNote>().Where(n => n.Root.Id == "r-copy").Count());
        Assert.Equal(1, read.Query<CloneKeyNote>().Where(n => n.Root.Id == "r").Count());
    }

    [ConformanceFact]
    public void ACloneMadeInAChildReachesTheDatabaseOnceThroughTheRoot()
    {
        var model = Cloned();
        using var space = Open(model);
        var root = SeedRoot(space, 2);
        using (var child = space.CreateNestedObjectSpace())
        {
            child.Clone(child.GetObject(root), Keys());
            child.CommitChanges();
        }

        using (var before = Open(model))
            Assert.Equal(1, before.Query<CloneKeyRoot>().Count());
        space.CommitChanges();

        using var read = Open(model);
        Assert.Equal(["r", "r-copy"], read.Query<CloneKeyRoot>().ToList().Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.Equal(2, read.Query<CloneKeyNote>().Where(n => n.Root.Id == "r-copy").Count());
        Assert.Equal(2, read.Query<CloneKeyNote>().Where(n => n.Root.Id == "r").Count());
    }

    private SpoModel Hierarchy() => new SpoModelBuilder().AddModule<HierarchyQueryModule>().Build(NewProvider());

    [ConformanceFact]
    public void ACloneOfAnObjectSpreadOverThreeTablesKeepsItsClassAndEveryField()
    {
        var model = Hierarchy();
        using var space = Open(model);
        var refund = space.CreateObject<HqRefund>();
        (refund.Number, refund.Reason, refund.Bank) = ("R-1", "late", "bank");
        space.CommitChanges();

        HqDocument source = refund;
        var copy = Assert.IsType<HqRefund>(space.Clone(source));
        copy.Number = "R-2";
        space.CommitChanges();

        using var read = Open(model);
        var rows = read.Query<HqDocument>().OrderBy(d => d.Number).ToList().Cast<HqRefund>().ToList();
        Assert.Equal([("R-1", "late", "bank"), ("R-2", "late", "bank")], rows.Select(r => (r.Number, r.Reason, r.Bank)));
    }

    [ConformanceFact]
    public void DerivedObjectsAChildCreatesAndChangesKeepTheirClassAndOwnTableFields()
    {
        var model = Hierarchy();
        using var space = Open(model);
        var refund = space.CreateObject<HqRefund>();
        (refund.Number, refund.Reason, refund.Bank) = ("R-1", "late", "old");
        space.CommitChanges();

        using (var child = space.CreateNestedObjectSpace())
        {
            Assert.IsType<HqRefund>(child.GetObject<HqDocument>(refund)).Number = "R-1b";
            child.GetObject(refund).Bank = "new";
            var partial = child.CreateObject<HqPartialCredit>();
            (partial.Number, partial.Reason, partial.Share) = ("P-1", "part", 40);
            child.CommitChanges();
        }
        space.CommitChanges();

        using var read = Open(model);
        var rows = read.Query<HqDocument>().OrderBy(d => d.Number).ToList();
        var credit = Assert.IsType<HqPartialCredit>(rows[0]);
        var changed = Assert.IsType<HqRefund>(rows[1]);
        Assert.Equal(("P-1", "part", 40), (credit.Number, credit.Reason, credit.Share));
        Assert.Equal(("R-1b", "late", "new"), (changed.Number, changed.Reason, changed.Bank));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOwnedObjectStillPendingIsNotWrittenWhenItsOwnerIsDeleted(bool throughChild)
    {
        var model = Cloned();
        using var space = Open(model);
        var root = SeedRoot(space, 0);
        space.CreateObject<CloneKeyNote>().Root = root;
        if (throughChild)
        {
            using var child = space.CreateNestedObjectSpace();
            child.Delete(child.GetObject(root));
            child.CommitChanges();
        }
        else
            space.Delete(root);

        space.CommitChanges();

        using var read = Open(model);
        Assert.Equal(0, read.Query<CloneKeyRoot>().Count());
        Assert.Equal(0, read.Query<CloneKeyNote>().Count());
    }
}
