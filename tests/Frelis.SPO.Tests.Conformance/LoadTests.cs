using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class LoadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
    private readonly List<SpoQuery> _statements = [];

    private ISpoObjectSpace Open(int? maxParameters = null) =>
        // Explicit loading: these classes pin what Include and Load do and that reading an unloaded reference or collection is
        // SPO1033, never a statement of its own (the strict mode of D-83). Lazy loading has its own class, LazyLoadTests.
        new SpoModelBuilder().AddModule<IncludeModule>().UseTimeProvider(_time).UseExplicitLoading()
            .Build(new CommitFaultProvider(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters)).OpenObjectSpace(Db);

    // Ann (north, profile) has orders 1, 2 and a deleted order 4; Bob has order 3, assigned to Ann; Cy has none.
    private void Seed()
    {
        using var space = Open();
        var north = space.CreateObject<IncRegion>();
        north.Name = "north";
        var ann = space.CreateObject<IncCustomer>();
        ann.Name = "Ann";
        ann.Region = north;
        var bob = space.CreateObject<IncCustomer>();
        bob.Name = "Bob";
        space.CreateObject<IncCustomer>().Name = "Cy";
        var incProfile = space.CreateObject<IncProfile>();
        incProfile.Customer = ann;
        incProfile.Bio = "hello";
        var incOrder = space.CreateObject<IncOrder>();
        incOrder.Customer = ann;
        incOrder.Number = 1;
        var incOrder2 = space.CreateObject<IncOrder>();
        incOrder2.Customer = ann;
        incOrder2.Number = 2;
        var incOrder3 = space.CreateObject<IncOrder>();
        incOrder3.Customer = bob;
        incOrder3.Number = 3;
        incOrder3.Assignee = ann;
        var incOrder4 = space.CreateObject<IncOrder>();
        incOrder4.Customer = ann;
        incOrder4.Number = 4;
        space.CommitChanges();
        space.Delete(space.Query<IncOrder>().Single(o => o.Number == 4));
        space.CommitChanges();
    }

    [ConformanceFact]
    public void LoadFillsAReferenceAnInverseReferenceAndACollectionWithOneStatementEach()
    {
        Seed();
        using var space = Open();
        var order = space.Query<IncOrder>().Single(o => o.Number == 3);
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        _statements.Clear();

        space.Load(order, o => o.Customer);
        space.Load(ann, c => c.Profiles);
        space.Load(ann, c => c.Orders);
        Assert.Equal(3, _statements.Count);
        Assert.Equal("Bob", order.Customer!.Name);
        Assert.Equal("hello", ann.Profiles[0].Bio);
        Assert.Equal([1, 2], ann.Orders.Select(o => o.Number).Order()); // the deleted order 4 stays hidden
        Assert.Equal(3, _statements.Count);
    }

    [ConformanceFact]
    public void LoadForManyParentsIsOneStatementPerBatch()
    {
        Seed();
        using var space = Open();
        var customers = space.Query<IncCustomer>().OrderBy(c => c.Name).ToList();
        _statements.Clear();
        space.Load(customers, c => c.Orders);
        Assert.Single(_statements);
        Assert.Equal([1, 2], customers[0].Orders.Select(o => o.Number).Order());
        Assert.Equal([3], customers[1].Orders.Select(o => o.Number));
        Assert.Empty(customers[2].Orders);

        var orders = space.Query<IncOrder>().ToList();
        _statements.Clear();
        space.Load(orders, o => o.Customer);
        Assert.Single(_statements);
        Assert.All(orders, o => Assert.Equal(o.CustomerId, o.Customer!.Id));
    }

    [ConformanceFact]
    public void ManyParentsAboveTheParameterLimitAreSplitIntoBatches()
    {
        using (var space = Open())
        {
            for (var i = 0; i < 25; i++)
            {
                var customer = space.CreateObject<IncCustomer>();
                customer.Name = "bulk" + i;
                var incOrder = space.CreateObject<IncOrder>();
                incOrder.Customer = customer;
                incOrder.Number = i;
            }
            space.CommitChanges();
        }
        using var small = Open(maxParameters: 12);
        var customers = small.Query<IncCustomer>().ToList();
        _statements.Clear();
        small.Load(customers, c => c.Orders);
        Assert.Equal(3, _statements.Count); // 11 keys per statement
        Assert.All(customers, c => Assert.Single(c.Orders));
    }

    [ConformanceFact]
    public void LoadingAgainReplacesTheContentOfTheSameCollection()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        space.Load(ann, c => c.Orders);
        var first = ann.Orders;
        Assert.Equal(2, first.Count);

        var incOrder = space.CreateObject<IncOrder>();
        incOrder.Customer = ann;
        incOrder.Number = 9;
        Assert.Equal(3, ann.Orders.Count); // the reference put it there at once
        space.CommitChanges();
        space.Load(ann, c => c.Orders);
        Assert.Equal([1, 2, 9], ann.Orders.Select(o => o.Number).Order());
        Assert.Same(first, ann.Orders); // one collection per owner: a load replaces its content
        Assert.Equal(3, first.Count);

        // Include fills the collection of the same tracked owner.
        var included = space.Query<IncCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        Assert.Same(ann, included);
        Assert.Same(first, included.Orders);
    }

    [ConformanceFact]
    public void LoadingAReferenceAgainFollowsTheCurrentKey()
    {
        Seed();
        using var space = Open();
        var order = space.Query<IncOrder>().Single(o => o.Number == 1);
        space.Load(order, o => o.Customer);
        Assert.Equal("Ann", order.Customer!.Name);
        // A key set without its object leaves the reference unloaded: only the key moved on.
        ReferenceKey.Set(order, "Customer", space.Query<IncCustomer>().Single(c => c.Name == "Cy").Id);
        Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer);
        space.Load(order, o => o.Customer);
        Assert.Equal("Cy", order.Customer!.Name);
    }

    [ConformanceFact]
    public void LoadKeepsTheValuesOfTrackedInstances()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        var order = space.Query<IncOrder>().Single(o => o.Number == 1);
        ann.Name = "Annabel"; // not saved
        space.Load(order, o => o.Customer);
        Assert.Same(ann, order.Customer);
        Assert.Equal("Annabel", order.Customer!.Name);
    }

    [ConformanceFact]
    public async Task AsyncTwinsDoTheSameWork()
    {
        Seed();
        using var space = Open();
        var customers = space.Query<IncCustomer>().OrderBy(c => c.Name).ToList();
        _statements.Clear();
        await space.LoadAsync(customers, c => c.Orders, CancellationToken.None);
        Assert.Single(_statements);
        Assert.Equal([3], customers[1].Orders.Select(o => o.Number));
        await space.LoadAsync(customers[0], c => c.Profiles, CancellationToken.None);
        Assert.Equal("hello", customers[0].Profiles[0].Bio);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.LoadAsync(customers[0], c => c.Orders, cancelled.Token));
    }

    [ConformanceFact]
    public void ADetachedOrUnknownEntityIsAnErrorWithACode()
    {
        Seed();
        using var space = Open();
        using var other = Open();
        var foreign = other.Query<IncOrder>().First();
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var detached = new IncOrder { Number = 7 };
#pragma warning restore SPO0047
        ReferenceKey.Set(detached, "Customer", Guid.NewGuid());
        Assert.Equal("SPO1035", Assert.Throws<SpoObjectSpaceException>(() => space.Load(foreign, o => o.Customer)).Code);
        Assert.Equal("SPO1035", Assert.Throws<SpoObjectSpaceException>(() => space.Load(detached, o => o.Customer)).Code);
        // One bad entity in a list fails the whole call before anything is read.
        var good = space.Query<IncOrder>().First();
        _statements.Clear();
        Assert.Equal("SPO1035", Assert.Throws<SpoObjectSpaceException>(() => space.Load(new[] { good, detached }, o => o.Customer)).Code);
        Assert.Empty(_statements);
        // Not a navigation.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Load(good, o => o.Number));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Load(good, o => o.Customer!.Name));
    }

    [ConformanceFact]
    public void QueryOfACollectionIsAComposableQueryOfTheChildrenAndLoadsNothing()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        _statements.Clear();

        var orders = space.Query(ann, c => c.Orders);
        Assert.Empty(_statements); // building the query ran nothing
        Assert.Equal([1, 2], orders.OrderBy(o => o.Number).Select(o => o.Number).ToList());
        Assert.Equal([2], orders.Where(o => o.Number > 1).Select(o => o.Number).ToList());
        Assert.Equal([2, 1], orders.OrderByDescending(o => o.Number).Take(5).Select(o => o.Number).ToList());
        Assert.Equal([2], orders.OrderBy(o => o.Number).Skip(1).Take(1).Select(o => o.Number).ToList());
        Assert.Equal(2, orders.Count());
        Assert.True(orders.Any(o => o.Number == 2));
        Assert.False(ann.Orders.IsLoaded); // nothing was loaded into the collection
    }

    [ConformanceFact]
    public async Task QueryOfACollectionRunsAsyncAndSeesOtherParentsChildrenNever()
    {
        Seed();
        using var space = Open();
        var bob = space.Query<IncCustomer>().Single(c => c.Name == "Bob");
        var cy = space.Query<IncCustomer>().Single(c => c.Name == "Cy");
        var list = await space.Query(bob, c => c.Orders).ToListAsync(CancellationToken.None);
        Assert.Equal([3], list.Select(o => o.Number));
        Assert.Same(space.Query<IncOrder>().Single(o => o.Number == 3), list[0]); // tracked like any query result
        Assert.Empty(await space.Query(cy, c => c.Orders).ToListAsync(CancellationToken.None));
        Assert.Equal(3, (await space.Query(bob, c => c.Orders).FirstAsync(CancellationToken.None)).Number);
        // The plain-entity principal works the same way.
        var north = space.Query<IncRegion>().Single();
        Assert.Equal(["Ann"], space.Query(north, r => r.Customers).Select(c => c.Name).ToList());
    }

    [ConformanceFact]
    public void QueryOfACollectionHidesSoftDeletedChildrenLikeACollectionLoadAndMayIncludeThem()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        Assert.Equal([1, 2], space.Query(ann, c => c.Orders).Select(o => o.Number).ToList().Order());
        Assert.Equal([1, 2, 4], space.Query(ann, c => c.Orders).IncludeDeleted().Select(o => o.Number).ToList().Order());
    }

    [ConformanceFact]
    public void QueryOfACollectionRejectsWhatIsNotACollection()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().First();
        // The parameter type takes a SpoCollection<T> only, so a list or a reference does not compile; what is left to refuse at run
        // time is a collection that is not a property of the lambda's own parameter.
        var other = space.Query<IncCustomer>().OrderBy(c => c.Name).First(c => c.Id != ann.Id);
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<IncCustomer, IncOrder>(ann, c => other.Orders));
        Assert.Throws<ArgumentNullException>(() => space.Query<IncCustomer, IncOrder>(null!, c => c.Orders));
    }
}
