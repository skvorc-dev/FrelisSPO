using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e61")]
public partial class JoinCustomer : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public string? Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e62")]
public partial class JoinOrder : SPOBaseObject
{
    [SpoField(1)] public Guid CustomerId { get => field; set => SetPropertyValue(nameof(CustomerId), ref field, value); }
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3)] public Guid? ShipperKey { get => field; set => SetPropertyValue(nameof(ShipperKey), ref field, value); }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e63")]
public partial class JoinShipper : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Carrier { get => field; set => SetPropertyValue(nameof(Carrier), ref field, value); } = "";
}

public sealed class JoinModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [JoinCustomer.SpoMetadata, JoinOrder.SpoMetadata, JoinShipper.SpoMetadata];
}

public sealed record OrderLine(int Number, string CustomerName);

public sealed record ShippedOrder(int Number, string Carrier);

public sealed class OrderCard
{
    public int Number { get; set; }
    public string? Region { get; set; }
}

public abstract class JoinTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<JoinModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    // The rows as plain objects as well, so every expectation runs the same LINQ over memory.
    private sealed record Data(List<JoinCustomer> Customers, List<JoinOrder> Orders, List<JoinShipper> Shippers);

    private (ISpoObjectSpace Space, Data Data) Seed()
    {
        var space = Open();
        JoinCustomer Customer(string name, string? region)
        {
            var customer = space.CreateObject<JoinCustomer>();
            customer.Name = name;
            customer.Region = region;
            return customer;
        }

        JoinShipper Shipper(string carrier)
        {
            var shipper = space.CreateObject<JoinShipper>();
            shipper.Carrier = carrier;
            return shipper;
        }

        JoinOrder Order(Guid customerId, int number, Guid? shipperKey)
        {
            var order = space.CreateObject<JoinOrder>();
            order.CustomerId = customerId;
            order.Number = number;
            order.ShipperKey = shipperKey;
            return order;
        }

        var ann = Customer("Ann", "north");
        var bob = Customer("Bob'; DROP TABLE x; --", "south");
        var cy = Customer("Cy", "north");
        var gone = Customer("Gone", null);
        var ups = Shipper("ups");
        var dhl = Shipper("dhl");
        var orders = new[]
        {
            Order(ann.Id, 1, ups.Id),
            Order(ann.Id, 2, null),
            Order(bob.Id, 3, dhl.Id),
            Order(cy.Id, 4, ups.Id),
            Order(gone.Id, 5, dhl.Id),
            Order(Guid.NewGuid(), 6, null), // no such customer
        };
        space.CommitChanges();
        space.Delete(gone);
        space.CommitChanges();
        gone.OwnIsDeleted = true;
        return (space, new([ann, bob, cy, gone], [.. orders], [ups, dhl]));
    }

    [ConformanceFact]
    public void JoinMatchesLinqToObjects()
    {
        var (space, data) = Seed();
        using var scope = space;
        var actual = space.Query<JoinOrder>().Where(o => o.Number > 1)
            .Join(space.Query<JoinCustomer>().Where(c => c.Region == "north" || c.Region == "south"),
                o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name)).ToList();
        var expected = data.Orders.Where(o => o.Number > 1)
            .Join(data.Customers.Where(c => !c.IsDeleted && (c.Region == "north" || c.Region == "south")),
                o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name)).ToList();
        Assert.Equal([.. expected.OrderBy(l => l.Number)], [.. actual.OrderBy(l => l.Number)]);
        Assert.Equal([2, 3, 4], actual.Select(l => l.Number).Order());
    }

    [ConformanceFact]
    public void BothSidesKeepTheirSoftDeleteFilterUnlessIncluded()
    {
        var (space, _) = Seed();
        using var scope = space;
        // Order 5 belongs to the soft-deleted customer.
        Assert.DoesNotContain(5, space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Contains(5, space.Query<JoinOrder>()
            .Join(space.Query<JoinCustomer>().IncludeDeleted(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());

        // A deleted order is hidden as well.
        var order = space.Query<JoinOrder>().Single(o => o.Number == 1);
        space.Delete(order);
        space.CommitChanges();
        var numbers = space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList();
        Assert.Equal([2, 3, 4], numbers.Order());
        Assert.Contains(1, space.Query<JoinOrder>().IncludeDeleted()
            .Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
    }

    [ConformanceFact]
    public void ANullKeyNeverMatchesAndANullableKeyJoinsToALiteEntity()
    {
        var (space, data) = Seed();
        using var scope = space;
        var actual = space.Query<JoinOrder>()
            .Join(space.Query<JoinShipper>(), o => o.ShipperKey, s => (Guid?)s.Id, (o, s) => new ShippedOrder(o.Number, s.Carrier)).ToList();
        var expected = data.Orders
            .Join(data.Shippers, o => o.ShipperKey, s => (Guid?)s.Id, (o, s) => new ShippedOrder(o.Number, s.Carrier)).ToList();
        Assert.Equal(expected.OrderBy(l => l.Number), actual.OrderBy(l => l.Number));
        Assert.Equal([1, 3, 4, 5], actual.Select(l => l.Number).Order());
    }

    [ConformanceFact]
    public void ASelfJoinWorksOnTwoAliases()
    {
        var (space, data) = Seed();
        using var scope = space;
        var actual = space.Query<JoinCustomer>().Join(space.Query<JoinCustomer>(), a => a.Region, b => b.Region, (a, b) => new { A = a.Name, B = b.Name }).ToList();
        var live = data.Customers.Where(c => !c.IsDeleted).ToList();
        var expected = live.Join(live, a => a.Region, b => b.Region, (a, b) => new { A = a.Name, B = b.Name }).ToList();
        Assert.Equal(expected.OrderBy(x => x.A, StringComparer.Ordinal).ThenBy(x => x.B, StringComparer.Ordinal),
            actual.OrderBy(x => x.A, StringComparer.Ordinal).ThenBy(x => x.B, StringComparer.Ordinal));
    }

    [ConformanceFact]
    public void TheResultSelectorMayBeAnInitializerOrAnAnonymousTypeAndUseOneSideOnly()
    {
        var (space, _) = Seed();
        using var scope = space;
        var cards = space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id,
            (o, c) => new OrderCard { Number = o.Number, Region = c.Region }).ToList();
        Assert.Equal([1, 2, 3, 4], cards.Select(c => c.Number).Order());
        Assert.Equal("south", cards.Single(c => c.Number == 3).Region);

        var anonymous = space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new { c.Name }).ToList();
        Assert.Equal(4, anonymous.Count);
        Assert.Equal(["Ann", "Ann", "Bob'; DROP TABLE x; --", "Cy"], anonymous.Select(a => a.Name).Order(StringComparer.Ordinal));
    }

    [ConformanceFact]
    public async Task TheAsyncTerminalRunsTheSameJoin()
    {
        var (space, _) = Seed();
        using var scope = space;
        var lines = await space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id,
            (o, c) => new OrderLine(o.Number, c.Name)).ToListAsync(CancellationToken.None);
        Assert.Equal([1, 2, 3, 4], lines.Select(l => l.Number).Order());
    }

    [ConformanceFact]
    public void JoinResultsAreNotTrackedAndWriteNothing()
    {
        var (space, _) = Seed();
        using var scope = space;
        var order = space.Query<JoinOrder>().Single(o => o.Number == 2);
        var version = order.Version;
        _ = space.Query<JoinOrder>().Join(space.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name)).ToList();
        space.CommitChanges();
        Assert.Equal(version, order.Version);
    }

    [ConformanceFact]
    public void HostileValuesInBothFiltersStayData()
    {
        var (space, _) = Seed();
        using var scope = space;
        foreach (var hostile in new[] { "x' OR '1'='1", "'; DROP TABLE JoinCustomer; --", "Bob'; DROP TABLE x; --", "%", "a\" OR 1=1 /*" })
        {
            var lines = space.Query<JoinOrder>().Join(space.Query<JoinCustomer>().Where(c => c.Name == hostile),
                o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name)).ToList();
            Assert.Equal(hostile == "Bob'; DROP TABLE x; --" ? [new OrderLine(3, hostile)] : [], lines);
        }
        Assert.Equal(3, space.Query<JoinCustomer>().Count());
    }

    [ConformanceFact]
    public void EveryOtherShapeIsNotSupported()
    {
        var (space, _) = Seed();
        using var scope = space;
        var orders = space.Query<JoinOrder>();
        var customers = space.Query<JoinCustomer>();
        var joined = orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => new OrderLine(o.Number, c.Name));

        // After the join: ordering, paging, filtering, more operators and every terminal but the list.
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.OrderBy(l => l.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.Take(1).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.Where(l => l.Number > 1).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.Count());
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.First());
        Assert.Throws<SpoQueryNotSupportedException>(() => joined.Any());
        // Before the join: ordering, paging and a projection on either side.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.OrderBy(o => o.Number)
            .Join(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Take(2).Join(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers.Skip(1), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers.OrderBy(c => c.Name), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers.Select(c => c.Id), o => o.CustomerId, c => c, (o, c) => o.Number).ToList());
        // Keys that are not plain columns, a different kind of key, the comparer overload.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => o.Number + 1, c => c.Name.Length, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => (long)o.Number, c => (long)c.Name.Length, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number, EqualityComparer<Guid>.Default).ToList());
        // A result selector that is not just columns, or hands back an entity.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number + 1).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => c.Name.ToUpper()).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => c).ToList());
    }

    [ConformanceFact]
    public void ASecondSideThatIsNotAQueryOfThisObjectSpaceIsNeverJoinedInMemory()
    {
        var (space, data) = Seed();
        using var scope = space;
        using var other = Open();
        var orders = space.Query<JoinOrder>();
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(data.Customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(data.Customers.AsQueryable(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Join(other.Query<JoinCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
    }
}
