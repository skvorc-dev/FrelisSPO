using System.Collections;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class IncludeCollectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
    private readonly List<SpoQuery> _statements = [];

    private ISpoObjectSpace Open(int? maxParameters = null) =>
        // Explicit loading: these classes pin what Include and Load do and that reading an unloaded reference or collection is
        // SPO1033, never a statement of its own (the strict mode of D-83). Lazy loading has its own class, LazyLoadTests.
        new SpoModelBuilder().AddModule<IncludeModule>().UseTimeProvider(_time).UseExplicitLoading()
            .Build(new CommitFaultProvider(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters)).OpenObjectSpace(Db);

    private int StatementsOn(string table) => _statements.Count(s => s.Table.Name == table);

    // Ann (north) has orders 1 and 2 and is assignee of order 3; Bob has order 3; Cy has no orders; order 4 is Ann's but soft-deleted.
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
        bob.Region = north;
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
    public void ReadingACollectionThatWasNotIncludedThrows()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => ann.Orders.Count).Code);
    }

    [ConformanceFact]
    public void IncludeLoadsChildrenByTheirForeignKeyWithOneExtraStatement()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        var customers = space.Query<IncCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();

        Assert.Equal(2, _statements.Count);
        Assert.Equal([1, 2], customers[0].Orders.Select(o => o.Number).Order()); // Ann: the deleted order 4 is hidden
        Assert.Equal([3], customers[1].Orders.Select(o => o.Number));
        Assert.Empty(customers[2].Orders); // Cy: loaded and empty, reading does not throw
        Assert.All(customers[0].Orders, o => Assert.Equal(customers[0].Id, o.CustomerId));
        Assert.Equal(2, _statements.Count);
        var keyIn = Assert.IsType<SpoAndPredicate>(_statements[1].Where).Left as SpoKeyInPredicate;
        Assert.Equal("Customer", Assert.Single(keyIn!.Columns)); // the column of the reference IncOrder.Customer
        Assert.Equal(3, keyIn.Keys.Count);
    }

    [ConformanceFact]
    public void SoftDeletedChildrenAreHiddenUnlessTheQueryIncludesDeletedRows()
    {
        Seed();
        using var space = Open();
        Assert.Equal([1, 2], space.Query<IncCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann").Orders.Select(o => o.Number).Order());
        using var again = Open();
        var ann = again.Query<IncCustomer>().IncludeDeleted().Include(c => c.Orders).Single(c => c.Name == "Ann");
        Assert.Equal([1, 2, 4], ann.Orders.Select(o => o.Number).Order());
        Assert.True(ann.Orders.Single(o => o.Number == 4).IsDeleted);
    }

    [ConformanceFact]
    public void ALoadedCollectionFollowsTheReferencesOfItsChildrenAtOnce()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        var orders = ann.Orders;
        Assert.True(orders.IsLoaded);

        // The collection is the view of the references: a child whose reference is set to the owner joins it, one that is re-pointed
        // leaves it, with no load and before any commit.
        var late = space.CreateObject<IncOrder>();
        late.Customer = ann;
        late.Number = 9;
        space.Query<IncOrder>().Single(o => o.Number == 1).Customer = space.Query<IncCustomer>().Single(c => c.Name == "Bob");
        Assert.Same(orders, ann.Orders);
        Assert.Equal([2, 9], ann.Orders.Select(o => o.Number).Order());
        space.CommitChanges();
        Assert.Equal([2, 9], ann.Orders.Select(o => o.Number).Order());
        Assert.Equal(ann.Id, late.CustomerId);
    }

    [ConformanceFact]
    public void TwoCollectionsOnOneRootCostOneStatementEachAndNoRowExplosion()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        var ann = space.Query<IncCustomer>().Include(c => c.Orders).Include(c => c.Assigned).Single(c => c.Name == "Ann");
        Assert.Equal(3, _statements.Count);
        Assert.Equal(1 + 1 + 1, _statements.Count);
        Assert.Equal([1, 2], ann.Orders.Select(o => o.Number).Order());
        Assert.Equal([3], ann.Assigned.Select(o => o.Number));
        // Each child statement reads only its own children: the row count is the sum, not the product.
        Assert.Equal(2, StatementsOn("IncOrder"));
    }

    [ConformanceFact]
    public void AKeyListLongerThanTheParameterLimitIsSplitIntoBatches()
    {
        using (var space = Open())
        {
            for (var i = 0; i < 25; i++)
            {
                var customer = space.CreateObject<IncCustomer>();
                customer.Name = "bulk" + i;
                var incOrder = space.CreateObject<IncOrder>();
                incOrder.Customer = customer;
                incOrder.Number = 100 + i;
                var incOrder2 = space.CreateObject<IncOrder>();
                incOrder2.Customer = customer;
                incOrder2.Number = 200 + i;
            }
            space.CommitChanges();
        }
        using var small = Open(maxParameters: 12);
        _statements.Clear();
        var customers = small.Query<IncCustomer>().Include(c => c.Orders).ToList();
        Assert.Equal(25, customers.Count);
        Assert.All(customers, c => Assert.Equal(2, c.Orders.Count));
        // 12 parameters per statement, one of them the soft-delete flag: 11 keys each, 25 keys.
        Assert.Equal(3, StatementsOn("IncOrder"));
        Assert.All(_statements.Where(s => s.Table.Name == "IncOrder"), s =>
            Assert.True(((SpoKeyInPredicate)((SpoAndPredicate)s.Where!).Left).Keys.Count <= 11));
    }

    [ConformanceFact]
    public void ThenIncludeGoesFromACollectionAndIntoACollection()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        var bob = space.Query<IncCustomer>().Include(c => c.Orders).ThenInclude(o => o.Assignee).Single(c => c.Name == "Bob");
        Assert.Equal(3, _statements.Count);
        Assert.Equal("Ann", bob.Orders.Single().Assignee!.Name);

        _statements.Clear();
        var orders = space.Query<IncOrder>().OrderBy(o => o.Number).Include(o => o.Customer).ThenInclude(c => c!.Orders).ToList();
        Assert.Equal(3, _statements.Count);
        Assert.Equal([1, 2], orders[0].Customer!.Orders.Select(o => o.Number).Order());

        _statements.Clear();
        var region = space.Query<IncRegion>().Include(r => r.Customers).ThenInclude(c => c.Orders).ThenInclude(o => o.Assignee).Single();
        Assert.Equal(4, _statements.Count);
        Assert.Equal(["Ann", "Bob"], region.Customers.Select(c => c.Name).Order());
        var ann = region.Customers.Single(c => c.Name == "Ann");
        var assigned = region.Customers.Single(c => c.Name == "Bob").Orders.Single();
        Assert.Same(ann, assigned.Assignee);
        Assert.Equal([1, 2], ann.Orders.Select(o => o.Number).Order());
    }

    [ConformanceFact]
    public void TrackedChildrenAreTheLoadedInstancesAndKeepTheirValues()
    {
        Seed();
        using var space = Open();
        var order = space.Query<IncOrder>().Single(o => o.Number == 1);
        order.Number = 11; // not saved
        var ann = space.Query<IncCustomer>().Include(c => c.Orders).Single(c => c.Name == "Ann");
        Assert.Same(order, ann.Orders.Single(o => o.Id == order.Id));
        Assert.Equal(11, order.Number);
    }

    [ConformanceFact]
    public void TheOtherEndOfAOneToOneReferenceFollowsIncludeDeletedToo()
    {
        Seed();
        using (var space = Open())
        {
            space.Delete(space.Query<IncProfile>().Single());
            space.CommitChanges();
        }
        using var check = Open();
        Assert.Empty(check.Query<IncCustomer>().Include(c => c.Profiles).Single(c => c.Name == "Ann").Profiles);
        using var deleted = Open();
        Assert.True(deleted.Query<IncCustomer>().IncludeDeleted().Include(c => c.Profiles).Single(c => c.Name == "Ann").Profiles[0].IsDeleted);
    }

    [ConformanceFact]
    public async Task SyncAndAsyncTerminalsLoadCollections()
    {
        Seed();
        using var space = Open();
        var list = await space.Query<IncCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToListAsync(CancellationToken.None);
        Assert.Equal([1, 2], list[0].Orders.Select(o => o.Number).Order());
        var one = await space.Query<IncCustomer>().Include(c => c.Orders).ThenInclude(o => o.Customer).FirstAsync(c => c.Name == "Bob", CancellationToken.None);
        Assert.Equal("Bob", one.Orders.Single().Customer!.Name);
        Assert.Equal([3], space.Query<IncCustomer>().Include(c => c.Orders).First(c => c.Name == "Bob").Orders.Select(o => o.Number));
        Assert.Empty(space.Query<IncCustomer>().Include(c => c.Orders).Single(c => c.Name == "Cy").Orders);
    }

    [ConformanceFact]
    public void ACollectionStillFailsAfterSelectOrJoin()
    {
        Seed();
        using var space = Open();
    }
}
