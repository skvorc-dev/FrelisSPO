using System.Collections.Specialized;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.NESTCOLL: what a <c>CollectionChanged</c> handler of the parent does while a nested commit merges into it, to an object of the
/// child or of the parent, stays pending for the next commit at the right level; a handler that throws leaves the merge complete.
/// </summary>
public abstract class NestedCollectionHandlerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());

    private (Guid Invoice, Guid Gone, Guid Kept) Seed(SpoModel model)
    {
        AgScript.Reset();
        using var space = Open(model);
        var invoice = space.CreateObject<AgInvoice>();
        invoice.Number = 1;
        var gone = space.CreateObject<AgLine>();
        (gone.Number, gone.Invoice) = (11, invoice);
        var kept = space.CreateObject<AgLine>();
        (kept.Number, kept.Invoice) = (12, invoice);
        space.CommitChanges();
        return (invoice.Id, gone.Id, kept.Id);
    }

    private static void OnFirst(INotifyCollectionChanged collection, NotifyCollectionChangedAction action, Action edit)
    {
        var done = false;
        collection.CollectionChanged += (_, e) =>
        {
            if (done || e.Action != action)
                return;
            done = true;
            edit();
        };
    }

    private int Stored(SpoModel model, Guid line)
    {
        using var fresh = Open(model);
        return fresh.GetObjectByKey<AgLine>(line)!.Number;
    }

    [ConformanceFact]
    public void AnEditMadeWhileAnAddedChildJoinsTheParentsCollectionIsWrittenByTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var kept = invoice.Lines.Single(l => l.Number == 12);
        using var child = parent.CreateNestedObjectSpace();
        var childKept = child.GetObject(kept);
        var added = child.CreateObject<AgLine>();
        added.Number = 13;
        added.Invoice = child.GetObject(invoice);
        childKept.Number = 120;
        OnFirst(invoice.Lines, NotifyCollectionChangedAction.Add, () => childKept.Number = 121);

        child.CommitChanges();

        Assert.Equal(121, childKept.Number);
        Assert.True(child.IsModified);
        child.CommitChanges();
        Assert.Equal(121, kept.Number);
        parent.CommitChanges();
        Assert.Equal(121, Stored(model, data.Kept));
    }

    [ConformanceFact]
    public void AnEditMadeWhileARemovedChildLeavesTheParentsCollectionIsWrittenByTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var (gone, kept) = (invoice.Lines.Single(l => l.Number == 11), invoice.Lines.Single(l => l.Number == 12));
        using var child = parent.CreateNestedObjectSpace();
        var childInvoice = child.GetObject(invoice);
        var childKept = child.GetObject(kept);
        _ = childInvoice.Lines.Count;
        childInvoice.Lines.Remove(childInvoice.Lines.Single(l => l.Number == 11));
        childKept.Number = 120;
        OnFirst(invoice.Lines, NotifyCollectionChangedAction.Remove, () => childKept.Number = 121);

        child.CommitChanges();

        Assert.Equal(121, childKept.Number);
        child.CommitChanges();
        Assert.Equal(121, kept.Number);
        parent.CommitChanges();
        Assert.Equal(121, Stored(model, data.Kept));
        using var fresh = Open(model);
        Assert.Null(fresh.GetObjectByKey<AgLine>(gone.Id));
    }

    [ConformanceFact]
    public void AnEditMadeByAHandlerWhileTheChildsDeleteIsMergedIsWrittenByTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var (gone, kept) = (invoice.Lines.Single(l => l.Number == 11), invoice.Lines.Single(l => l.Number == 12));
        using var child = parent.CreateNestedObjectSpace();
        var childInvoice = child.GetObject(invoice);
        var childKept = child.GetObject(kept);
        _ = childInvoice.Lines.Count;
        childInvoice.Lines.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Remove)
                childKept.Number = 121;
        };
        invoice.Lines.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Remove)
                childKept.Number = 122;
        };
        childKept.Number = 120;
        child.Delete(child.GetObject(gone));

        child.CommitChanges();

        Assert.True(childKept.Number is 121 or 122);
        var expected = childKept.Number;
        child.CommitChanges();
        Assert.Equal(expected, kept.Number);
        parent.CommitChanges();
        Assert.Equal(expected, Stored(model, data.Kept));
    }

    [ConformanceFact]
    public void AnEditMadeByAHandlerToAnObjectOfTheParentIsWrittenByTheParentsCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var kept = invoice.Lines.Single(l => l.Number == 12);
        using var child = parent.CreateNestedObjectSpace();
        var added = child.CreateObject<AgLine>();
        added.Number = 13;
        added.Invoice = child.GetObject(invoice);
        child.GetObject(kept).Number = 120;
        OnFirst(invoice.Lines, NotifyCollectionChangedAction.Add, () => invoice.Number = 7);

        child.CommitChanges();

        Assert.Equal(7, invoice.Number);
        Assert.Equal(120, kept.Number);
        parent.CommitChanges();
        using var fresh = Open(model);
        Assert.Equal(7, fresh.GetObjectByKey<AgInvoice>(data.Invoice)!.Number);
        Assert.Equal(120, fresh.GetObjectByKey<AgLine>(data.Kept)!.Number);
    }

    [ConformanceFact]
    public void AnEditMadeInATwoLevelNestingIsWrittenByTheNextCommitAtEachLevel()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var invoice = root.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var kept = invoice.Lines.Single(l => l.Number == 12);
        using var middle = root.CreateNestedObjectSpace();
        var middleInvoice = middle.GetObject(invoice);
        _ = middleInvoice.Lines.Count;
        var middleKept = middle.GetObject(kept);
        using var inner = middle.CreateNestedObjectSpace();
        var innerKept = inner.GetObject(middleKept);
        var added = inner.CreateObject<AgLine>();
        added.Number = 13;
        added.Invoice = inner.GetObject(middleInvoice);
        innerKept.Number = 120;
        OnFirst(middleInvoice.Lines, NotifyCollectionChangedAction.Add, () => innerKept.Number = 121);

        inner.CommitChanges();

        Assert.Equal(121, innerKept.Number);
        Assert.True(inner.IsModified);
        inner.CommitChanges();
        Assert.Equal(121, middleKept.Number);
        middle.CommitChanges();
        Assert.Equal(121, kept.Number);
        root.CommitChanges();
        Assert.Equal(121, Stored(model, data.Kept));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReferenceMoveHandlerEditsTheChildAfterItsChangesAreAccepted(bool watchRemoval)
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var original = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        var destination = parent.CreateObject<AgInvoice>();
        destination.Number = 2;
        parent.CommitChanges();
        var moved = original.Lines.Single(line => line.Id == data.Gone);
        var kept = original.Lines.Single(line => line.Id == data.Kept);
        Assert.Same(original, moved.Invoice);
        Assert.Empty(destination.Lines);
        using var child = parent.CreateNestedObjectSpace();
        var childKept = child.GetObject(kept);
        childKept.Number = 120;
        child.GetObject(moved).Invoice = child.GetObject(destination);
        var collection = watchRemoval ? original.Lines : destination.Lines;
        var action = watchRemoval ? NotifyCollectionChangedAction.Remove : NotifyCollectionChangedAction.Add;
        OnFirst(collection, action, () => childKept.Number = 121);

        child.CommitChanges();

        Assert.Equal(121, childKept.Number);
        Assert.Equal(120, kept.Number);
        Assert.True(child.IsModified);
        Assert.DoesNotContain(moved, original.Lines);
        Assert.Contains(moved, destination.Lines);
        child.CommitChanges();
        parent.CommitChanges();
        Assert.Equal(121, Stored(model, data.Kept));
        using var fresh = Open(model);
        Assert.Equal(destination.Id, fresh.GetObjectByKey<AgLine>(moved.Id)!.Invoice.Id);
    }

    [ConformanceFact]
    public void ARemovalHandlerCanRedirectTheParentReferenceWithoutLeavingItInTheAbandonedCollection()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var original = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        var destination = parent.CreateObject<AgInvoice>();
        var redirect = parent.CreateObject<AgInvoice>();
        parent.CommitChanges();
        var moved = original.Lines.Single(line => line.Id == data.Gone);
        Assert.Same(original, moved.Invoice);
        Assert.Empty(destination.Lines);
        Assert.Empty(redirect.Lines);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(moved).Invoice = child.GetObject(destination);
        OnFirst(original.Lines, NotifyCollectionChangedAction.Remove, () => moved.Invoice = redirect);

        child.CommitChanges();

        Assert.Same(redirect, moved.Invoice);
        Assert.DoesNotContain(moved, original.Lines);
        Assert.Empty(destination.Lines);
        Assert.Contains(moved, redirect.Lines);
        parent.CommitChanges();
        using var fresh = Open(model);
        Assert.Equal(redirect.Id, fresh.GetObjectByKey<AgLine>(moved.Id)!.Invoice.Id);
    }

    [ConformanceFact]
    public void AThrowingHandlerOfTheParentLeavesTheMergeCompleteAndIsReported()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = parent.GetObjectByKey<AgInvoice>(data.Invoice)!;
        _ = invoice.Lines.Count;
        var kept = invoice.Lines.Single(l => l.Number == 12);
        using var child = parent.CreateNestedObjectSpace();
        var childKept = child.GetObject(kept);
        var added = child.CreateObject<AgLine>();
        added.Number = 13;
        added.Invoice = child.GetObject(invoice);
        childKept.Number = 120;
        invoice.Lines.CollectionChanged += (_, _) => throw new InvalidOperationException("handler");

        var error = Assert.Throws<SpoAfterCommitException>(() => child.CommitChanges());

        Assert.All(error.InnerExceptions, e => Assert.Equal("handler", e.Message));
        Assert.Equal(120, kept.Number);
        Assert.Equal(3, invoice.Lines.Count);
        Assert.False(child.IsModified);
        parent.CommitChanges();
        Assert.Equal(120, Stored(model, data.Kept));
    }
}
