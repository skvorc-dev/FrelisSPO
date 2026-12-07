using System.Linq.Expressions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The query cache for simple filters (card P1.F6b.3, D-118 (2)): the second execution of a shape translates nothing and is never wrong.</summary>
public abstract class SimpleQueryCacheTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000000{n}");

    private SpoModel Model() => new SpoModelBuilder().AddModule<FindModule>()
        .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Build(NewProvider());

    // Items a (5, note n), b (5), c (7, note n), d (9): names, ranks and notes in a known key order.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        foreach (var (key, name, rank, note) in new (int, string, int, string?)[] { (1, "a", 5, "n"), (2, "b", 5, null), (3, "c", 7, "n"), (4, "d", 9, null) })
        {
            var item = space.CreateObject<FoItem>(K(key));
            (item.Name, item.Rank, item.Note, item.Active) = (name, rank, note, true);
        }
        space.CommitChanges();
    }

    private static string[] Names(IEnumerable<FoItem> items) => [.. items.Select(i => i.Name)];

    private static SpoStatementCache Cache(SpoModel model) => model.StatementCache!;

    [ConformanceFact]
    public void TheSameShapeWithOtherValuesSharesAPlanAndANullHasItsOwn()
    {
        var model = Model();
        Seed(model);
        var cache = Cache(model);
        using var space = Open(model);
        List<FoItem> ByRank(int rank) => space.Query<FoItem>().Where(i => i.Rank == rank).OrderBy(i => i.Name).ToList();
        List<FoItem> ByNote(string? note) => space.Query<FoItem>().Where(i => i.Note == note).ToList();

        Assert.Equal(["a", "b"], Names(ByRank(5)));
        var (hits, misses) = (cache.Hits, cache.Misses);
        Assert.Equal(["c"], Names(ByRank(7)));
        Assert.Empty(ByRank(6));
        Assert.Equal((hits + 2, misses), (cache.Hits, cache.Misses)); // == 5, == 6 and == 7 share one plan

        Assert.Equal(["a", "c"], Names(ByNote("n")));
        Assert.Equal(["b", "d"], Names(ByNote(null))); // IS NULL: its own plan
        misses = cache.Misses;
        Assert.Equal(["a", "c"], Names(ByNote("n")));
        Assert.Equal(["b", "d"], Names(ByNote(null)));
        Assert.Equal(misses, cache.Misses);
    }

    [ConformanceFact]
    public void ACapturedBooleanThatIsFoldedGivesDifferentSqlAndTheRightRowsEachTime()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        List<FoItem> Run(bool all, int rank) => space.Query<FoItem>().Where(i => all || i.Rank == rank).OrderBy(i => i.Name).ToList();

        Assert.Equal(["a", "b", "c", "d"], Names(Run(true, 7)));
        Assert.Equal(["c"], Names(Run(false, 7)));
        Assert.Equal(["a", "b", "c", "d"], Names(Run(true, 99)));
        Assert.Equal(["a", "b"], Names(Run(false, 5)));
    }

    [ConformanceFact]
    public void SkipAndTakeAreValuesOfThePlanAndNeverComeFromTheFirstExecution()
    {
        var model = Model();
        Seed(model);
        var cache = Cache(model);
        using var space = Open(model);
        List<FoItem> Page(int skip, int take) => space.Query<FoItem>().OrderBy(i => i.Name).Skip(skip).Take(take).ToList();

        Assert.Equal(["a", "b"], Names(Page(0, 2)));
        var misses = cache.Misses;
        Assert.Equal(["c", "d"], Names(Page(2, 2)));
        Assert.Equal(["b"], Names(Page(1, 1)));
        Assert.Empty(Page(10, 2));
        Assert.Empty(Page(0, 0));
        Assert.Equal(misses, cache.Misses); // one plan for every page
    }

    [ConformanceFact]
    public void AStringMatchWarmedWithOrdinalIsRefusedForAnotherComparisonAsItIsCold()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        List<FoItem> Starts(StringComparison comparison) => space.Query<FoItem>().Where(i => i.Name.StartsWith("a", comparison)).ToList();

        Assert.Equal(["a"], Names(Starts(StringComparison.Ordinal)));
        Assert.Equal(["a"], Names(Starts(StringComparison.Ordinal))); // warm
        var warm = Assert.Throws<SpoQueryNotSupportedException>(() => Starts(StringComparison.OrdinalIgnoreCase));

        var fresh = Model();
        using var cold = Open(fresh);
        var coldError = Assert.Throws<SpoQueryNotSupportedException>(() => cold.Query<FoItem>().Where(i => i.Name.StartsWith("a", StringComparison.OrdinalIgnoreCase)).ToList());
        Assert.Equal("SPO1013", warm.Code);
        Assert.Equal(coldError.Message, warm.Message);
    }

    [ConformanceFact]
    public void AValueThatFailsACheckFailsTheSameWayOnAWarmPlan()
    {
        var model = Model();
        using var space = Open(model);
        space.CreateObject<PricedLine>().Amount = 1.50m;
        space.CommitChanges();
        List<PricedLine> ByAmount(decimal amount) => space.Query<PricedLine>().Where(l => l.Amount == amount).ToList();

        var cold = Assert.Throws<SpoQueryNotSupportedException>(() => ByAmount(1.234m)); // more decimals than the declared scale
        Assert.Single(ByAmount(1.50m));
        var warm = Assert.Throws<SpoQueryNotSupportedException>(() => ByAmount(1.234m));

        Assert.Equal(cold.Message, warm.Message);
        Assert.DoesNotContain("1.234", warm.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AProjectionAGroupAndAnAggregateAreNotCachedAndCountedAsUncacheable()
    {
        var model = Model();
        Seed(model);
        var cache = Cache(model);
        using var space = Open(model);
        var before = cache.Uncacheable;

        Assert.Equal(["a", "b", "c", "d"], space.Query<FoItem>().OrderBy(i => i.Name).Select(i => i.Name).ToList());
        Assert.Equal(2, space.Query<FoItem>().GroupBy(i => i.Rank).Select(g => new { g.Key }).ToList().Count(g => g.Key is 5 or 7));
        Assert.Equal(26, space.Query<FoItem>().Sum(i => i.Rank));

        Assert.Equal(before + 3, cache.Uncacheable);
        Assert.Equal(0, cache.Count(StatementPartition.Queries));
    }

    [ConformanceFact]
    public void FindObjectReusesPlansAcrossCallsOnTheSharedCache()
    {
        var model = Model();
        Seed(model);
        var cache = Cache(model);
        using var space = Open(model);

        Assert.Equal("a", space.FindObject<FoItem>(i => i.Rank == 5)!.Name);
        var hits = cache.Hits;
        Assert.Equal("c", space.FindObject<FoItem>(i => i.Rank == 7)!.Name);
        Assert.Equal(hits + 1, cache.Hits);
        // A query of the same predicate has its own plan (another shape: an ordering and a terminal), found by the next one.
        Assert.Equal(["a", "b"], Names(space.Query<FoItem>().Where(i => i.Rank == 5).ToList()));
        hits = cache.Hits;
        Assert.Equal(["c"], Names(space.Query<FoItem>().Where(i => i.Rank == 7).ToList()));
        Assert.Equal(hits + 1, cache.Hits);
    }

    [ConformanceTheory]
    [InlineData("' OR '1'='1")]
    [InlineData("a'; DROP TABLE \"FoItem\"; --")]
    [InlineData("%")]
    [InlineData("a\\")]
    public void AHostileValueFindsOnlyItsOwnRowsOnAWarmPlan(string payload)
    {
        var model = Model();
        Seed(model);
        using (var seed = Open(model))
        {
            var odd = seed.CreateObject<FoItem>(K(5));
            (odd.Name, odd.Rank) = (payload, 1);
            seed.CommitChanges();
        }
        using var space = Open(model);
        List<FoItem> ByName(string name) => space.Query<FoItem>().Where(i => i.Name == name).ToList();
        List<FoItem> Starts(string text) => space.Query<FoItem>().Where(i => i.Name.StartsWith(text)).OrderBy(i => i.Rank).ToList();

        Assert.Equal(["a"], Names(ByName("a"))); // warm
        Assert.Equal([payload], Names(ByName(payload)));
        Assert.Empty(ByName(payload + "x"));
        Assert.Equal(["a"], Names(Starts("a")).Where(n => n == "a"));
        Assert.Contains(payload, Names(Starts(payload)));
        Assert.Equal(5, space.Query<FoItem>().Count());
    }

    // A captured value with a side effect: how often the query evaluated it.
    private sealed class Probe
    {
        public int Reads;

        public int Rank
        {
            get
            {
                Reads++;
                return 5;
            }
        }

        public int Boom => throw new InvalidOperationException("the captured code failed");
    }

    [ConformanceFact]
    public void ACapturedValueIsReadOnceColdAndOnceWarmAlsoWhenTheShapeIsNotCached()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var probe = new Probe();

        Assert.Equal(["a", "b"], Names(space.Query<FoItem>().Where(i => i.Rank == probe.Rank).OrderBy(i => i.Name).ToList()));
        Assert.Equal(1, probe.Reads); // cold: the scan reads it, the translator takes it from the tape
        Assert.Equal(["a", "b"], Names(space.Query<FoItem>().Where(i => i.Rank == probe.Rank).OrderBy(i => i.Name).ToList()));
        Assert.Equal(2, probe.Reads); // warm: the scan reads it, nothing else does

        // Not a simple shape (a projection): the scan read the value before it gave up, and the translator still takes it from the tape.
        Assert.Equal(["a", "b"], space.Query<FoItem>().Where(i => i.Rank == probe.Rank).OrderBy(i => i.Name).Select(i => i.Name).ToList());
        Assert.Equal(3, probe.Reads);

        Assert.Equal("a", space.FindObject<FoItem>(i => i.Rank == probe.Rank)!.Name);
        Assert.Equal(4, probe.Reads);
        Assert.Equal("a", space.FindObject<FoItem>(i => i.Rank == probe.Rank)!.Name);
        Assert.Equal(5, probe.Reads);
    }

    [ConformanceFact]
    public void CapturedCodeThatThrowsFailsTheSameWayEachTimeAndLeavesNoPlan()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var probe = new Probe();

        var first = Assert.Throws<InvalidOperationException>(() => space.Query<FoItem>().Where(i => i.Rank == probe.Boom).ToList());
        var second = Assert.Throws<InvalidOperationException>(() => space.Query<FoItem>().Where(i => i.Rank == probe.Boom).ToList());
        var find = Assert.Throws<InvalidOperationException>(() => space.FindObject<FoItem>(i => i.Rank == probe.Boom));

        Assert.Equal(first.Message, second.Message);
        Assert.Equal(first.Message, find.Message);
        Assert.Equal(0, Cache(model).Count(StatementPartition.Queries));
    }

    [ConformanceFact]
    public void TenantsShareOnePlanAndNeverSeeEachOthersRowsWithAWarmCache()
    {
        var tenantA = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
        var tenantB = new Guid("0195f3a0-0000-7000-8000-0000000000b2");
        var model = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().UseTenantMode().Build(NewProvider());
        ISpoObjectSpace OpenAs(Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));
        foreach (var (tenant, name) in new[] { (tenantA, "a"), (tenantB, "b") })
        {
            using var seed = OpenAs(tenant);
            seed.CreateObject<GcInt>(1).Name = name;
            seed.CreateObject<GcInt>(tenant == tenantA ? 2 : 3).Name = name;
            seed.CommitChanges();
        }
        var cache = Cache(model);

        for (var round = 0; round < 3; round++)
        {
            using (var a = OpenAs(tenantA))
            {
                Assert.Equal([1, 2], a.Query<GcInt>().Where(g => g.Name == "a").OrderBy(g => g.Id).ToList().Select(g => g.Id));
                Assert.Empty(a.Query<GcInt>().Where(g => g.Name == "b").OrderBy(g => g.Id).ToList());
            }
            using (var b = OpenAs(tenantB))
            {
                Assert.Equal([1, 3], b.Query<GcInt>().Where(g => g.Name == "b").OrderBy(g => g.Id).ToList().Select(g => g.Id));
                Assert.Empty(b.Query<GcInt>().Where(g => g.Name == "a").OrderBy(g => g.Id).ToList());
            }
        }

        // One plan for the shape whatever the tenant and the value; the other 11 executions were hits.
        Assert.Equal(1, cache.Count(StatementPartition.Queries));
        Assert.True(cache.Hits >= 11);
    }

    // The per-thread allocation of a warm filter + order + page query and of a warm FindObject, with the cache on and off (cards P1.F6.5 and P1.F6.15:
    // the plan cache alone cost +1.4 %, rendering from the plan's template is what makes it pay). Uncached is what main did before both cards.
    [ConformanceFact]
    public void OnSqliteAWarmPlanAllocatesAtLeastAFifthLessThanTranslatingAndRenderingEveryTime()
    {
        var provider = NewProvider();
        if (provider.Name != "SQLite")
            return; // a driver's own allocations drown the difference on the server providers
        var seeded = Model();
        Seed(seeded);
        var definition = new SpoModelBuilder().AddModule<FindModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Define();
        Cache(seeded).Verify = false;
        long Measure(bool cached, bool find)
        {
            var layerProvider = NewProvider();
            var connectionString = layerProvider.HasConnectionSource ? null : Db.ConnectionString;
            using var factory = SpoDataLayers.Create(d => d.Default(definition, layerProvider, connectionString, o => o.StatementCacheSize = cached ? 1024 : 0));
            if (cached)
                ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache!.Verify = false;
            using var space = factory.CreateObjectSpace();
            var rank = 5;
            var name = "b";
            void Call()
            {
                if (find)
                    _ = space.FindObject<FoItem>(x => x.Name == name && x.Rank == rank);
                else
                    _ = space.Query<FoItem>().Where(x => x.Rank == rank && x.Active).OrderBy(x => x.Name).Skip(0).Take(10).ToList();
            }

            for (var i = 0; i < 20; i++)
                Call();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
                Call();
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 200;
        }

        var (onPage, offPage, onFind, offFind) = (Measure(true, false), Measure(false, false), Measure(true, true), Measure(false, true));
        var report = $"page: cached {onPage} B, uncached {offPage} B; FindObject: cached {onFind} B, uncached {offFind} B";
        Assert.True(onPage <= offPage * 0.80, report);
        Assert.True(onFind <= offFind * 0.80, report);
    }

    // A random simple query on a layer with the cache on and one with it off: the same rows, and the same translated query each time (so the same
    // SQL text and parameters, which the renderer makes from the query alone).
    [ConformanceFact]
    public void RandomSimpleQueriesGiveTheSameQueriesAndRowsWithTheCacheOnAndOff()
    {
        var seeded = Model();
        Seed(seeded);
        var definition = new SpoModelBuilder().AddModule<FindModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Define();
        var offQueries = new List<SpoQuery>();
        var onQueries = new List<SpoQuery>();
        var offProvider = CommitFaultProvider.Wrap(NewProvider(), onQuery: offQueries.Add);
        var onProvider = CommitFaultProvider.Wrap(NewProvider(), onQuery: onQueries.Add);
        var connectionString = offProvider.HasConnectionSource ? null : Db.ConnectionString;
        using var offFactory = SpoDataLayers.Create(d => d.Default(definition, offProvider, connectionString, o => o.StatementCacheSize = 0));
        using var onFactory = SpoDataLayers.Create(d => d.Default(definition, onProvider, connectionString));
        var offRows = new List<string[]>();
        var onRows = new List<string[]>();
        var random = new Random(20_261_120);

        using var offSpace = offFactory.CreateObjectSpace();
        using var onSpace = onFactory.CreateObjectSpace();
        for (var i = 0; i < 300; i++)
        {
            var seed = random.Next();
            offRows.Add(Names(RunRandom(offSpace, new Random(seed))));
            onRows.Add(Names(RunRandom(onSpace, new Random(seed))));
        }

        Assert.Equal(offRows, onRows);
        Assert.Equal(offQueries.Count, onQueries.Count);
        for (var i = 0; i < offQueries.Count; i++)
        {
            var (off, on) = (offQueries[i], onQueries[i]);
            Assert.True(PredicateEquality.Same(off.Where, on.Where), $"query {i}: the predicates differ");
            Assert.Equal((off.Skip, off.Take), (on.Skip, on.Take));
            Assert.Equal(off.OrderBy, on.OrderBy);
            Assert.Equal(off.Columns, on.Columns);
        }

        var cache = ((SpoObjectSpaceFactory)onFactory).Layer(null).Model.StatementCache!;
        Assert.True(cache.Hits > 100);
    }

    internal static List<FoItem> RunRandom(ISpoObjectSpace space, Random random)
    {
        IQueryable<FoItem> query = space.Query<FoItem>();
        var flag = random.Next(2) == 0;
        var rank = random.Next(0, 10);
        var name = new[] { "a", "b", "c", "zz" }[random.Next(4)];
        string? note = random.Next(3) == 0 ? null : "n";
        switch (random.Next(7))
        {
            case 0: query = query.Where(i => i.Rank == rank); break;
            case 1: query = query.Where(i => i.Rank > rank || i.Name == name); break;
            case 2: query = query.Where(i => i.Note == note); break;
            case 3: query = query.Where(i => flag || i.Rank == rank); break;
            case 4: query = query.Where(i => !(i.Name == name) && i.Rank <= rank); break;
            case 5: query = query.Where(i => i.Name.StartsWith(name) || i.Note != note); break;
            default: query = query.Where(i => flag && i.Rank >= rank); break;
        }
        query = random.Next(3) switch
        {
            0 => query.OrderBy(i => i.Name),
            1 => query.OrderByDescending(i => i.Rank).ThenBy(i => i.Name),
            _ => query,
        };
        var skip = random.Next(0, 3);
        var take = random.Next(0, 5);
        return random.Next(3) switch
        {
            0 => [.. query.Skip(skip).Take(take)],
            1 => [.. query.Take(take)],
            _ => [.. query],
        };
    }
}
