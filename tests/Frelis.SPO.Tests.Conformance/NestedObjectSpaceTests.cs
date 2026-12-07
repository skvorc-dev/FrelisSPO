using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The core of a nested ObjectSpace (card P1.F5b.1, D-82): copies of the parent's instances made on first touch, <c>GetObject</c> both ways,
/// and queries that run through the root and map their rows through the identity maps of the chain. The change versions of the ancestors say
/// what a child commit conflicts with (card P1.F5b.2a); the commit itself is card P1.F5b.2b.
/// </summary>
public abstract class NestedObjectSpaceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;

    private SpoModel Model() => new SpoModelBuilder().AddModule<HookModule>().Build(NewProvider());

    private sealed record Seeded(Guid Customer, Guid First, Guid Second, Guid Third);

    // One customer with two orders (A-1, A-2) and one order without a customer (B-1), every Total 1. The hook trace starts empty behind it.
    private Seeded Seed(SpoModel model)
    {
        HkTrace.Lines.Clear();
        using var space = Open(model);
        var customer = space.CreateObject<HkCustomer>();
        customer.Name = "Ann";
        var first = space.CreateObject<HkOrder>();
        (first.Number, first.Customer) = ("A-1", customer);
        var second = space.CreateObject<HkOrder>();
        (second.Number, second.Customer) = ("A-2", customer);
        var third = space.CreateObject<HkOrder>();
        third.Number = "B-1";
        space.CommitChanges();
        HkTrace.Lines.Clear();
        return new(customer.Id, first.Id, second.Id, third.Id);
    }

    [ConformanceFact]
    public void ARootHasNoParentAndAChildNamesItsParent()
    {
        var model = Model();
        using var root = Open(model);
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();

        Assert.False(root.IsNested);
        Assert.Null(root.Parent);
        Assert.True(child.IsNested);
        Assert.Same(root, child.Parent);
        Assert.True(grand.IsNested);
        Assert.Same(child, grand.Parent);
        Assert.Same(root.Context, child.Context);
        Assert.Same(root.Context, grand.Context);
    }

    [ConformanceFact]
    public void AChangeInTheChildIsNotVisibleOnTheParentsInstanceAndGetObjectPairsTheInstancesBothWays()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        HkTrace.Lines.Clear();
        using var child = parent.CreateNestedObjectSpace();

        var copy = child.GetObject(order);

        Assert.NotSame(order, copy);
        Assert.Equal(order.Id, copy.Id);
        Assert.Equal("A-1", copy.Number);
        Assert.Same(copy, child.GetObject(order)); // the copy is made once
        Assert.Same(copy, child.GetObjectByKey<HkOrder>(data.First));
        Assert.Same(order, parent.GetObject(copy));
        copy.Total = 42;
        copy.Number = "changed";
        Assert.Equal(1, order.Total);
        Assert.Equal("A-1", order.Number);
        Assert.False(parent.IsModified);
        Assert.True(child.IsModified);
    }

    [ConformanceFact]
    public void ACopyTakesTheParentsCurrentValuesWithNoChangeBitsAndRunsNoHook()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        order.Total = 7; // uncommitted: the copy shows the parent's instance, not the database
        HkTrace.Lines.Clear();
        using var child = parent.CreateNestedObjectSpace();
        int loaded = 0, announced = 0, changed = 0;
        child.ObjectLoaded += (_, _) => loaded++;
        child.ObjectsChanged += (_, _) => announced++;
        child.ObjectChanged += (_, _) => changed++;

        var copy = child.GetObject(order);

        Assert.Equal(7, copy.Total);
        Assert.False(child.IsModified);
        Assert.False(child.IsModifiedObject(copy));
        Assert.Empty(child.ModifiedObjects);
        Assert.Equal(7, child.GetOriginalValue(copy, nameof(HkOrder.Total))); // the parent's current value is the copy's baseline
        Assert.Empty(HkTrace.Lines); // no AfterConstruction, OnLoading or OnLoaded
        Assert.Equal((0, 0, 0), (loaded, announced, changed)); // a copy reports nothing
        copy.Total = 8;
        Assert.True(child.IsModifiedObject(copy));
        Assert.Equal(7, child.GetOriginalValue(copy, nameof(HkOrder.Total)));
        Assert.Equal(7, order.Total);
        Assert.True(parent.IsModifiedObject(order));
        Assert.Equal(1, changed);
    }

    [ConformanceFact]
    public void ARowOnlyTheChildReadsIsLoadedWithItsHooksButACopyIsNot()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        _ = parent.GetObjectByKey<HkOrder>(data.First);
        HkTrace.Lines.Clear();
        using var child = parent.CreateNestedObjectSpace();

        var copy = child.GetObjectByKey<HkOrder>(data.First)!;
        Assert.Empty(HkTrace.Lines);

        var read = child.GetObjectByKey<HkOrder>(data.Second)!;
        Assert.Equal("A-2", read.Number);
        Assert.Contains(HkTrace.Lines, line => line.StartsWith("OnLoaded:order:", StringComparison.Ordinal));
        Assert.Equal(1, HkTrace.Lines.Count(line => line.StartsWith("OnLoaded:order:", StringComparison.Ordinal))); // the copy did not add one
        Assert.NotNull(copy);
    }

    [ConformanceFact]
    public void ThreeLevelsDeepEachSpaceHoldsItsOwnCopyAndTheObjectsPairUpAcrossTheChain()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var order = root.GetObjectByKey<HkOrder>(data.First)!;
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();

        var inChild = child.GetObject(order);
        inChild.Total = 20; // before the grandchild touches the object: the grandchild copies the child's instance
        var inGrand = grand.GetObject(order);

        Assert.NotSame(inChild, inGrand);
        Assert.NotSame(order, inGrand);
        Assert.Equal(20, inGrand.Total);
        Assert.Same(inGrand, grand.GetObject(inChild));
        Assert.Same(inChild, child.GetObject(inGrand));
        Assert.Same(order, root.GetObject(inGrand));
        inGrand.Total = 30;
        inChild.Total = 21; // after: the grandchild's copy keeps what it copied
        Assert.Equal(30, inGrand.Total);
        Assert.Equal(1, order.Total);
        Assert.Equal(21, inChild.Total);
        Assert.False(root.IsModified);
    }

    [ConformanceFact]
    public void AQueryMapsItsRowsThroughTheChainNearestInstanceFirstAndHidesWhatTheParentDeleted()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<HkOrder>(data.First)!;
        first.Total = 99; // changed, not committed
        parent.Delete(parent.GetObjectByKey<HkOrder>(data.Second)!); // marked, not committed
        var created = parent.CreateObject<HkOrder>();
        created.Number = "P-new";
        using var child = parent.CreateNestedObjectSpace();

        var rows = child.Query<HkOrder>().OrderBy(o => o.Number).ToList();

        Assert.Equal(["A-1", "B-1"], rows.Select(o => o.Number)); // A-2 is hidden, the parent's new object is no query result
        var copy = rows[0];
        Assert.NotSame(first, copy);
        Assert.Equal(99, copy.Total); // a fresh copy of the parent's changed instance
        Assert.Same(first, parent.GetObject(copy));
        Assert.DoesNotContain(rows, o => o.Number == "P-new");
        Assert.Equal(1, rows[1].Total); // a row no ancestor holds comes from the database

        // A row the child holds already: the child's own instance wins.
        copy.Total = 5;
        Assert.Same(copy, child.Query<HkOrder>().Single(o => o.Number == "A-1"));
        Assert.Equal(5, copy.Total);
        Assert.Equal(99, first.Total);
        Assert.Same(copy, child.Query<HkOrder>().OrderBy(o => o.Number).First());
    }

    [ConformanceFact]
    public void ARowMarkedForDeleteInAnyAncestorIsHiddenAndTheChildCannotGetIt()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var doomed = root.GetObjectByKey<HkOrder>(data.Third)!;
        var keep = root.GetObjectByKey<HkOrder>(data.First)!;
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();
        var inChild = child.GetObject(doomed);
        child.Delete(inChild); // marked in the child; the root still has it unmarked
        root.Delete(root.GetObjectByKey<HkOrder>(data.Second)!); // marked in the root, which neither child has touched

        var seen = grand.Query<HkOrder>().ToList();
        Assert.DoesNotContain(seen, o => o.Number == "B-1");
        Assert.DoesNotContain(seen, o => o.Number == "A-2");
        Assert.Null(grand.GetObjectByKey<HkOrder>(data.Third));
        var error = Assert.Throws<SpoObjectSpaceException>(() => grand.GetObject(doomed));
        Assert.Equal(SpoObjectSpaceException.RowMissing, error.Code);
        Assert.Contains(grand.Query<HkOrder>().ToList(), o => o.Number == "A-1");
        Assert.Same(keep, root.GetObject(grand.GetObject(keep)));
        Assert.Null(child.Query<HkOrder>().FirstOrDefault(o => o.Number == "A-2"));
        // An object a child holds a copy of stays in that child, whatever an ancestor marks afterwards (a conflict for the child commit, card P1.F5b.2b).
        root.Delete(keep);
        Assert.Contains(grand.Query<HkOrder>().ToList(), o => o.Number == "A-1");
    }

    [ConformanceFact]
    public void ACountAndAnAggregateInTheChildAreTheDatabasesAnswer()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        parent.GetObjectByKey<HkOrder>(data.First)!.Total = 50;
        parent.Delete(parent.GetObjectByKey<HkOrder>(data.Second)!);
        parent.CreateObject<HkOrder>().Number = "P-new";
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(parent.GetObjectByKey<HkOrder>(data.First)!).Total = 70;

        using var reader = Open(model);
        Assert.Equal(reader.Query<HkOrder>().Count(), child.Query<HkOrder>().Count());
        Assert.Equal(3, child.Query<HkOrder>().Count());
        Assert.True(child.Query<HkOrder>().Any(o => o.Number == "A-2")); // the database still has it
        Assert.Equal(reader.Query<HkOrder>().Sum(o => o.Total), child.Query<HkOrder>().Sum(o => o.Total));
        Assert.Equal(3, child.Query<HkOrder>().Sum(o => o.Total));
        Assert.Equal(reader.Query<HkOrder>().Max(o => o.Total), child.Query<HkOrder>().Max(o => o.Total));
    }

    [ConformanceFact]
    public void AChildQueryRunsTheStatementTheParentWouldRun()
    {
        var statements = new List<SpoQuery>();
        var model = new SpoModelBuilder().AddModule<HookModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: statements.Add));
        var data = Seed(model);
        using var parent = Open(model);
        _ = parent.GetObjectByKey<HkOrder>(data.First); // the parent holds a row the query returns: it changes the rows, never the statement
        statements.Clear();
        _ = parent.Query<HkOrder>().Where(o => o.Total > 0).OrderBy(o => o.Number).Skip(1).Take(5).ToList();
        var inParent = statements.ToList();
        statements.Clear();
        using var child = parent.CreateNestedObjectSpace();

        _ = child.Query<HkOrder>().Where(o => o.Total > 0).OrderBy(o => o.Number).Skip(1).Take(5).ToList();

        Assert.Equal(inParent.Select(q => (q.Table.Name, q.Where, q.Skip, q.Take)), statements.Select(q => (q.Table.Name, q.Where, q.Skip, q.Take)));
        Assert.NotEmpty(statements);
    }

    [ConformanceFact]
    public void AReferenceOfACopyPointsAtTheChildsCopyMadeOnFirstRead()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        var customer = order.Customer!; // the parent's instance of the customer
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(order);

        var inChild = copy.Customer;

        Assert.NotNull(inChild);
        Assert.NotSame(customer, inChild);
        Assert.Equal("Ann", inChild.Name);
        Assert.Same(inChild, child.GetObject(customer));
        Assert.Same(customer, parent.GetObject(inChild));
        inChild.Name = "Anne";
        Assert.Equal("Ann", customer.Name);
        Assert.Same(inChild, child.GetObject(order).Customer);
        Assert.Null(child.GetObject(parent.GetObjectByKey<HkOrder>(data.Third)!).Customer);
    }

    [ConformanceFact]
    public void ANewObjectOfTheChildNeverReachesTheParentBeforeACommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var parentNew = parent.CreateObject<HkOrder>();
        using var child = parent.CreateNestedObjectSpace();

        // A new object of the parent has a copy in the child (card P1.F5b.2b), which is not the parent's instance.
        Assert.NotSame(parentNew, child.GetObject(parentNew));

        var childNew = child.CreateObject<HkOrder>();
        childNew.Number = "C-new";
        Assert.Equal(SpoObjectSpaceException.NotSaved, Assert.Throws<SpoObjectSpaceException>(() => parent.GetObject(childNew)).Code);
        Assert.Null(parent.GetObjectByKey<HkOrder>(childNew.Id));
        Assert.Same(childNew, child.GetObjectByKey<HkOrder>(childNew.Id));
        Assert.DoesNotContain(parent.ModifiedObjects, o => ReferenceEquals(o, childNew));
        Assert.Single(parent.ModifiedObjects); // only its own new object
        Assert.NotEqual(Guid.Empty, data.First);
    }

    [ConformanceFact]
    public void AChildNeverWritesAndDisposingItLeavesTheParentAndTheDatabaseAlone()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        var child = parent.CreateNestedObjectSpace();
        child.GetObject(order).Total = 500;
        child.CreateObject<HkOrder>().Number = "C-new";

        // Every member that writes to the database is refused, with nothing sent; the commit merges into the parent (card P1.F5b.2b).
        // A child of a remote ObjectSpace meets the remote refusal first (SPO1216): the member never reaches the wire either way.
        string[] refused = [SpoObjectSpaceException.NestedRefused, SpoObjectSpaceException.RemoteRefused];
        Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => child.ExecuteInTransaction(_ => { })).Code, refused);
        Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => child.GetForUpdate<HkOrder>(data.First, SpoLockMode.Exclusive)).Code, refused);
        child.Dispose();

        Assert.Equal(1, order.Total);
        Assert.False(parent.IsModified);
        parent.GetObjectByKey<HkOrder>(data.Second)!.Total = 3;
        parent.CommitChanges(); // the parent's connection still works
        using var reader = Open(model);
        Assert.Equal(1, reader.GetObjectByKey<HkOrder>(data.First)!.Total);
        Assert.Equal(3, reader.GetObjectByKey<HkOrder>(data.Second)!.Total);
        Assert.Equal(3, reader.Query<HkOrder>().Count());
    }

    [ConformanceFact]
    public void ACommitOfTheParentWritesWhatTheChildDidNotTouchAndTheChildSeesTheRowsAfterwards()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var inChild = child.GetObject(parent.GetObjectByKey<HkOrder>(data.First)!);

        parent.GetObjectByKey<HkOrder>(data.First)!.Total = 11;
        parent.CommitChanges();

        Assert.Equal(1, inChild.Total); // a copy is a snapshot of the parent's instance at first touch
        Assert.Same(inChild, child.Query<HkOrder>().Single(o => o.Number == "A-1")); // the child's own instance still wins
        Assert.Same(inChild, child.GetObject(parent.GetObjectByKey<HkOrder>(data.First)!));
    }

    [ConformanceFact]
    public void AHierarchyRowBecomesACopyOfItsOwnClassWithTheValuesOfEveryLevel()
    {
        var model = new SpoModelBuilder().AddModule<HierarchyQueryModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var invoice = seed.CreateObject<HqInvoice>();
            (invoice.Number, invoice.Total) = ("I-1", 5);
            var refund = seed.CreateObject<HqRefund>();
            (refund.Number, refund.Reason, refund.Bank) = ("R-1", "damaged", "Main");
            var gone = seed.CreateObject<HqTransfer>();
            (gone.Number, gone.Account) = ("T-1", "42");
            seed.CommitChanges();
        }

        using var parent = Open(model);
        var held = parent.Query<HqDocument>().OrderBy(d => d.Number).ToList();
        ((HqInvoice)held[0]).Total = 9;
        parent.Delete(held[2]);
        using var child = parent.CreateNestedObjectSpace();

        var rows = child.Query<HqDocument>().OrderBy(d => d.Number).ToList();

        Assert.Equal(2, rows.Count); // the transfer the parent deleted is hidden
        var invoiceCopy = Assert.IsType<HqInvoice>(rows[0]);
        var refundCopy = Assert.IsType<HqRefund>(rows[1]);
        Assert.NotSame(held[0], invoiceCopy);
        Assert.NotSame(held[1], refundCopy);
        Assert.Equal((9, "I-1"), (invoiceCopy.Total, invoiceCopy.Number));
        Assert.Equal(("damaged", "Main", "R-1"), (refundCopy.Reason, refundCopy.Bank, refundCopy.Number));
        Assert.Same(held[1], parent.GetObject(refundCopy));
        Assert.Same(refundCopy, child.GetObject(held[1]));
        Assert.Same(invoiceCopy, child.GetObjectByKey<HqInvoice>(invoiceCopy.Id));
        refundCopy.Bank = "Other";
        Assert.Equal("Main", ((HqRefund)held[1]).Bank);
    }

    // What the child commit of card P1.F5b.2b asks for a field the child changed, for a delete, and for an object deleted above it.
    private static bool Conflicts(ISpoObjectSpace child, SPOLiteObject copy, string property) =>
        ((SpoObjectSpace)child).IsChangedAbove(copy, copy.SpoSlotOf(property));

    private static bool ChangedAbove(ISpoObjectSpace child, SPOLiteObject copy) => ((SpoObjectSpace)child).IsChangedAbove(copy);

    private static bool DeletedAbove(ISpoObjectSpace child, SPOLiteObject copy) => ((SpoObjectSpace)child).IsDeletedAbove(copy);

    [ConformanceFact]
    public void AParentWriteAfterTheCopyConflictsOnThatFieldOnly()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        var other = parent.GetObjectByKey<HkOrder>(data.Second)!;
        using var child = parent.CreateNestedObjectSpace();
        order.Note = "before the copy";
        var copy = child.GetObject(order);
        var untouched = child.GetObject(other);
        copy.Total = 5; // the child's own writes are no conflict
        copy.Note = "child";

        Assert.False(ChangedAbove(child, copy));
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Note)));

        order.Number = "after";

        Assert.True(Conflicts(child, copy, nameof(HkOrder.Number)));
        Assert.True(ChangedAbove(child, copy)); // a delete of the child would conflict
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Total)));
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Note)));
        Assert.False(ChangedAbove(child, untouched));
        Assert.False(DeletedAbove(child, copy));
    }

    [ConformanceFact]
    public void ARollbackOfTheParentConflictsWithTheFieldItPutBack()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        using var child = parent.CreateNestedObjectSpace();
        order.Total = 7;
        var copy = child.GetObject(order);
        copy.Total = 8;
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Total)));

        parent.Rollback();

        Assert.Equal(1, order.Total);
        Assert.True(Conflicts(child, copy, nameof(HkOrder.Total)));
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Number)));
        Assert.True(ChangedAbove(child, copy));
    }

    [ConformanceFact]
    public void ARootCommitOfTheParentConflictsOnTheSystemFieldsItStampsButOnNoOtherField()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        using var child = parent.CreateNestedObjectSpace();
        order.Number = "written before the copy";
        var copy = child.GetObject(order);
        copy.Total = 8;

        parent.CommitChanges();

        Assert.False(Conflicts(child, copy, nameof(HkOrder.Total)));
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Number))); // written, but not after the copy
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Note)));
        Assert.True(Conflicts(child, copy, nameof(HkOrder.Version)));
        Assert.True(Conflicts(child, copy, nameof(HkOrder.ModifiedAt)));
        Assert.True(ChangedAbove(child, copy));
        Assert.False(DeletedAbove(child, copy));

        // A commit resets nothing: a copy made after it starts from the new versions.
        using var later = parent.CreateNestedObjectSpace();
        var fresh = later.GetObject(order);
        Assert.False(ChangedAbove(later, fresh));
        order.Total = 3;
        Assert.True(Conflicts(later, fresh, nameof(HkOrder.Total)));
    }

    [ConformanceFact]
    public void AReloadOfTheParentConflictsWithEveryFieldItReadAgain()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        var kept = parent.GetObjectByKey<HkOrder>(data.Second)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(order);
        var other = child.GetObject(kept);

        parent.ReloadObject(order);

        Assert.True(Conflicts(child, copy, nameof(HkOrder.Total)));
        Assert.True(Conflicts(child, copy, nameof(HkOrder.Customer)));
        Assert.True(ChangedAbove(child, copy));
        Assert.False(ChangedAbove(child, other));
    }

    [ConformanceFact]
    public void ARowTheChildReadItselfConflictsWithWhatAnAncestorWritesLater()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObjectByKey<HkOrder>(data.Second)!; // no ancestor holds it

        Assert.False(ChangedAbove(child, copy));
        var order = parent.GetObjectByKey<HkOrder>(data.Second)!;
        Assert.False(ChangedAbove(child, copy)); // loading it writes nothing

        order.Note = "parent";

        Assert.True(Conflicts(child, copy, nameof(HkOrder.Note)));
        Assert.False(Conflicts(child, copy, nameof(HkOrder.Total)));
    }

    [ConformanceFact]
    public void AGrandchildSeesTheWritesOfEveryLevelUpToTheOneItCopiedFrom()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var order = root.GetObjectByKey<HkOrder>(data.First)!;
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();
        var inGrand = grand.GetObject(order); // copied from the root: the child holds nothing
        Assert.False(ChangedAbove(grand, inGrand));

        var inChild = child.GetObject(order); // the child's copy is newer than the grandchild's
        Assert.False(ChangedAbove(grand, inGrand));
        inChild.Total = 4;
        Assert.True(Conflicts(grand, inGrand, nameof(HkOrder.Total)));
        Assert.False(Conflicts(grand, inGrand, nameof(HkOrder.Number)));
        Assert.False(ChangedAbove(child, inChild)); // its own write

        order.Number = "root";
        Assert.True(Conflicts(grand, inGrand, nameof(HkOrder.Number)));
        Assert.True(Conflicts(child, inChild, nameof(HkOrder.Number)));
        Assert.False(Conflicts(child, inChild, nameof(HkOrder.Total)));

        // A copy of the child's instance: what the child and the root wrote before it is in it.
        using var second = child.CreateNestedObjectSpace();
        var late = second.GetObject(inChild);
        Assert.False(Conflicts(second, late, nameof(HkOrder.Total)));
        inChild.Total = 6;
        Assert.True(Conflicts(second, late, nameof(HkOrder.Total)));
    }

    [ConformanceFact]
    public void ADeleteMarkOfAnAncestorIsADeletionUntilItIsTakenBackAndACommittedDeleteStaysOne()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(order);

        parent.Delete(order);
        Assert.True(DeletedAbove(child, copy));
        parent.Rollback();
        Assert.False(DeletedAbove(child, copy));
        Assert.False(ChangedAbove(child, copy)); // a delete mark writes no field

        parent.Delete(order);
        parent.CommitChanges();

        Assert.True(DeletedAbove(child, copy));
    }

    [ConformanceFact]
    public void AnObjectARefreshFindsGoneIsADeletion()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(order);
        using (var other = Open(model))
        {
            other.Delete(other.GetObjectByKey<HkOrder>(data.First)!);
            other.CommitChanges();
        }
        Assert.False(DeletedAbove(child, copy));

        parent.Refresh();

        Assert.True(DeletedAbove(child, copy));
    }

    [ConformanceFact]
    public void ANewObjectOfTheChildConflictsWithNothing()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var created = child.CreateObject<HkOrder>();

        Assert.False(ChangedAbove(child, created));
        Assert.False(DeletedAbove(child, created));
    }

    [ConformanceFact]
    public void ARolledBackBlockStampsTheSystemFieldsItPutsBackButNotTheFieldsTheApplicationKeeps()
    {
        if (_remote)
            return; // a remote ObjectSpace runs no transaction block
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var order = parent.GetObjectByKey<HkOrder>(data.First)!;
        using var child = parent.CreateNestedObjectSpace();
        var (written, stamped) = (0u, 0u);

        Assert.Throws<InvalidOperationException>(() => parent.ExecuteInTransaction(_ =>
        {
            order.Total = 2;
            parent.CommitChanges();
            written = order.SpoSlotVersion(order.SpoSlotOf(nameof(HkOrder.Total)));
            stamped = order.SpoChangeVersion;
            throw new InvalidOperationException("the block fails");
        }));

        Assert.Equal(2, order.Total); // the application's value stays, changed again
        Assert.Equal(written, order.SpoSlotVersion(order.SpoSlotOf(nameof(HkOrder.Total))));
        Assert.True(order.SpoSlotVersion(order.SpoSlotOf(nameof(HkOrder.Version))) > stamped);
        Assert.True(order.SpoSlotVersion(order.SpoSlotOf(nameof(HkOrder.ModifiedAt))) > stamped);
    }

    [ConformanceFact]
    public void ANumberTakenBackFromAFailedCommitIsAWriteOfItsField()
    {
        if (_remote)
            return; // a remote client is never given the number of a commit that failed
        var model = new SpoModelBuilder().AddModule<SequentialModule>().Build(NewProvider());
        using var parent = Open(model);
        var invoice = parent.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = ("D1", 2026, 1);
        parent.CommitChanges();
        using var child = parent.CreateNestedObjectSpace();
        invoice.Status = 2; // finalized: the next commit assigns the number
        var assigned = 0u;
        SaInvoice.Server = (item, save) =>
        {
            assigned = item.SpoSlotVersion(item.SpoSlotOf(nameof(SaInvoice.Number)));
            save.Reject("NOT-YET", "Not yet.");
        };
        try
        {
            Assert.Throws<SpoCommitRejectedException>(() => parent.CommitChanges());
        }
        finally
        {
            SaInvoice.Server = null;
        }

        Assert.Equal(0, invoice.Number);
        Assert.NotEqual(0u, assigned);
        Assert.True(invoice.SpoSlotVersion(invoice.SpoSlotOf(nameof(SaInvoice.Number))) > assigned);
    }
}
