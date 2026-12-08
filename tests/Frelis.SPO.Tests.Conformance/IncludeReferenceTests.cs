using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e71")]
public partial class IncRegion : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("IncCustomer-Region")] public partial SpoCollection<IncCustomer> Customers { get; }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e72")]
public partial class IncCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("IncCustomer-Region")] public partial IncRegion? Region { get; set; }

    [SpoKeyOf(nameof(Region))] public partial Guid? RegionId { get; }

    // The other end of the one-to-one reference IncProfile.Customer: a collection that holds at most one profile.
    [SpoAssociation("IncProfile-Customer")] public partial SpoCollection<IncProfile> Profiles { get; }

    [SpoAssociation("IncOrder-Customer")] public partial SpoCollection<IncOrder> Orders { get; }

    [SpoAssociation("IncOrder-Assignee")] public partial SpoCollection<IncOrder> Assigned { get; }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e73")]
public partial class IncProfile : SPOBaseObject
{
    [SpoField(2)] public string Bio { get => field; set => SetPropertyValue(nameof(Bio), ref field, value); } = "";

    [SpoField(1), SpoAssociation("IncProfile-Customer", Unique = true)] public partial IncCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }
}

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e74")]
public partial class IncOrder : SPOBaseObject
{
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(1), SpoAssociation("IncOrder-Customer")] public partial IncCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    [SpoField(2), SpoAssociation("IncOrder-Assignee")] public partial IncCustomer? Assignee { get; set; }

    [SpoKeyOf(nameof(Assignee))] public partial Guid? AssigneeId { get; }
}

public sealed class IncludeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [IncRegion.SpoMetadata, IncCustomer.SpoMetadata, IncProfile.SpoMetadata, IncOrder.SpoMetadata];
}

public abstract class IncludeReferenceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
    private readonly List<SpoQuery> _statements = [];

    private ISpoObjectSpace Open(int? maxParameters = null) =>
        // Explicit loading: these classes pin what Include and Load do and that reading an unloaded reference or collection is
        // SPO1033, never a statement of its own (the strict mode of D-83). Lazy loading has its own class, LazyLoadTests.
        new SpoModelBuilder().AddModule<IncludeModule>().UseTimeProvider(_time).UseExplicitLoading()
            .Build(new CommitFaultProvider(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters)).OpenObjectSpace(Db);

    private IEnumerable<SpoQuery> StatementsOn(string table) => _statements.Where(s => s.Table.Name == table);

    private sealed record Seeded(Guid Ann, Guid Bob, Guid Cy, Guid North, int Orders);

    // Ann (region north, profile) has orders 1 and 2; Bob (no region, no profile) order 3 assigned to Ann; Cy order 4.
    private Seeded Seed()
    {
        using var space = Open();
        var north = space.CreateObject<IncRegion>();
        north.Name = "north";
        var ann = space.CreateObject<IncCustomer>();
        ann.Name = "Ann";
        ann.Region = north;
        var bob = space.CreateObject<IncCustomer>();
        bob.Name = "Bob";
        var cy = space.CreateObject<IncCustomer>();
        cy.Name = "Cy";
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
        incOrder4.Customer = cy;
        incOrder4.Number = 4;
        space.CommitChanges();
        return new(ann.Id, bob.Id, cy.Id, north.Id, 4);
    }

    [ConformanceFact]
    public void ReadingAReferenceThatWasNotIncludedThrows()
    {
        Seed();
        using var space = Open();
        var order = space.Query<IncOrder>().First(o => o.Number == 1);
        var ex = Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer);
        Assert.Equal("SPO1033", ex.Code);
    }

    [ConformanceFact]
    public void IncludeLoadsAReferenceWithOneExtraStatement()
    {
        var data = Seed();
        using var space = Open();
        _statements.Clear();
        var orders = space.Query<IncOrder>().OrderBy(o => o.Number).Include(o => o.Customer).ToList();

        Assert.Equal(2, _statements.Count);
        Assert.Equal(["Ann", "Ann", "Bob", "Cy"], orders.Select(o => o.Customer!.Name));
        Assert.Same(orders[0].Customer, orders[1].Customer);
        Assert.Equal(data.Ann, orders[0].CustomerId);
        Assert.Equal(2, _statements.Count); // reading the navigations ran nothing
    }

    [ConformanceFact]
    public void TheKeyListHoldsEachParentKeyOnce()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        _ = space.Query<IncOrder>().Include(o => o.Customer).ToList();
        var keyIn = Assert.IsType<SpoKeyInPredicate>(StatementsOn("IncCustomer").Single().Where);
        Assert.Equal(3, keyIn.Keys.Count);
    }

    [ConformanceFact]
    public void ThenIncludeAddsOneStatementPerLevelAndReachesALiteEntity()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        var orders = space.Query<IncOrder>().OrderBy(o => o.Number).Include(o => o.Customer).ThenInclude(c => c!.Region).ToList();

        Assert.Equal(3, _statements.Count);
        Assert.Equal("north", orders[0].Customer!.Region!.Name);
        Assert.Null(orders[2].Customer!.Region); // Bob has no region: loaded as null
        Assert.Null(orders[3].Customer!.Region);
    }

    [ConformanceFact]
    public void SeveralPathsCostOneStatementEachAndASharedPrefixLoadsOnce()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        _ = space.Query<IncOrder>().Include(o => o.Customer).Include(o => o.Assignee).ToList();
        Assert.Equal(3, _statements.Count);

        _statements.Clear();
        var orders = space.Query<IncOrder>().Include(o => o.Customer).ThenInclude(c => c!.Region)
            .Include(o => o.Customer).ThenInclude(c => c!.Profiles).ToList();
        Assert.Equal(4, _statements.Count); // orders, customers, regions, profiles
        Assert.Equal("hello", orders.First(o => o.Number == 1).Customer!.Profiles[0].Bio);
    }

    [ConformanceFact]
    public void ANullForeignKeyLoadsAsNullAndNeedsNoStatement()
    {
        Seed();
        using var space = Open();
        _statements.Clear();
        var orders = space.Query<IncOrder>().OrderBy(o => o.Number).Include(o => o.Assignee).ToList();
        Assert.Equal([null, null, "Ann", null], orders.Select(o => o.Assignee?.Name)); // reading does not throw

        _statements.Clear();
        _ = space.Query<IncOrder>().Where(o => o.Number != 3).Include(o => o.Assignee).ToList();
        Assert.Single(_statements); // no foreign key to look up: only the root statement
    }

    [ConformanceFact]
    public void ASoftDeletedTargetIsLoaded()
    {
        var data = Seed();
        using (var space = Open())
        {
            var cy = space.Query<IncCustomer>().Single(c => c.Name == "Cy");
            space.Delete(cy);
            space.CommitChanges();
        }
        using var check = Open();
        var order = check.Query<IncOrder>().Single(o => o.Number == 4);
        Assert.Null(check.Query<IncCustomer>().SingleOrDefault(c => c.Name == "Cy"));
        var included = check.Query<IncOrder>().Include(o => o.Customer).Single(o => o.Number == 4);
        Assert.True(included.Customer!.IsDeleted);
        Assert.Equal(data.Cy, included.CustomerId);
        Assert.Same(order, included);
    }

    [ConformanceFact]
    public void ATrackedTargetKeepsItsInMemoryValues()
    {
        Seed();
        using var space = Open();
        var ann = space.Query<IncCustomer>().Single(c => c.Name == "Ann");
        ann.Name = "Annabel"; // not saved
        var orders = space.Query<IncOrder>().Where(o => o.Number <= 2).Include(o => o.Customer).ToList();
        Assert.All(orders, o => Assert.Same(ann, o.Customer));
        Assert.Equal("Annabel", orders[0].Customer!.Name);
    }

    [ConformanceFact]
    public void ATrackedRootKeepsItsInMemoryForeignKey()
    {
        var data = Seed();
        using var space = Open();
        var order = space.Query<IncOrder>().Single(o => o.Number == 1);
        ReferenceKey.Set(order, "Customer", data.Cy); // not saved
        var again = space.Query<IncOrder>().Where(o => o.Number == 1).Include(o => o.Customer).Single();
        Assert.Same(order, again);
        Assert.Equal("Cy", again.Customer!.Name);
    }

    [ConformanceFact]
    public void AKeyListLongerThanTheParameterLimitIsSplitIntoBatches()
    {
        Seed();
        using (var space = Open())
        {
            for (var i = 0; i < 25; i++)
            {
                var customer = space.CreateObject<IncCustomer>();
                customer.Name = "bulk" + i;
                var incOrder = space.CreateObject<IncOrder>();
                incOrder.Customer = customer;
                incOrder.Number = 100 + i;
            }
            space.CommitChanges();
        }
        using var small = Open(maxParameters: 12);
        _statements.Clear();
        var orders = small.Query<IncOrder>().Where(o => o.Number >= 100).Include(o => o.Customer).ToList();
        Assert.Equal(25, orders.Count);
        Assert.All(orders, o => Assert.StartsWith("bulk", o.Customer!.Name));
        Assert.Equal(3, StatementsOn("IncCustomer").Count()); // 25 keys, 12 per statement
        Assert.All(_statements, s => Assert.True(s.Where is not SpoKeyInPredicate k || k.Keys.Count <= 12));
    }

    [ConformanceFact]
    public void TheOtherEndOfAOneToOneReferenceLoadsByTheReferenceAndIsEmptyWhenThereIsNone()
    {
        var data = Seed();
        using var space = Open();
        _statements.Clear();
        var customers = space.Query<IncCustomer>().OrderBy(c => c.Name).Include(c => c.Profiles).ToList();
        Assert.Equal(2, _statements.Count);
        Assert.Equal("hello", Assert.Single(customers[0].Profiles).Bio);
        Assert.Equal(data.Ann, customers[0].Profiles[0].CustomerId);
        Assert.Empty(customers[1].Profiles);
        Assert.Empty(customers[2].Profiles);
    }

    [ConformanceFact]
    public void ASoftDeletedDependentIsNotSeenFromTheOtherEnd()
    {
        Seed();
        using (var space = Open())
        {
            space.Delete(space.Query<IncProfile>().Single());
            space.CommitChanges();
        }
        using var check = Open();
        Assert.Empty(check.Query<IncCustomer>().Include(c => c.Profiles).Single(c => c.Name == "Ann").Profiles);
    }

    [ConformanceFact]
    public void SingleResultTerminalsLoadTheirIncludes()
    {
        Seed();
        using var space = Open();
        Assert.Equal("Bob", space.Query<IncOrder>().Include(o => o.Customer).First(o => o.Number == 3).Customer!.Name);
        Assert.Equal("Ann", space.Query<IncOrder>().Include(o => o.Assignee).Single(o => o.Number == 3).Assignee!.Name);
        Assert.Null(space.Query<IncOrder>().Include(o => o.Customer).FirstOrDefault(o => o.Number == 99));
        Assert.Equal(4, space.Query<IncOrder>().Include(o => o.Customer).Count());
    }

    [ConformanceFact]
    public async Task AsyncTerminalsLoadTheirIncludes()
    {
        Seed();
        using var space = Open();
        var orders = await space.Query<IncOrder>().OrderBy(o => o.Number).Include(o => o.Customer).ThenInclude(c => c!.Region).ToListAsync(CancellationToken.None);
        Assert.Equal("north", orders[0].Customer!.Region!.Name);
        var one = await space.Query<IncOrder>().Include(o => o.Customer).FirstAsync(o => o.Number == 4, CancellationToken.None);
        Assert.Equal("Cy", one.Customer!.Name);
        var inverse = await space.Query<IncCustomer>().Include(c => c.Profiles).SingleAsync(c => c.Name == "Ann", CancellationToken.None);
        Assert.Equal("hello", inverse.Profiles[0].Bio);
    }

    [ConformanceFact]
    public void EveryOtherShapeIsNotSupported()
    {
        Seed();
        using var space = Open();
        var orders = space.Query<IncOrder>();
        // A property that is not a navigation, a nested non-navigation, a computed path.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Include(o => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Include(o => o.Customer).ThenInclude(c => c!.Name).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Include(o => o.Customer!.Name).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Include(o => o.Customer == null ? null : o.Assignee).ToList());
    }
}
