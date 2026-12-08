using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a3f4c12-5d9e-4f70-8b82-8d4e5f6a7b01")]
public partial class LgRegion : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("LgCustomer-Region")] public partial SpoCollection<LgCustomer> Customers { get; }
}

[SpoEntity("7a3f4c12-5d9e-4f70-8b82-8d4e5f6a7b02")]
public partial class LgProduct : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("LgOrder-Product")] public partial SpoCollection<LgOrder> Orders { get; }
}

[SpoEntity("7a3f4c12-5d9e-4f70-8b82-8d4e5f6a7b03")]
public partial class LgCustomer : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("LgCustomer-Region")] public partial LgRegion? Region { get; set; }

    [SpoAssociation("LgOrder-Customer")] public partial SpoCollection<LgOrder> Orders { get; }
}

[SpoEntity("7a3f4c12-5d9e-4f70-8b82-8d4e5f6a7b04")]
public partial class LgOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("LgOrder-Customer")] public partial LgCustomer Customer { get; set; }

    [SpoField(3), SpoAssociation("LgOrder-Product")] public partial LgProduct? Product { get; set; }
}

public sealed class LoadGroupModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LgRegion.SpoMetadata, LgProduct.SpoMetadata, LgCustomer.SpoMetadata, LgOrder.SpoMetadata];
}

/// <summary>
/// Load groups (D-83, card P1.F5c.4b): the objects one load returned form a group. The first read of an unloaded reference or
/// collection loads it for its owner; the read of the same property of a second object of the group loads it for every object of
/// the group that still lacks it, in one keyed query. So a loop over a list runs two keyed queries, not one per object.
/// </summary>
public abstract class LoadGroupTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Owners = 50;
    private readonly RecordingTrace _trace = new();
    private readonly List<SpoQuery> _statements = [];

    // The provider itself, with a trace: what really goes to the database, on the typed row path.
    private SpoModel Traced(bool explicitLoading = false)
    {
        var builder = new SpoModelBuilder().AddModule<LoadGroupModule>().UseTrace(_trace);
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        return builder.Build(NewProvider());
    }

    // Through the statement log (boxed rows); maxParameters lowers the provider's limit so that a key list is split.
    private SpoModel Logged(int? maxParameters = null) =>
        new SpoModelBuilder().AddModule<LoadGroupModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters));

    // The keyed queries that read rows of the entity so far.
    private int Loads(string entity) => _trace.Entries.Count(e =>
        e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Load
        && e.Command.Entity is { } name && (name == entity || name.EndsWith("." + entity, StringComparison.Ordinal)));

    // The number of keys of each keyed query on the table so far.
    private int[] KeyCounts(string table) =>
        [.. _statements.Where(s => s.Table.Name == table).Select(s => (s.Where is SpoAndPredicate and ? and.Left : s.Where) is SpoKeyInPredicate keys ? keys.Keys.Count : -1)];

    // Customers 0 … 49 in five regions; customer n has the orders 10n + 1 and 10n + 2, each with one of ten products. Customer 7 has
    // a soft-deleted third order.
    private void Seed()
    {
        using var space = Open(Traced());
        var regions = Enumerable.Range(1, 5).Select(i =>
        {
            var region = space.CreateObject<LgRegion>(i);
            region.Name = "region " + i;
            return region;
        }).ToList();
        var products = Enumerable.Range(1, 10).Select(i =>
        {
            var product = space.CreateObject<LgProduct>(i);
            product.Name = "product " + i;
            return product;
        }).ToList();
        LgOrder? hidden = null;
        for (var n = 0; n < Owners; n++)
        {
            var customer = space.CreateObject<LgCustomer>();
            (customer.Number, customer.Region) = (n, regions[n % 5]);
            for (var k = 1; k <= (n == 7 ? 3 : 2); k++)
            {
                var order = space.CreateObject<LgOrder>();
                (order.Number, order.Customer, order.Product) = (n * 10 + k, customer, products[(n + k) % 10]);
                if (k == 3)
                    hidden = order;
            }
        }
        space.CommitChanges();
        space.Delete(hidden!);
        space.CommitChanges();
        _trace.Clear();
    }

    private static List<LgCustomer> Customers(ISpoObjectSpace space) => [.. space.Query<LgCustomer>().OrderBy(c => c.Number)];

    private static int[] Numbers(IEnumerable<LgOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    private static int[] OneOneThenNone(int count) => [1, 1, .. Enumerable.Repeat(0, count - 2)];

    // ---- A loop over a list: two keyed queries ----

    [ConformanceFact]
    public void ALoopOverTheCollectionsOfAQueriedListRunsTwoKeyedQueries()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        _trace.Clear();

        var perOwner = new List<int>();
        foreach (var customer in customers)
        {
            var before = Loads("LgOrder");
            Assert.Equal(2, customer.Orders.Count); // the soft-deleted order of customer 7 stays hidden in the batched load too
            perOwner.Add(Loads("LgOrder") - before);
        }

        // The first owner alone, the second with all the others, then nothing.
        Assert.Equal(OneOneThenNone(Owners), perOwner);
        Assert.All(customers, c => Assert.Equal([c.Number * 10 + 1, c.Number * 10 + 2], Numbers(c.Orders)));
        Assert.All(customers, c => Assert.All(c.Orders, o => Assert.Same(c, o.Customer))); // both ends, with no further statement
        Assert.Equal(2, Loads("LgOrder"));
    }

    [ConformanceFact]
    public void ALoopOverTheReferencesOfAQueriedListRunsTwoKeyedQueries()
    {
        Seed();
        using var space = Open(Traced());
        var orders = space.Query<LgOrder>().OrderBy(o => o.Number).ToList();
        _trace.Clear();

        var perOwner = new List<int>();
        foreach (var order in orders)
        {
            var before = Loads("LgCustomer");
            Assert.Equal(order.Number / 10, order.Customer.Number);
            perOwner.Add(Loads("LgCustomer") - before);
        }

        Assert.Equal(OneOneThenNone(2 * Owners), perOwner);
        Assert.Equal(Owners, orders.Select(o => o.Customer).Distinct().Count()); // one instance per customer
    }

    [ConformanceFact]
    public void EveryPropertyOfAGroupBatchesOnItsOwn()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        _trace.Clear();

        foreach (var customer in customers)
            Assert.Equal(2, customer.Orders.Count);
        foreach (var customer in customers)
            Assert.Equal("region " + (customer.Number % 5 + 1), customer.Region!.Name);

        Assert.Equal(2, Loads("LgOrder"));
        Assert.Equal(2, Loads("LgRegion")); // the list is still there for the second property
    }

    // ---- The loaded objects are a group too ----

    [ConformanceFact]
    public void TheChildrenOfOneKeyedLoadBatchTheirOwnNavigation()
    {
        Seed();
        using var space = Open(Traced());
        var customers = space.Query<LgCustomer>().OrderBy(c => c.Number).Include(c => c.Orders).ToList();
        _trace.Clear();

        foreach (var order in customers.SelectMany(c => c.Orders))
            Assert.StartsWith("product ", order.Product!.Name, StringComparison.Ordinal);

        Assert.Equal(2, Loads("LgProduct")); // all the children came from one keyed load: one list
    }

    [ConformanceFact]
    public void AFullyLazyNestedLoopRunsAFixedNumberOfKeyedQueries()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        _trace.Clear();

        foreach (var customer in customers)
            foreach (var order in customer.Orders)
                Assert.StartsWith("product ", order.Product!.Name, StringComparison.Ordinal);

        Assert.Equal(2, Loads("LgOrder"));
        // The first owner's children are the list of one load and the children of the batched load the list of another: two keyed
        // queries for each list, however many owners there are.
        Assert.Equal(4, Loads("LgProduct"));
    }

    [ConformanceFact]
    public void TheTargetsOfABatchedReferenceLoadBatchTheirOwnNavigation()
    {
        Seed();
        using var space = Open(Traced());
        var orders = space.Query<LgOrder>().OrderBy(o => o.Number).ToList();
        _trace.Clear();

        foreach (var order in orders)
            Assert.StartsWith("region ", order.Customer.Region!.Name, StringComparison.Ordinal);

        Assert.Equal(2, Loads("LgCustomer"));
        // The first customer was loaded alone (one query for its region); the others are one list (two).
        Assert.Equal(3, Loads("LgRegion"));
    }

    // ---- Which group an object belongs to ----

    [ConformanceFact]
    public void AnObjectReturnedAgainByANewerQueryBatchesWithTheNewerList()
    {
        Seed();
        using var space = Open(Traced());
        var all = Customers(space);
        var few = space.Query<LgCustomer>().Where(c => c.Number < 10).OrderBy(c => c.Number).ToList();
        Assert.Same(all[0], few[0]); // the tracked instances
        _trace.Clear();

        Assert.Equal(2, few[0].Orders.Count);
        Assert.Equal(2, few[1].Orders.Count);
        Assert.Equal(2, Loads("LgOrder"));
        Assert.All(few, c => Assert.True(c.Orders.IsLoaded));
        Assert.All(all.Skip(10), c => Assert.False(c.Orders.IsLoaded)); // the older list was not touched

        Assert.Equal(2, all[10].Orders.Count);
        Assert.Equal(2, all[11].Orders.Count);
        Assert.Equal(4, Loads("LgOrder"));
        Assert.All(all, c => Assert.True(c.Orders.IsLoaded));
    }

    [ConformanceFact]
    public void AnObjectFromGetObjectByKeyLoadsAloneAndAHitDoesNotChangeTheGroup()
    {
        Seed();
        var model = Traced();
        List<Guid> ids;
        using (var space = Open(model))
            ids = [.. Customers(space).Select(c => c.Id)];

        using (var space = Open(model))
        {
            var three = ids.Take(3).Select(id => space.GetObjectByKey<LgCustomer>(id)!).ToList();
            _trace.Clear();
            Assert.All(three, c => Assert.Equal(2, c.Orders.Count));
            Assert.Equal(3, Loads("LgOrder")); // each was loaded on its own: a group of one never batches
        }

        using (var space = Open(model))
        {
            var customers = Customers(space);
            Assert.Same(customers[5], space.GetObjectByKey<LgCustomer>(ids[5])); // found in the identity map: no load, no new group
            _trace.Clear();
            Assert.All(customers, c => Assert.Equal(2, c.Orders.Count));
            Assert.Equal(2, Loads("LgOrder"));
        }
    }

    [ConformanceFact]
    public void AnObjectReturnedOnItsOwnByAQueryOrReloadedLoadsAlone()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        var first = space.Query<LgCustomer>().First(c => c.Number == 5);
        var found = space.FindObject<LgCustomer>(c => c.Number == 6)!;
        space.ReloadObject(customers[7]);
        Assert.Same(customers[5], first);
        Assert.Same(customers[6], found);
        _trace.Clear();

        Assert.Equal(2, customers[0].Orders.Count);
        Assert.Equal(2, customers[1].Orders.Count);
        Assert.Equal(2, Loads("LgOrder"));
        // The batched load left out the three that a newer call returned on their own.
        Assert.All(customers, c => Assert.Equal(c.Number is < 5 or > 7, c.Orders.IsLoaded));
        Assert.Equal(2, first.Orders.Count);
        Assert.Equal(2, found.Orders.Count);
        Assert.Equal(2, customers[7].Orders.Count);
        Assert.Equal(5, Loads("LgOrder"));
    }

    // ---- Who is left out; what ends a group ----

    [ConformanceFact]
    public void ABatchedLoadSkipsAnObjectThatIsMarkedForDeleteOrLeftTheObjectSpace()
    {
        Seed();
        using var space = Open(Logged());
        var customers = Customers(space);
        space.Delete(customers[4]);
        space.CommitChanges(); // customer 4 left the ObjectSpace
        space.Delete(customers[3]); // customer 3 is marked for delete
        _statements.Clear();

        Assert.Equal(2, customers[0].Orders.Count);
        Assert.Equal(2, customers[1].Orders.Count);

        Assert.Equal([1, Owners - 3], KeyCounts("LgOrder")); // not for the first owner again, not for 3, not for 4
        Assert.False(customers[3].Orders.IsLoaded);
        Assert.Equal(2, customers[3].Orders.Count); // it still loads when it is read: for itself
        Assert.Equal([1, Owners - 3, 1], KeyCounts("LgOrder"));
    }

    [ConformanceFact]
    public void RollbackDropsEveryGroupAndNoGroupKeepsADroppedObjectAlive()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        var dropped = AddAnOrderAndLoad(space, customers[0]);
        _trace.Clear();

        space.Rollback();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(dropped.IsAlive); // the new order was in the list of the load; nothing holds it after the rollback
        // No list of before the rollback batches any more: every read loads for its owner.
        Assert.Equal(2, customers[1].Orders.Count);
        Assert.Equal(2, customers[2].Orders.Count);
        Assert.Equal(2, customers[3].Orders.Count);
        Assert.Equal(3, Loads("LgOrder"));
        Assert.False(customers[4].Orders.IsLoaded);
    }

    // On its own, and never inlined: the new order must not stay reachable from a local of the test.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAnOrderAndLoad(ISpoObjectSpace space, LgCustomer customer)
    {
        var order = space.CreateObject<LgOrder>();
        (order.Number, order.Customer) = (999, customer);
        Assert.Contains(order, customer.Orders); // this read loads the collection; the new order joins the list of that load
        return new WeakReference(order);
    }

    [ConformanceFact]
    public void RefreshDropsEveryGroup()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        Assert.Equal(2, customers[0].Orders.Count);
        space.Refresh();
        _trace.Clear();

        Assert.Equal(2, customers[1].Orders.Count);
        Assert.Equal(2, customers[2].Orders.Count);
        Assert.Equal(2, Loads("LgOrder"));
        Assert.False(customers[3].Orders.IsLoaded);

        // A new query makes a new list.
        var again = Customers(space);
        _trace.Clear();
        Assert.All(again, c => Assert.Equal(2, c.Orders.Count));
        Assert.Equal(2, Loads("LgOrder"));
    }

    // ---- With the rest of the ObjectSpace ----

    [ConformanceFact]
    public void ABatchedLoadMergesWhatWasAddedToAnUnloadedCollection()
    {
        Seed();
        using var space = Open(Traced());
        var customers = Customers(space);
        var extra = space.CreateObject<LgOrder>();
        extra.Number = 999;
        customers[5].Orders.Add(extra); // not loaded: kept until the load
        _trace.Clear();

        Assert.Equal(2, customers[0].Orders.Count);
        Assert.Equal(2, customers[1].Orders.Count);

        Assert.Equal(2, Loads("LgOrder"));
        Assert.Equal([51, 52, 999], Numbers(customers[5].Orders));
    }

    [ConformanceFact]
    public async Task InStrictModeLoadAsyncOnTheCollectionBatchesFromTheSecondOwner()
    {
        Seed();
        using var space = Open(Traced(explicitLoading: true));
        var customers = Customers(space);
        _trace.Clear();

        foreach (var customer in customers)
            await customer.Orders.LoadAsync();

        Assert.Equal(2, Loads("LgOrder"));
        Assert.All(customers, c => Assert.Equal([c.Number * 10 + 1, c.Number * 10 + 2], Numbers(c.Orders)));
    }

    [ConformanceFact]
    public void ReadsFromOnLoadedBatchOverTheListOfTheirQuery()
    {
        var model = new SpoModelBuilder().AddModule<LazyModule>().UseTrace(_trace).Build(NewProvider());
        LzScript.Reset();
        using (var space = Open(model))
        {
            for (var n = 0; n < 6; n++)
            {
                var customer = space.CreateObject<LzCustomer>();
                customer.Name = "c" + n;
                var order = space.CreateObject<LzOrder>();
                (order.Number, order.Customer) = (n, customer);
            }
            space.CommitChanges();
        }
        LzScript.Reset();
        LzScript.Touch = "OnLoaded";
        _trace.Clear();

        using (var space = Open(model))
        {
            // OnLoaded runs once the rows of the statement are read: every order is in the list by then.
            var orders = space.Query<LzOrder>().OrderBy(o => o.Number).ToList();
            Assert.Equal(6, LzScript.Log.Count);
            Assert.Equal(2, Loads("LzCustomer"));
            Assert.All(orders, o => Assert.Equal("c" + o.Number, o.Customer.Name));
        }
        LzScript.Reset();
    }

    // ---- Many owners ----

    private const int Many = 2500;

    private void SeedMany()
    {
        using var space = Open(Traced());
        for (var n = 0; n < Many; n++)
        {
            var customer = space.CreateObject<LgCustomer>();
            customer.Number = n;
            if (n % 5 != 0) // every fifth customer has an order
                continue;
            var order = space.CreateObject<LgOrder>();
            (order.Number, order.Customer) = (n, customer);
        }
        space.CommitChanges();
        _trace.Clear();
    }

    [ConformanceFact]
    public void TwoThousandFiveHundredOwnersAreBatchedInChunksAndNothingIsLost()
    {
        SeedMany();
        using var space = Open(Logged(maxParameters: 999));
        var customers = Customers(space);
        _statements.Clear();

        Assert.All(customers, c => Assert.Equal(c.Number % 5 == 0 ? [c.Number] : [], Numbers(c.Orders)));

        // The first owner alone; then the 2 499 others, 998 keys per statement beside the soft-delete flag. A middle-tier server's load binds its
        // row budget too, counted as an offset and a row count (card P1.F26.23): 996 keys there.
        var perStatement = _statements.Any(s => s.Table.Name == "LgOrder" && s.Take is not null) ? 996 : 998;
        Assert.Equal([1, perStatement, perStatement, Many - 1 - 2 * perStatement], KeyCounts("LgOrder"));
    }

    [ConformanceFact]
    public void TwoThousandFiveHundredOwnersAreCompleteOnTheProviderItself()
    {
        SeedMany();
        using var space = Open(Traced());
        var customers = Customers(space);
        _trace.Clear();

        Assert.All(customers, c => Assert.Equal(c.Number % 5 == 0 ? [c.Number] : [], Numbers(c.Orders)));

        var perStatement = NewProvider().MaxParameters - 1;
        Assert.Equal(1 + (Db.KeyListsAreArrays ? 1 : (Many - 1 + perStatement - 1) / perStatement), Loads("LgOrder"));
    }
}
