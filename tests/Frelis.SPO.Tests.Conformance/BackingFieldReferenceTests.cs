using System.Diagnostics.CodeAnalysis;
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

/// <summary>A region whose main customer is a backing-field reference: with <see cref="BfCustomer.Region"/> it closes a cycle (D-180).</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c21")]
public partial class BfRegion : SPOBaseObject
{
    private BfCustomer? mainCustomer;

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("BfRegion-MainCustomer")]
    public BfCustomer? MainCustomer { get => mainCustomer; set => SetPropertyValue(nameof(MainCustomer), ref mainCustomer, value); }
}

/// <summary>A customer with a hand-written collection of orders and a backing-field reference to its region.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c22")]
public partial class BfCustomer : SPOBaseObject
{
    private BfRegion? region;

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("BfCustomer-Region")]
    public BfRegion? Region { get => region; set => SetPropertyValue(nameof(Region), ref region, value); }

    [SpoAssociation("BfOrder-Customer")]
    public SpoCollection<BfOrder> Orders => GetCollection<BfOrder>(nameof(Orders));
}

/// <summary>A sales representative, the target of an order's second backing-field reference.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c23")]
public partial class BfRep : SPOBaseObject
{
    [SpoField(1)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>An order with two references in the backing-field form (D-180, card P1.F5c.12).</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c24")]
public partial class BfOrder : SPOBaseObject
{
    private BfCustomer? customer;
    private BfRep? rep;

    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("BfOrder-Customer")]
    public BfCustomer? Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }

    [SpoField(3), SpoAssociation("BfOrder-Rep")]
    public BfRep? Rep { get => rep; set => SetPropertyValue(nameof(Rep), ref rep, value); }

    [SpoKeyOf(nameof(Customer))] public partial Guid? CustomerId { get; }

    /// <summary>What the running test does in the server hook of an order; null for every test that does not look.</summary>
    internal static readonly AsyncLocal<Action<BfOrder>?> SavingServer = new();

    protected override void OnSavingServer(SpoSavingContext save) => SavingServer.Value?.Invoke(this);

    /// <summary>The same for the delete hook, which runs where Delete is called: on the client and again on the server.</summary>
    internal static readonly AsyncLocal<Action<BfOrder>?> Deleting = new();

    protected override void OnDeleting(SpoDeletingContext delete) => Deleting.Value?.Invoke(this);
}

public sealed class BackingFieldModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BfRegion.SpoMetadata, BfCustomer.SpoMetadata, BfRep.SpoMetadata, BfOrder.SpoMetadata];
}

/// <summary>
/// The backing-field reference (D-180, card P1.F5c.12): its field is filled when the owner loads, with one batched keyed load per property and
/// level, identity map first; strict mode leaves it to Include and Load. The statements are counted on the provider's trace, which in remote
/// mode sees the server's statements: one read request per batch.
/// </summary>
public abstract class BackingFieldReferenceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Customers = 10;
    private readonly RecordingTrace _trace = new();
    private readonly List<SpoQuery> _statements = [];

    private SpoModel Model(bool explicitLoading = false, int? maxParameters = null, ISpoQueryFilter? filter = null, ISpoFieldAccess? access = null)
    {
        var builder = new SpoModelBuilder().AddModule<BackingFieldModule>().UseTrace(_trace);
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        if (filter is not null)
            builder = builder.UseQueryFilter(filter);
        if (access is not null)
            builder = builder.UseFieldAccess(access);
        // With a lowered parameter limit the statements are seen through the statement log (boxed rows), as the trace is not.
        return builder.Build(maxParameters is null ? NewProvider() : CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters));
    }

    private ISpoObjectSpace OpenAs(SpoModel model) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));

    // The statements that read rows of the entity so far, of any kind.
    private int Reads(string entity) => _trace.Entries.Count(e =>
        e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation is SpoTraceOperation.Load or SpoTraceOperation.Query or SpoTraceOperation.Get
        && e.Command.Entity is { } name && (name == entity || name.EndsWith("." + entity, StringComparison.Ordinal)));

    // Two regions, each with a main customer; customers c0 … c9, customer n in region n % 2; two orders per customer, numbers 10n + 1 and
    // 10n + 2; the first order of each customer has rep r1, the second none.
    private void Seed(SpoModel model, int customers = Customers)
    {
        using var space = OpenAs(model);
        var regions = new[] { "north", "south" }.Select(name =>
        {
            var region = space.CreateObject<BfRegion>();
            region.Name = name;
            return region;
        }).ToArray();
        var rep = space.CreateObject<BfRep>();
        rep.Name = "r1";
        var second = space.CreateObject<BfRep>();
        second.Name = "r2";
        for (var n = 0; n < customers; n++)
        {
            var customer = space.CreateObject<BfCustomer>();
            (customer.Name, customer.Region) = ("c" + n, regions[n % 2]);
            if (n < 2)
                regions[n].MainCustomer = customer;
            for (var k = 1; k <= 2; k++)
            {
                var order = space.CreateObject<BfOrder>();
                (order.Number, order.Customer, order.Rep) = (n * 10 + k, customer, k == 1 ? rep : null);
            }
        }
        space.CommitChanges();
        _trace.Clear();
    }

    private static List<BfOrder> Orders(ISpoObjectSpace space) => [.. space.Query<BfOrder>().OrderBy(o => o.Number)];

    [ConformanceFact]
    public void AQueryFillsEachBackingFieldWithOneStatementPerPropertyAndLevel()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);

        var orders = Orders(space);

        Assert.Equal(2 * Customers, orders.Count);
        Assert.All(orders, o => Assert.Equal("c" + o.Number / 10, o.Customer!.Name));
        Assert.All(orders, o => Assert.Equal(o.Number % 10 == 1 ? "r1" : null, o.Rep?.Name));
        // The next level: the customers the fill loaded are filled too, and the regions after them; the cycle ends at the tracked customers.
        Assert.All(orders, o => Assert.Equal(o.Number / 10 % 2 == 0 ? "north" : "south", o.Customer!.Region!.Name));
        Assert.All(orders, o => Assert.Same(o.Customer!.Region!.MainCustomer!.Region, o.Customer.Region));
        Assert.Equal(1, Reads("BfOrder"));
        Assert.Equal(1, Reads("BfCustomer")); // 10 customers, one keyed load
        Assert.Equal(1, Reads("BfRep"));
        Assert.Equal(1, Reads("BfRegion"));
        Assert.False(space.IsModified); // a fill is no change
    }

    [ConformanceFact]
    public void ALazilyLoadedCollectionFillsTheReferencesOfItsItems()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);

        var customers = space.Query<BfCustomer>().OrderBy(c => c.Name).ToList();
        // One backing-field property: one statement for the regions; their main customers are tracked.
        Assert.Equal(1, Reads("BfCustomer"));
        Assert.Equal(1, Reads("BfRegion"));
        _trace.Clear();

        var orders = customers[0].Orders.ToList();

        Assert.All(orders, o => Assert.Same(customers[0], o.Customer)); // the other end, set by the collection load
        Assert.Equal("r1", orders.Single(o => o.Number == 1).Rep!.Name);
        Assert.Equal(1, Reads("BfOrder"));
        Assert.Equal(1, Reads("BfRep"));
    }

    [ConformanceFact]
    public void TargetsTheObjectSpaceAlreadyTracksCostNoStatement()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var customers = space.Query<BfCustomer>().ToList();
        var reps = space.Query<BfRep>().ToList();
        _trace.Clear();

        var orders = Orders(space);

        Assert.Equal(1, Reads("BfOrder"));
        Assert.Equal(0, Reads("BfCustomer"));
        Assert.Equal(0, Reads("BfRep"));
        Assert.Equal(0, Reads("BfRegion"));
        Assert.All(orders, o => Assert.Contains(o.Customer!, customers));
        Assert.All(orders.Where(o => o.Rep is not null), o => Assert.Same(reps.Single(r => r.Name == "r1"), o.Rep));
    }

    [ConformanceFact]
    public void TwoOrdersOfOneCustomerShareTheInstanceAndTheCollectionAgrees()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var orders = Orders(space);

        Assert.Same(orders[0].Customer, orders[1].Customer);
        Assert.Equal([1, 2], orders[0].Customer!.Orders.Select(o => o.Number).Order().ToArray());
        Assert.Contains(orders[0], orders[0].Customer!.Orders);
    }

    [ConformanceFact]
    public void SettingAndClearingTrackTheChangeAndKeepBothEnds()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var orders = Orders(space);
        var order = orders[0];
        var old = order.Customer!;
        var other = orders[^1].Customer!;
        var changed = new List<string>();
        order.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        order.Customer = other;
        order.Rep = null;

        Assert.Same(other, order.Customer);
        Assert.Null(order.Rep);
        Assert.Equal(["Customer", "Rep"], changed);
        Assert.True(space.IsModifiedObject(order));
        Assert.Contains(order, other.Orders);
        Assert.DoesNotContain(order, old.Orders);
        Assert.Equal(other.Id, order.CustomerId);
        space.CommitChanges();

        using var again = OpenAs(model);
        var reloaded = again.GetObjectByKey<BfOrder>(order.Id)!;
        Assert.Equal(other.Name, reloaded.Customer!.Name);
        Assert.Null(reloaded.Rep);
    }

    [ConformanceFact]
    public void RollbackPutsTheLoadedTargetBackIntoTheField()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var orders = Orders(space);
        var order = orders[0];
        var old = order.Customer!;
        var rep = order.Rep!;

        order.Customer = orders[^1].Customer;
        order.Rep = null;
        space.Rollback();

        Assert.Same(old, order.Customer);
        Assert.Same(rep, order.Rep);
        Assert.Contains(order, old.Orders);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void UnderExplicitLoadingTheFieldIsNullUntilIncludeOrLoad()
    {
        var model = Model(explicitLoading: true);
        Seed(model);
        using var space = OpenAs(model);

        var plain = Orders(space);
        Assert.All(plain, o => Assert.Null(o.Customer));
        Assert.Equal(0, Reads("BfCustomer"));

        var included = space.Query<BfOrder>().Include(o => o.Customer).OrderBy(o => o.Number).ToList();
        Assert.All(included, o => Assert.Equal("c" + o.Number / 10, o.Customer!.Name));
        Assert.All(included, o => Assert.Null(o.Customer!.Region)); // strict: only what was named
        Assert.Equal(0, Reads("BfRegion"));

        space.Load(included, o => o.Rep);
        Assert.All(included, o => Assert.Equal(o.Number % 10 == 1 ? "r1" : null, o.Rep?.Name));
    }

    [ConformanceFact]
    public void AnIncludeOfTheReferenceLoadsItOnceAndTheFillSkipsIt()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);

        var orders = space.Query<BfOrder>().Include(o => o.Customer).ThenInclude(c => c!.Region).OrderBy(o => o.Number).ToList();

        Assert.All(orders, o => Assert.NotNull(o.Customer!.Region));
        Assert.Equal(1, Reads("BfCustomer"));
        Assert.Equal(1, Reads("BfRegion"));
        Assert.Equal(1, Reads("BfRep")); // the property not included is filled after the includes
    }

    [ConformanceFact]
    public void GetByKeyFindObjectAndFirstFillTheirOneOwner()
    {
        var model = Model();
        Seed(model);
        Guid id;
        using (var seedSpace = OpenAs(model))
            id = seedSpace.Query<BfOrder>().Single(o => o.Number == 31).Id;

        using (var space = OpenAs(model))
        {
            _trace.Clear();
            Assert.Equal("c3", space.GetObjectByKey<BfOrder>(id)!.Customer!.Name);
            // One level per batch: c3, then its region (south), then the main customer of south (c1), whose region is tracked.
            Assert.Equal(2, Reads("BfCustomer"));
            Assert.Equal(1, Reads("BfRegion"));
            Assert.Equal(1, Reads("BfRep")); // order 31 has rep r1: one statement for its one rep
            Assert.Equal("r1", space.GetObjectByKey<BfOrder>(id)!.Rep!.Name);
        }
        using (var space = OpenAs(model))
            Assert.Equal("r1", space.FindObject<BfOrder>(o => o.Number == 41)!.Rep!.Name);
        using (var space = OpenAs(model))
            Assert.Equal("c5", space.Query<BfOrder>().Where(o => o.Number == 52).First().Customer!.Name);
        using (var space = OpenAs(model))
        {
            var customer = space.Query<BfCustomer>().First(c => c.Name == "c6");
            Assert.Equal("north", customer.Region!.Name);
            // Query(parent, collection) materializes owners like any query.
            Assert.All(space.Query(customer, c => c.Orders).ToList(), o => Assert.Same(customer, o.Customer));
        }
    }

    [ConformanceFact]
    public async Task AnAsyncQueryFillsAsyncAndAnAsyncOnlyHostRefusesOnlyTheSyncForm()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        ((SpoObjectSpace)space).IsBrowserHost = true;

        var orders = await space.Query<BfOrder>().OrderBy(o => o.Number).ToListAsync();
        Assert.All(orders, o => Assert.NotNull(o.Customer!.Region));
        var found = await space.FindObjectAsync<BfOrder>(o => o.Number == 12);
        Assert.Same(orders.Single(o => o.Number == 12), found);

        var refused = Assert.Throws<SpoObjectSpaceException>(() => space.Query<BfOrder>().ToList());
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, refused.Code);
    }

    [ConformanceFact]
    public void AKeyListAboveTheParameterLimitIsChunked()
    {
        var model = Model(maxParameters: 25);
        Seed(model, customers: 60);
        using var space = OpenAs(model);
        _statements.Clear();

        var orders = Orders(space);

        Assert.All(orders, o => Assert.NotNull(o.Customer));
        // 60 customer keys at 25 per statement, on every provider: the lowered limit comes with the statement log's wrapper, which hides the
        // dialect from the object space, so a PostgreSQL array parameter (one statement) and the padded buckets of SQLite and SQL Server
        // (P1.F6.7) do not apply here. Those paths are asserted in KeyedLoadTests and ListParameterTests.
        int[] keys = [.. _statements.Where(s => s.Table.Name == "BfCustomer" && s.Where is SpoKeyInPredicate)
            .Select(s => ((SpoKeyInPredicate)s.Where!).Keys.Count)];
        Assert.Equal([25, 25, 10], keys);
    }

    private sealed class NoReps : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == BfRep.SpoMetadata.ClrName ? SpoFilter.False : null;
    }

    // The reference itself cannot be denied for read (SPO1170: its getter is the class's own); a field of its target can.
    private sealed class NoRepName : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == BfRep.SpoMetadata.ClrName && field.ClrName == nameof(BfRep.Name)
                ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private static string Seen(BfOrder o) => $"{o.Number}: {o.Customer?.Name}/{o.Customer?.Region?.Name}/{o.Rep?.Name}";

    // Card P1.F26.41: on a remote commit the server loads the saved objects itself, and their fields are filled as on any load (D-180).
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServerHookReadsTheReferencesOfTheObjectBeingSaved(bool async)
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        Seed(model);
        await using var space = OpenAs(model);
        var orders = Orders(space);
        var customers = space.Query<BfCustomer>().ToList();
        var seen = new List<string>();
        BfOrder.SavingServer.Value = order => seen.Add(Seen(order));

        orders[0].Number = 100; // unchanged references
        orders[2].Customer = customers.Single(c => c.Name == "c5"); // changed
        orders[4].Rep = null; // set to null
        var added = space.CreateObject<BfOrder>(); // created before the customer it refers to
        var customer = space.CreateObject<BfCustomer>();
        (customer.Name, customer.Region) = ("new", orders[0].Customer!.Region);
        (added.Number, added.Customer) = (200, customer);
        orders[6].Customer = customer; // a saved order moves to the new customer

        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.Equal(["100: c0/north/r1", "11: c5/south/r1", "200: new/north/", "21: c2/north/", "31: new/north/r1"], seen.Order(StringComparer.Ordinal));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeleteHookReadsTheReferencesOfTheDeletedObject(bool changeFirst)
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var order = Orders(space)[0];
        if (changeFirst)
            order.Customer = space.Query<BfCustomer>().Single(c => c.Name == "c5");
        var seen = new List<string>();
        BfOrder.Deleting.Value = o => seen.Add(Seen(o));

        space.Delete(order);
        space.CommitChanges();

        var expected = changeFirst ? "1: c5/south/r1" : "1: c0/north/r1";
        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.Equal(expected, s));
    }

    [ConformanceFact]
    public void AServerHookDoesNotSeeATargetTheCallerMayNotReadAndTheStoredKeyStays()
    {
        Db.ServerSharesTheTestFlow = true;
        Seed(Model());
        using var space = OpenAs(Model(filter: new NoReps()));
        var order = Orders(space)[0];
        var seen = new List<string>();
        BfOrder.SavingServer.Value = o => seen.Add(Seen(o));

        order.Number = 100;
        space.CommitChanges();

        Assert.Equal(["100: c0/north/"], seen);
        using var all = OpenAs(Model());
        Assert.Equal("r1", all.GetObjectByKey<BfOrder>(order.Id)!.Rep!.Name);
    }

    [ConformanceFact]
    public void ATargetTheCallerMayNotReadIsNotLoadedAndTheFieldStaysNull()
    {
        var model = Model(filter: new NoReps());
        Seed(Model());
        using (var space = OpenAs(model))
        {
            var orders = Orders(space);
            Assert.All(orders, o => Assert.Null(o.Rep));
            Assert.All(orders, o => Assert.NotNull(o.Customer));
        }

        using (var space = OpenAs(Model(access: new NoRepName())))
        {
            var rep = Orders(space)[0].Rep!; // loaded under the target's own grants
            Assert.Throws<Abstractions.Exceptions.SpoFieldNotGrantedException>(() => rep.Name);
        }
    }

    [ConformanceFact]
    public void ReloadFillsTheFieldWhenTheRowNamesAnotherTarget()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var order = Orders(space)[0];
        Assert.Equal("c0", order.Customer!.Name);

        using (var other = OpenAs(model))
        {
            var moved = other.GetObjectByKey<BfOrder>(order.Id)!;
            moved.Customer = other.Query<BfCustomer>().Single(c => c.Name == "c9");
            other.CommitChanges();
        }
        space.ReloadObject(order);

        Assert.Equal("c9", order.Customer!.Name);
        Assert.Contains(order, order.Customer.Orders);
    }

    [ConformanceFact]
    public void ANestedObjectSpaceFillsTheFieldOfItsCopy()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var order = Orders(space)[0];
        using var child = space.CreateNestedObjectSpace();

        var copy = child.GetObject(order);

        Assert.NotSame(order, copy);
        Assert.NotNull(copy.Customer);
        Assert.NotSame(order.Customer, copy.Customer); // the child's own copy of the customer
        Assert.Equal("c0", copy.Customer!.Name);
        Assert.Same(copy.Customer, child.GetObject(order.Customer!));
    }

    [ConformanceFact]
    [SuppressMessage("Usage", "xUnit1031", Justification = "The sync stream is the subject.")]
    public void AStreamFillsEachChunkBeforeItIsHandedOut()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);

        var seen = new List<BfOrder>();
        foreach (var order in space.Query<BfOrder>().OrderBy(o => o.Number).AsEnumerable())
        {
            Assert.NotNull(order.Customer); // filled before the loop sees it
            seen.Add(order);
        }

        Assert.Equal(2 * Customers, seen.Count);
        Assert.Equal(1, Reads("BfCustomer")); // one chunk of 100 objects: one keyed load
    }
}
