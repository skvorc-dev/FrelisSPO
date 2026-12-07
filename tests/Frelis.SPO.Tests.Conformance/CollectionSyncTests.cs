using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <c>SpoCollection&lt;T&gt;</c> against a database (D-83, card P1.F5c.3a): what is added, moved and removed in memory is what the commit
/// writes, and what a new ObjectSpace then loads.
/// </summary>
public abstract class CollectionSyncTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<SpoQuery> _statements = [];
    private readonly List<string> _writes = [];

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<ReferenceModule>()
            .Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, onWrite: _writes.Add)).OpenObjectSpace(Db);

    private static int[] Numbers(IEnumerable<RqOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    private sealed record Seeded(Guid Ann, Guid Bob);

    // Ann has orders 1 and 2 (both in region north); Bob has order 3.
    private Seeded Seed()
    {
        using var space = Open();
        var ann = space.CreateObject<RqCustomer>();
        ann.Name = "Ann";
        var bob = space.CreateObject<RqCustomer>();
        bob.Name = "Bob";
        var north = space.CreateObject<RqRegion>("north");
        north.Label = "North";
        foreach (var (number, customer, region) in new[] { (1, ann, north), (2, ann, north), (3, bob, (RqRegion?)null) })
        {
            var order = space.CreateObject<RqOrder>();
            (order.Number, order.Customer, order.Region) = (number, customer, region);
        }
        space.CommitChanges();
        _statements.Clear();
        _writes.Clear();
        return new(ann.Id, bob.Id);
    }

    [ConformanceFact]
    public void TheCollectionOfANewOwnerIsLoadedAndEmptyAndRunsNoStatement()
    {
        using var space = Open();
        var customer = space.CreateObject<RqCustomer>();
        _statements.Clear();

        Assert.True(customer.Orders.IsLoaded);
        Assert.Empty(customer.Orders);
        Assert.Empty(_statements);
        Assert.Empty(_writes);
    }

    [ConformanceFact]
    public void TwoChildrenAddedToANewOwnerAreThreeInsertsInSaveOrder()
    {
        Guid id;
        using (var space = Open())
        {
            // The children are created first, so the save order has to put the owner before them.
            var first = space.CreateObject<RqOrder>();
            first.Number = 1;
            var second = space.CreateObject<RqOrder>();
            second.Number = 2;
            var customer = space.CreateObject<RqCustomer>();
            customer.Name = "Ann";
            customer.Orders.Add(first);
            customer.Orders.Add(second);
            Assert.Same(customer, first.Customer);
            _writes.Clear();

            space.CommitChanges();

            Assert.Equal(["insert RqCustomer", "insert RqOrder", "insert RqOrder"], _writes);
            Assert.Equal([1, 2], Numbers(customer.Orders)); // still loaded, still the same two
            id = customer.Id;
        }

        using var check = Open();
        var reloaded = check.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == id);
        Assert.Equal([1, 2], Numbers(reloaded.Orders));
        Assert.All(reloaded.Orders, o => Assert.Equal(id, o.CustomerId));
    }

    [ConformanceFact]
    public void AMovedChildIsOneUpdateOfTheKeyColumnAndTheReloadedCollectionsMatch()
    {
        var data = Seed();
        using (var space = Open())
        {
            var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
            var (ann, bob) = (customers[0], customers[1]);
            var moved = ann.Orders.Single(o => o.Number == 1);
            _writes.Clear();

            bob.Orders.Add(moved);
            Assert.Equal([2], Numbers(ann.Orders));
            Assert.Equal([1, 3], Numbers(bob.Orders));
            Assert.Same(bob, moved.Customer);
            space.CommitChanges();

            var write = Assert.Single(_writes);
            Assert.StartsWith("update RqOrder: ", write, StringComparison.Ordinal);
            var set = write["update RqOrder: ".Length..].Split(',');
            Assert.Contains("Customer", set);
            Assert.DoesNotContain("Number", set);
            Assert.DoesNotContain("Region", set);
        }

        using var check = Open();
        var reloaded = check.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        Assert.Equal([2], Numbers(reloaded[0].Orders));
        Assert.Equal([1, 3], Numbers(reloaded[1].Orders));
        Assert.Equal(data.Bob, reloaded[1].Orders.Single(o => o.Number == 1).CustomerId);
    }

    [ConformanceFact]
    public void AssigningTheReferenceIsTheSameMoveAsAddOnTheCollection()
    {
        Seed();
        using var space = Open();
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        var (ann, bob) = (customers[0], customers[1]);

        ann.Orders.Single(o => o.Number == 2).Customer = bob;

        Assert.Equal([1], Numbers(ann.Orders));
        Assert.Equal([2, 3], Numbers(bob.Orders));
    }

    [ConformanceFact]
    public void ALoadedCollectionMakesEachChildKnowItsOwnerWithoutAStatement()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        _statements.Clear();

        // Both ends are fixed up by the load: the reference of each child is the owner object, not only its key.
        Assert.All(ann.Orders, o => Assert.Same(ann, o.Customer));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void RemovingFromACollectionOfAnOptionalReferenceWritesNull()
    {
        Seed();
        using (var space = Open())
        {
            var north = space.Query<RqRegion>().Include(r => r.Orders).Single();
            var order = north.Orders.Single(o => o.Number == 1);
            _writes.Clear();

            Assert.True(north.Orders.Remove(order));
            Assert.Null(order.Region);
            Assert.Null(order.RegionCode);
            space.CommitChanges();
            Assert.StartsWith("update RqOrder: ", Assert.Single(_writes), StringComparison.Ordinal);
        }

        using var check = Open();
        Assert.Equal([2], Numbers(check.Query<RqRegion>().Include(r => r.Orders).Single().Orders));
        Assert.Null(check.Query<RqOrder>().Single(o => o.Number == 1).RegionCode);
    }

    [ConformanceFact]
    public void RemovingAChildWhoseReferenceIsRequiredIsRefusedAndNothingIsWritten()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        var order = ann.Orders[0];
        _writes.Clear();

        var ex = Assert.Throws<SpoObjectStateException>(() => ann.Orders.Remove(order));
        Assert.Equal("SPO1108", ex.Code);
        Assert.Contains(order, ann.Orders);
        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Empty(_writes);
    }

    [ConformanceFact]
    public void AChildOfAnotherObjectSpaceIsRefusedWithTheOwnerError()
    {
        Seed();
        using var space = Open();
        using var other = Open();
        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        var foreign = other.Query<RqOrder>().Single(o => o.Number == 3);

        var ex = Assert.Throws<SpoObjectStateException>(() => ann.Orders.Add(foreign));

        Assert.Equal("SPO1074", ex.Code);
        Assert.Equal([1, 2], Numbers(ann.Orders));
        Assert.False(other.IsModified);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ANewChildAddedToALoadedCollectionIsInsertedWithTheOwnersKey()
    {
        var data = Seed();
        using (var space = Open())
        {
            var bob = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Name == "Bob");
            var created = space.CreateObject<RqOrder>();
            created.Number = 9;
            bob.Orders.Add(created);
            Assert.Equal([3, 9], Numbers(bob.Orders));
            space.CommitChanges();
            Assert.Equal(["insert RqOrder"], _writes);
        }

        using var check = Open();
        Assert.Equal(data.Bob, check.Query<RqOrder>().Single(o => o.Number == 9).CustomerId);
    }

    [ConformanceFact]
    public void ACollectionThatWasNotLoadedIsAskedAgainWhenItIsLoaded()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        Assert.False(ann.Orders.IsLoaded);
        // Nothing is loaded; the reference moves in memory only.
        space.Query<RqOrder>().Single(o => o.Number == 3).Customer = ann;

        space.Load([ann, bob], c => c.Orders);

        Assert.Equal([1, 2, 3], Numbers(ann.Orders));
        Assert.Empty(bob.Orders);
    }
}
