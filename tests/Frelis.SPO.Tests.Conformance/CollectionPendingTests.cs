using System.Collections.Specialized;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Collections through the life of an ObjectSpace (D-83, card P1.F5c.3b): changes on a collection that is not loaded, the change
/// notifications, and what <c>Rollback</c>, <c>ReloadObject</c>, <c>Refresh</c>, <c>Restore</c> and a committed delete do to a loaded one.
/// </summary>
public abstract class CollectionPendingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<SpoQuery> _statements = [];
    private readonly List<string> _writes = [];

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<ReferenceModule>()
            .Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, onWrite: _writes.Add)).OpenObjectSpace(Db);

    private static int[] Numbers(IEnumerable<RqOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    private sealed record Seeded(Guid Ann, Guid Bob);

    // Ann has orders 1 and 2, and order 5 that is soft-deleted; Bob has order 3.
    private Seeded Seed()
    {
        Guid annId, bobId;
        using (var space = Open())
        {
            var ann = space.CreateObject<RqCustomer>();
            ann.Name = "Ann";
            var bob = space.CreateObject<RqCustomer>();
            bob.Name = "Bob";
            foreach (var (number, customer) in new[] { (1, ann), (2, ann), (3, bob), (5, ann) })
            {
                var order = space.CreateObject<RqOrder>();
                (order.Number, order.Customer) = (number, customer);
            }
            space.CommitChanges();
            space.Delete(space.Query<RqOrder>().Single(o => o.Number == 5));
            space.CommitChanges();
            (annId, bobId) = (ann.Id, bob.Id);
        }
        _statements.Clear();
        _writes.Clear();
        return new(annId, bobId);
    }

    private static List<string> Listen(Frelis.SPO.Abstractions.Entities.SpoCollection<RqOrder> collection)
    {
        var events = new List<string>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action switch
        {
            NotifyCollectionChangedAction.Add => "add:" + ((RqOrder)e.NewItems![0]!).Number,
            NotifyCollectionChangedAction.Remove => "remove:" + ((RqOrder)e.OldItems![0]!).Number,
            _ => e.Action.ToString().ToLowerInvariant(),
        });
        return events;
    }

    // ---- A collection that is not loaded ----

    [ConformanceFact]
    public void ALoadedCollectionKeepsAnObjectMarkedByDeleteAndALoadLeavesItOut()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        Assert.Equal([1, 2], Numbers(ann.Orders));

        space.Delete(ann.Orders.Single(o => o.Number == 1));

        Assert.Equal([1, 2], Numbers(ann.Orders));
        space.Load(ann, c => c.Orders);
        Assert.Equal([2], Numbers(ann.Orders));
    }

    [ConformanceFact]
    public void AReferenceToANewObjectThatIsDeletedStaysAndTheCommitRefusesIt()
    {
        var data = Seed();
        using var space = Open();
        var order = space.Query<RqOrder>().Single(o => o.Number == 1);
        var created = space.CreateObject<RqCustomer>();
        created.Name = "Cid";
        order.Customer = created;

        space.Delete(created);

        Assert.Same(created, order.Customer);
        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void AddAndRemoveOnACollectionThatIsNotLoadedRunNoStatementAndTheLoadMergesThem()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        var one = space.Query<RqOrder>().Single(o => o.Number == 1);
        var three = space.Query<RqOrder>().Single(o => o.Number == 3);
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        _statements.Clear();

        ann.Orders.Add(created);     // a new child
        ann.Orders.Add(three);       // Bob's order moves to Ann
        bob.Orders.Add(one);         // and one of Ann's moves to Bob: for Ann a removal
        Assert.False(ann.Orders.IsLoaded);
        Assert.False(bob.Orders.IsLoaded);
        Assert.Empty(_statements);   // nothing was loaded for any of it
        Assert.Same(ann, created.Customer);

        space.Load([ann, bob], c => c.Orders);

        Assert.Single(_statements); // the one keyed query of the load
        Assert.Equal([2, 3, 9], Numbers(ann.Orders)); // the rows (1, 2), plus what was added (3, 9), minus what left (1)
        Assert.Equal([1], Numbers(bob.Orders));

        space.CommitChanges();
        using var check = Open();
        Assert.Equal([2, 3, 9], Numbers(check.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann).Orders));
    }

    // ---- Notifications ----

    [ConformanceFact]
    public void ALoadRaisesAResetAndEveryLaterChangeItsOwnEvent()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        var events = Listen(ann.Orders);

        space.Load([ann, bob], c => c.Orders);
        Assert.Equal(["reset"], events);

        bob.Orders.Add(ann.Orders.Single(o => o.Number == 1));
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        created.Customer = ann;
        Assert.Equal(["reset", "remove:1", "add:9"], events);

        space.Load(ann, c => c.Orders); // loading again replaces the content
        Assert.Equal(["reset", "remove:1", "add:9", "reset"], events);
    }

    // ---- Rollback ----

    [ConformanceFact]
    public void RollbackPutsAMovedChildBackAndTakesANewChildOut()
    {
        var data = Seed();
        using var space = Open();
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        var (ann, bob) = (customers[0], customers[1]);
        var moved = ann.Orders.Single(o => o.Number == 1);
        bob.Orders.Add(moved);
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        ann.Orders.Add(created);
        Assert.Equal([2, 9], Numbers(ann.Orders));
        Assert.Equal([1, 3], Numbers(bob.Orders));
        var events = Listen(ann.Orders);
        _statements.Clear();

        space.Rollback();

        Assert.Equal([1, 2], Numbers(ann.Orders));
        Assert.Equal([3], Numbers(bob.Orders));
        Assert.Same(ann, moved.Customer);
        Assert.Equal(data.Ann, moved.CustomerId);
        Assert.Empty(_statements); // all in memory
        Assert.Equal(["remove:9", "add:1"], events.Order(StringComparer.Ordinal).Reverse());
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void RollbackDropsWhatWasPendingOnACollectionThatIsNotLoaded()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var three = space.Query<RqOrder>().Single(o => o.Number == 3);
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        ann.Orders.Add(created);
        ann.Orders.Add(three);

        space.Rollback();
        space.Load(ann, c => c.Orders);

        Assert.Equal([1, 2], Numbers(ann.Orders)); // neither the new child nor the moved one
        Assert.Equal(data.Bob, three.CustomerId);
    }

    // ---- ReloadObject and Refresh ----

    [ConformanceFact]
    public void ReloadObjectOfTheOwnerUnloadsItsCollectionsAndTheNextLoadShowsTheDatabase()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        Assert.Equal([1, 2], Numbers(ann.Orders));
        // Another ObjectSpace gives Ann a new order.
        using (var other = Open())
        {
            var order = other.CreateObject<RqOrder>();
            (order.Number, order.Customer) = (7, other.GetObjectByKey<RqCustomer>(data.Ann)!);
            other.CommitChanges();
        }
        var events = Listen(ann.Orders);

        space.ReloadObject(ann);

        Assert.False(ann.Orders.IsLoaded);
        Assert.Equal(["reset"], events);
        space.Load(ann, c => c.Orders);
        Assert.Equal([1, 2, 7], Numbers(ann.Orders));
    }

    [ConformanceFact]
    public void ReloadObjectOfAChildWhoseRowMovedTakesItToItsNewOwnersLoadedCollection()
    {
        var data = Seed();
        using var space = Open();
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        var (ann, bob) = (customers[0], customers[1]);
        var one = ann.Orders.Single(o => o.Number == 1);
        // Another ObjectSpace moves order 1 to Bob.
        using (var other = Open())
        {
            other.Query<RqOrder>().Single(o => o.Number == 1).Customer = other.GetObjectByKey<RqCustomer>(data.Bob)!;
            other.CommitChanges();
        }

        space.ReloadObject(one);

        Assert.Equal(data.Bob, one.CustomerId);
        Assert.Same(bob, one.Customer);
        Assert.Equal([2], Numbers(ann.Orders));
        Assert.Equal([1, 3], Numbers(bob.Orders));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChildReloadRepairsCollectionsBeforeReportingPropertyChanges(bool handlerThrows)
    {
        var data = Seed();
        using var parent = Open();
        var parentAnn = parent.GetObjectByKey<RqCustomer>(data.Ann)!;
        var parentBob = parent.GetObjectByKey<RqCustomer>(data.Bob)!;
        var order = parentAnn.Orders.Single(item => item.Number == 1);
        using var child = parent.CreateNestedObjectSpace();
        var childAnn = child.GetObject(parentAnn);
        var childBob = child.GetObject(parentBob);
        var copy = childAnn.Orders.Single(item => item.Number == 1);
        Assert.Equal([3], Numbers(childBob.Orders));
        int[] annAtNotification = [], bobAtNotification = [];
        var failure = new InvalidOperationException("Notification failed.");
        copy.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != string.Empty)
                return;
            annAtNotification = Numbers(childAnn.Orders);
            bobAtNotification = Numbers(childBob.Orders);
            if (handlerThrows)
                throw failure;
        };

        order.Customer = parentBob;
        var result = Record.Exception(() => child.ReloadObject(copy));

        if (handlerThrows)
            Assert.Same(failure, result);
        else
            Assert.Null(result);
        Assert.Equal([2], annAtNotification);
        Assert.Equal([1, 3], bobAtNotification);
        Assert.Equal([2], Numbers(childAnn.Orders));
        Assert.Equal([1, 3], Numbers(childBob.Orders));
    }

    [ConformanceFact]
    public void AThrowingRootReloadHandlerSeesRepairedCollections()
    {
        var data = Seed();
        using var root = Open();
        var ann = root.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = root.GetObjectByKey<RqCustomer>(data.Bob)!;
        var order = ann.Orders.Single(item => item.Number == 1);
        Assert.Equal([3], Numbers(bob.Orders));
        using (var independent = Open())
        {
            independent.GetObjectByKey<RqOrder>(order.Id)!.Customer = independent.GetObjectByKey<RqCustomer>(data.Bob)!;
            independent.CommitChanges();
        }

        int[] annAtNotification = [], bobAtNotification = [];
        var failure = new InvalidOperationException("Notification failed.");
        order.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != string.Empty)
                return;
            annAtNotification = Numbers(ann.Orders);
            bobAtNotification = Numbers(bob.Orders);
            throw failure;
        };

        Assert.Same(failure, Record.Exception(() => root.ReloadObject(order)));
        Assert.Equal([2], annAtNotification);
        Assert.Equal([1, 3], bobAtNotification);
        Assert.Equal([2], Numbers(ann.Orders));
        Assert.Equal([1, 3], Numbers(bob.Orders));
    }

    [ConformanceFact]
    public void RefreshUnloadsEveryCollection()
    {
        var data = Seed();
        using var space = Open();
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        customers[0].Orders.Add(created);

        space.Refresh();

        Assert.All(customers, c => Assert.False(c.Orders.IsLoaded));
        space.Load(customers, c => c.Orders);
        Assert.Equal([1, 2], Numbers(customers[0].Orders)); // the new child was discarded with the other pending changes
        Assert.Equal([3], Numbers(customers[1].Orders));
        Assert.Equal(data.Ann, customers[0].Id);
    }

    // ---- Delete and Restore ----

    [ConformanceFact]
    public void ACommittedDeleteTakesTheChildOutOfItsOwnersLoadedCollection()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        var two = ann.Orders.Single(o => o.Number == 2);
        var events = Listen(ann.Orders);

        space.Delete(two);
        Assert.Equal([1, 2], Numbers(ann.Orders)); // marked only: still there until the commit
        Assert.Empty(events);

        space.CommitChanges();
        Assert.Equal([1], Numbers(ann.Orders));
        Assert.Equal(["remove:2"], events);
    }

    [ConformanceFact]
    public void ADeleteThatIsRolledBackLeavesTheCollectionAsItWas()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        space.Delete(ann.Orders.Single(o => o.Number == 2));

        space.Rollback();

        Assert.Equal([1, 2], Numbers(ann.Orders));
    }

    [ConformanceFact]
    public void RestoreOfAChildAddsItBackToItsOwnersLoadedCollection()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        Assert.Equal([1, 2], Numbers(ann.Orders)); // the soft-deleted order 5 is hidden
        var five = space.Query<RqOrder>().OnlyDeleted().Single(o => o.Number == 5);
        var events = Listen(ann.Orders);

        space.Restore(five);

        Assert.Equal([1, 2, 5], Numbers(ann.Orders));
        Assert.Equal(["add:5"], events);
        Assert.Same(ann, five.Customer);

        space.CommitChanges();
        using var check = Open();
        Assert.Equal([1, 2, 5], Numbers(check.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann).Orders));
    }

    [ConformanceFact]
    public void ARestoreThatIsRolledBackHidesTheChildAgain()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        space.Restore(space.Query<RqOrder>().OnlyDeleted().Single(o => o.Number == 5));
        Assert.Equal([1, 2, 5], Numbers(ann.Orders));

        space.Rollback();

        Assert.Equal([1, 2], Numbers(ann.Orders));
    }

    [ConformanceFact]
    public void ANewChildThatIsDeletedBeforeItsFirstCommitLeavesTheCollectionAtOnce()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        var created = space.CreateObject<RqOrder>();
        created.Number = 9;
        ann.Orders.Add(created);

        space.Delete(created); // never written: it simply leaves the ObjectSpace

        Assert.Equal([1, 2], Numbers(ann.Orders));
        space.CommitChanges();
        Assert.Empty(_writes);
    }
}
