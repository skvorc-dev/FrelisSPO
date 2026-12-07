using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The one keyed-load path (D-83, card P1.F5c.2): <c>Include</c>, <c>ThenInclude</c>, <c>Load</c> and <c>LoadAsync</c> read related rows
/// through it. One keyed query per path, key lists of every key type, membership by the reference each child holds in memory, and the
/// two seams later steps fill in.
/// </summary>
public abstract class KeyedLoadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Hostile = "x'; DROP TABLE \"RqOrder\"; --";
    private readonly List<SpoQuery> _statements = [];
    private readonly RecordingTrace _trace = new();

    // Through the statement log; maxParameters lowers the provider's limit so that a key list is split.
    private ISpoObjectSpace Open(int? maxParameters = null) =>
        // Wrap keeps the provider's timestamp precision, so the audit times are stamped as the provider stores them.
        new SpoModelBuilder().AddModule<ReferenceModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add, maxParameters: maxParameters)).OpenObjectSpace(Db);

    // The provider itself, with a trace: what really goes to the database.
    private ISpoObjectSpace OpenTraced() => Db.OpenObjectSpace(new SpoModelBuilder().AddModule<ReferenceModule>().UseTrace(_trace).Build(NewProvider()));

    private List<SpoTraceCommand> LoadCommands() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Load).Select(e => e.Command!)];

    private sealed record Seeded(Guid Ann, Guid Bob);

    // Ann has orders 1 (north, rank 1, ledger 10) and 2 (north); Bob has order 3 (the hostile region) and 4 (no region).
    private Seeded Seed()
    {
        using var space = Open();
        var ann = space.CreateObject<RqCustomer>();
        ann.Name = "Ann";
        var bob = space.CreateObject<RqCustomer>();
        bob.Name = "Bob";
        var north = space.CreateObject<RqRegion>("north");
        north.Label = "North";
        var hostile = space.CreateObject<RqRegion>(Hostile);
        hostile.Label = "hostile";
        var rank = space.CreateObject<RqRank>(1);
        rank.Label = "first";
        var ledger = space.CreateObject<RqLedger>(10L);
        ledger.Label = "main";

        var one = space.CreateObject<RqOrder>();
        (one.Number, one.Customer, one.Region, one.Rank, one.Ledger) = (1, ann, north, rank, ledger);
        var two = space.CreateObject<RqOrder>();
        (two.Number, two.Customer, two.Region) = (2, ann, north);
        var three = space.CreateObject<RqOrder>();
        (three.Number, three.Customer, three.Region) = (3, bob, hostile);
        var four = space.CreateObject<RqOrder>();
        (four.Number, four.Customer) = (4, bob);
        space.CommitChanges();
        _statements.Clear();
        return new(ann.Id, bob.Id);
    }

    private static int[] Numbers(IEnumerable<RqOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    private IEnumerable<SpoQuery> StatementsOn(string table) => _statements.Where(s => s.Table.Name == table);

    // ---- One keyed query per path, for every key type ----

    [ConformanceFact]
    public void AReferenceOfEveryKeyTypeLoadsWithOneKeyedQueryPerPath()
    {
        Seed();
        using var space = Open();
        _statements.Clear();

        var orders = space.Query<RqOrder>().OrderBy(o => o.Number)
            .Include(o => o.Customer).Include(o => o.Region).Include(o => o.Rank).Include(o => o.Ledger).ToList();

        Assert.Equal(5, _statements.Count); // the orders, then one keyed query per reference
        Assert.Equal(["Ann", "Ann", "Bob", "Bob"], orders.Select(o => o.Customer.Name));
        Assert.Equal(["North", "North", "hostile", null], orders.Select(o => o.Region?.Label));
        Assert.Equal("first", orders[0].Rank!.Label);
        Assert.Equal("main", orders[0].Ledger!.Label);
        Assert.Null(orders[1].Rank);
        // Each key once, however many owners hold it.
        Assert.Equal(2, Assert.IsType<SpoKeyInPredicate>(StatementsOn("RqCustomer").Single().Where).Keys.Count);
        Assert.Equal(2, Assert.IsType<SpoKeyInPredicate>(StatementsOn("RqRegion").Single().Where).Keys.Count);
    }

    [ConformanceFact]
    public void ACollectionOnAnOwnerOfEveryKeyTypeLoadsWithOneKeyedQuery()
    {
        Seed();
        using var space = Open();
        _statements.Clear();

        var regions = space.Query<RqRegion>().OrderBy(r => r.Label).Include(r => r.Orders).ToList();
        Assert.Equal([[1, 2], [3]], regions.Select(r => Numbers(r.Orders))); // "North", then "hostile"
        Assert.Equal([1], Numbers(space.Query<RqRank>().Include(r => r.Orders).Single().Orders));
        Assert.Equal([1], Numbers(space.Query<RqLedger>().Include(l => l.Orders).Single().Orders));
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ToList();
        Assert.Equal([[1, 2], [3, 4]], customers.Select(c => Numbers(c.Orders)));

        Assert.Equal(8, _statements.Count); // four owner queries, four keyed queries
        Assert.Equal(4, StatementsOn("RqOrder").Count());
    }

    [ConformanceFact]
    public void ThenIncludeIsOneKeyedQueryPerLevelAndNeverAJoin()
    {
        Seed();
        using var space = Open();
        _statements.Clear();

        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).Include(c => c.Orders).ThenInclude(o => o.Region).ToList();

        Assert.Equal(3, _statements.Count); // customers, their orders, the regions of those orders
        Assert.All(_statements, s => Assert.Null(s.Join));
        Assert.Equal(["North", "North"], customers[0].Orders.Select(o => o.Region!.Label));
        Assert.Equal(["hostile", null], customers[1].Orders.OrderBy(o => o.Number).Select(o => o.Region?.Label));
    }

    [ConformanceFact]
    public void LoadForAListIsOneKeyedQueryAndMarksEveryOwnerLoaded()
    {
        Seed();
        using var space = Open();
        var customers = space.Query<RqCustomer>().OrderBy(c => c.Name).ToList();
        var extra = space.CreateObject<RqCustomer>(); // a new owner: nothing to find, and still marked loaded
        extra.Name = "Cy";
        _statements.Clear();

        space.Load(customers.Append(extra), c => c.Orders);

        Assert.Single(_statements);
        Assert.Equal([[1, 2], [3, 4], []], customers.Append(extra).Select(c => Numbers(c.Orders)));
        Assert.All(customers.Append(extra), c => Assert.True(c.Orders.IsLoaded));
    }

    // ---- Key lists: chunked under the parameter limit, or one array ----

    private const int Many = 2500;

    private void SeedMany()
    {
        using var space = Open();
        for (var i = 0; i < Many; i++)
        {
            var rank = space.CreateObject<RqRank>(i + 100);
            rank.Label = "r" + i;
        }
        var customer = space.CreateObject<RqCustomer>();
        customer.Name = "bulk";
        for (var i = 0; i < Many; i += 5) // every fifth rank has an order
        {
            var order = space.CreateObject<RqOrder>();
            (order.Number, order.Customer) = (i, customer);
            order.Rank = space.GetObjectByKey<RqRank>(i + 100);
        }
        space.CommitChanges();
        _statements.Clear();
    }

    [ConformanceFact]
    public void TwoThousandFiveHundredOwnersAreChunkedUnderTheParameterLimitAndNothingIsLost()
    {
        SeedMany();
        using var space = Open(maxParameters: 999);
        var ranks = space.Query<RqRank>().ToList();
        _statements.Clear();

        space.Load(ranks, r => r.Orders);

        // 999 parameters per statement, one of them the soft-delete flag of the order: 998 keys each. A middle-tier server's load binds its row
        // budget too, counted as an offset and a row count (card P1.F26.23): 996 keys there.
        var lists = StatementsOn("RqOrder").Select(s => Assert.IsType<SpoKeyInPredicate>(Assert.IsType<SpoAndPredicate>(s.Where).Left)).ToList();
        var perStatement = StatementsOn("RqOrder").Any(s => s.Take is not null) ? 996 : 998;
        Assert.Equal([perStatement, perStatement, Many - 2 * perStatement], lists.Select(k => k.Keys.Count));
        Assert.Equal(Many / 5, ranks.Sum(r => r.Orders.Count));
        Assert.All(ranks, r => Assert.Equal((r.Id - 100) % 5 == 0 ? 1 : 0, r.Orders.Count));
    }

    [ConformanceFact]
    public void TwoThousandFiveHundredOwnersAreOneStatementWhereTheProviderSendsAnArray()
    {
        SeedMany();
        using var space = OpenTraced();
        var ranks = space.Query<RqRank>().ToList();
        _trace.Clear();

        space.Load(ranks, r => r.Orders);

        var commands = LoadCommands();
        if (Db.KeyListsAreArrays)
        {
            // One statement with two parameters: the array of all keys and the soft-delete flag.
            var command = Assert.Single(commands);
            Assert.Equal(2, command.Parameters.Count);
            Assert.Contains(command.Parameters, p => p.Type == typeof(int[]));
        }
        else
        {
            // One parameter per key: as many statements as the provider's own limit asks for.
            var perStatement = NewProvider().MaxParameters - 1;
            Assert.Equal((Many + perStatement - 1) / perStatement, commands.Count);
            Assert.All(commands, c => Assert.True(c.Parameters.Count <= NewProvider().MaxParameters));
        }
        Assert.Equal(Many / 5, ranks.Sum(r => r.Orders.Count));
    }

    [ConformanceFact]
    public void AReferenceLoadOfManyDistinctTargetsIsCompleteOnTheProviderItself()
    {
        SeedMany();
        using var space = OpenTraced();
        var orders = space.Query<RqOrder>().ToList();
        _trace.Clear();

        space.Load(orders, o => o.Rank);

        Assert.All(orders, o => Assert.Equal("r" + o.Number, o.Rank!.Label));
        if (Db.KeyListsAreArrays)
            Assert.Single(LoadCommands());
    }

    // ---- Through the identity map; membership by the reference in memory ----

    [ConformanceFact]
    public void AChildWhoseReferenceWasChangedInMemoryAppearsOnlyUnderItsNewOwner()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        // Order 1 moves from Ann to Bob in memory; nothing is committed, so its row still says Ann.
        var moved = space.Query<RqOrder>().Single(o => o.Number == 1);
        moved.Customer = bob;
        // A new order of Ann exists only in memory.
        var created = space.CreateObject<RqOrder>();
        (created.Number, created.Customer) = (9, ann);

        space.Load([ann, bob], c => c.Orders);

        Assert.Equal([2, 9], Numbers(ann.Orders));
        Assert.Equal([1, 3, 4], Numbers(bob.Orders));
        Assert.Contains(moved, bob.Orders);
        Assert.Contains(created, ann.Orders);
    }

    [ConformanceFact]
    public void AMovedChildFollowsItsNewOwnerAlsoWhenOnlyThatOwnerIsLoaded()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        space.Query<RqOrder>().Single(o => o.Number == 1).Customer = bob;

        space.Load(bob, c => c.Orders); // the row of order 1 is not among Bob's rows
        Assert.Equal([1, 3, 4], Numbers(bob.Orders));
        space.Load(ann, c => c.Orders); // and among Ann's rows it no longer counts
        Assert.Equal([2], Numbers(ann.Orders));

        // After the commit the rows say the same, with no memory of the move needed.
        space.CommitChanges();
        using var check = Open();
        Assert.Equal([1, 3, 4], Numbers(check.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Bob).Orders));
    }

    [ConformanceFact]
    public void ARolledBackMoveIsForgotten()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        space.Query<RqOrder>().Single(o => o.Number == 1).Customer = bob;
        space.Rollback();

        space.Load([ann, bob], c => c.Orders);

        Assert.Equal([1, 2], Numbers(ann.Orders));
        Assert.Equal([3, 4], Numbers(bob.Orders));
    }

    [ConformanceFact]
    public void ATrackedChangedChildKeepsItsValuesAndADeleteMarkedChildIsNotInTheCollection()
    {
        var data = Seed();
        using var space = Open();
        var changed = space.Query<RqOrder>().Single(o => o.Number == 1);
        changed.Number = 11; // not saved
        space.Delete(space.Query<RqOrder>().Single(o => o.Number == 2));

        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);

        Assert.Same(changed, Assert.Single(ann.Orders)); // the tracked instance, with its in-memory value; order 2 is hidden
        Assert.Equal(11, changed.Number);
    }

    [ConformanceFact]
    public void AReferenceToATargetThatIsNewInThisObjectSpaceLoadsFromTheIdentityMap()
    {
        var data = Seed();
        using var space = Open();
        var south = space.CreateObject<RqRegion>("south");
        south.Label = "South";
        var order = space.Query<RqOrder>().Single(o => o.Number == 4);
        ReferenceKey.Set(order, "Region", "south"); // the key only: the reference is unloaded

        space.Load(order, o => o.Region);

        Assert.Same(south, order.Region); // no row has that key yet; the new object is the target
    }

    // ---- The seams for later steps ----

    private sealed class CountingSeams : KeyedLoadSeams
    {
        public List<string> RowPredicates { get; } = [];
        public List<string> RowTypes { get; } = [];
        public Func<EntityInfo, SpoPredicate?>? Restrict { get; init; }

        public override SpoPredicate? RowPredicate(EntityInfo target)
        {
            RowPredicates.Add(target.Table.Name);
            return Restrict?.Invoke(target);
        }

        public override EntityInfo RowType(EntityInfo declared)
        {
            RowTypes.Add(declared.Table.Name);
            return declared;
        }
    }

    [ConformanceFact]
    public void TheRowPredicateSeamIsAskedByIncludeLoadAndQueryOfACollection()
    {
        var data = Seed();
        using var space = Open();
        var seams = new CountingSeams();
        ((SpoObjectSpace)space).KeyedLoad = seams;

        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        Assert.Equal(["RqOrder"], seams.RowPredicates);
        space.Load(ann.Orders[0], o => o.Region);
        Assert.Equal(["RqOrder", "RqRegion"], seams.RowPredicates);
        _ = space.Query(ann, c => c.Orders).ToList();
        Assert.Equal(["RqOrder", "RqRegion", "RqOrder"], seams.RowPredicates);
        // The row-type seam is asked at the same three places.
        Assert.Equal(["RqOrder", "RqRegion", "RqOrder"], seams.RowTypes);
    }

    [ConformanceFact]
    public void APredicateFromTheSeamRestrictsEveryKindOfKeyedLoad()
    {
        var data = Seed();
        using var space = Open();
        // A test double for the filter pipeline of a later step: only orders with a number below 2 may be read as related rows.
        ((SpoObjectSpace)space).KeyedLoad = new CountingSeams
        {
            Restrict = target => target.Table.Name == "RqOrder" ? new SpoComparisonPredicate("Number", SpoComparisonOperator.LessThan, 2) : null,
        };

        var ann = space.Query<RqCustomer>().Include(c => c.Orders).Single(c => c.Id == data.Ann);
        Assert.Equal([1], Numbers(ann.Orders));
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;
        space.Load(bob, c => c.Orders);
        Assert.Empty(bob.Orders);
        Assert.Equal([1], Numbers(space.Query(ann, c => c.Orders).ToList()));
        Assert.Equal(1, space.Query(ann, c => c.Orders).Count());
    }

    // ---- Query(parent, collection) ----

    [ConformanceFact]
    public void QueryOfACollectionIsOneStatementOnTheChildTableFilteredByTheReferenceColumn()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var north = space.GetObjectByKey<RqRegion>("north")!;
        _statements.Clear();

        Assert.Equal([2], space.Query(ann, c => c.Orders).Where(o => o.Number > 1).Select(o => o.Number).ToList());
        Assert.Equal([1, 2], Numbers(space.Query(north, r => r.Orders).ToList()));

        Assert.Equal(2, _statements.Count);
        Assert.All(_statements, s => Assert.Equal("RqOrder", s.Table.Name));
        Assert.All(_statements, s => Assert.Null(s.Join));
        // The restriction is the first condition; the caller's Where and the soft-delete filter are ANDed to it.
        var where = Assert.IsType<SpoAndPredicate>(Assert.IsType<SpoAndPredicate>(_statements[0].Where).Left);
        Assert.Equal(new SpoComparisonPredicate("Customer", SpoComparisonOperator.Equal, data.Ann), where.Left);
        Assert.False(ann.Orders.IsLoaded); // nothing was loaded into the collection
    }

    // ---- Injection ----

    [ConformanceFact]
    public void HostileStringKeysInAKeyListStayData()
    {
        Seed();
        using var space = Open();
        var regions = space.Query<RqRegion>().ToList();
        var extra = space.CreateObject<RqRegion>("north' OR '1'='1");
        extra.Label = "tautology";
        var comment = space.CreateObject<RqRegion>("north'--");
        comment.Label = "comment";
        space.CommitChanges();

        space.Load(regions.Append(extra).Append(comment), r => r.Orders);

        Assert.Equal([3], Numbers(regions.Single(r => r.Id == Hostile).Orders));
        Assert.Equal([1, 2], Numbers(regions.Single(r => r.Id == "north").Orders));
        Assert.Empty(extra.Orders);
        Assert.Empty(comment.Orders);

        // The other direction: the hostile key travels in the key list of the reference load.
        var orders = space.Query<RqOrder>().Include(o => o.Region).ToList();
        Assert.Equal("hostile", orders.Single(o => o.Number == 3).Region!.Label);
        Assert.Equal(4, space.Query<RqOrder>().Count());
        Assert.Contains("RqOrder", Db.TableNames());
    }

    [ConformanceFact]
    public void HostileStringKeysStayDataOnTheProviderItself()
    {
        Seed();
        using var space = OpenTraced();
        var regions = space.Query<RqRegion>().ToList();
        _trace.Clear();

        space.Load(regions, r => r.Orders);

        Assert.Equal([3], Numbers(regions.Single(r => r.Id == Hostile).Orders));
        // The statement text holds no key: neither the hostile one nor the plain one.
        Assert.All(LoadCommands(), c => Assert.DoesNotContain("DROP TABLE", c.Sql, StringComparison.Ordinal));
        Assert.All(LoadCommands(), c => Assert.DoesNotContain("north", c.Sql, StringComparison.Ordinal));
        Assert.Contains("RqOrder", Db.TableNames());
    }
}
