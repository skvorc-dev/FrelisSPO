using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class QueryCacheProjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Seed(bool useQueryPlans = true)
    {
        var definition = new SpoModelBuilder().AddModule<CacheModule>().Define();
        var model = useQueryPlans ? definition.Bind(NewProvider())
            : definition.Bind(NewProvider(), definition.Options with { StatementCacheSize = 0 });
        using var space = Open(model);
        foreach (var (name, qty) in new[] { ("a", 1), ("b", 2), ("c", 2), ("d", 3), ("e", 3), ("f", 3) })
        {
            var row = space.CreateObject<CacheRecord>();
            (row.Name, row.Qty) = (name, qty);
        }
        space.CommitChanges();
        return model;
    }

    private sealed class CapturedIncrement
    {
        public int Increment { get; set; }
        public int Reads { get; private set; }

        public int Current
        {
            get
            {
                Reads++;
                return Increment;
            }
        }
    }

    [ConformanceFact]
    public void AProjectionReusesItsPlanAndBindsEachCallsOperands()
    {
        var model = Seed();
        var cache = model.StatementCache!;
        cache.Verify = true;
        using var space = Open(model);
        var input = new CapturedIncrement { Increment = 10 };
        var projection = space.Query<CacheRecord>().Where(row => row.Qty == 1)
            .Select(row => new { row.Name, Total = row.Qty + input.Current });

        Assert.Equal(("a", 11), One());
        Assert.Equal(1, input.Reads);
        var (hits, misses) = (cache.Hits, cache.Misses);
        input.Increment = 20;
        Assert.Equal(("a", 21), One());
        input.Increment = -5;
        Assert.Equal(("a", -4), One());
        Assert.Equal(3, input.Reads);
        Assert.Equal((hits + 2, misses), (cache.Hits, cache.Misses));

        var plan = Assert.IsType<QueryPlan>(Assert.Single(cache.Snapshot(StatementPartition.Queries)).Entry.Binding);
        var rebound = plan.Project([42])!.Expressions!;
        var arithmetic = Assert.Single(rebound.OfType<SpoArithmeticValueExpression>());
        Assert.Equal(42, Assert.IsType<SpoConstantValueExpression>(arithmetic.Right).Value);

        (string Name, int Total) One()
        {
            var result = Assert.Single(projection.ToList());
            return (result.Name, result.Total);
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACompoundCapturedOperandReadsItsGetterOncePerExecution(bool useQueryPlans)
    {
        var model = Seed(useQueryPlans);
        using var space = Open(model);
        var input = new CapturedIncrement { Increment = 10 };
        var query = space.Query<CacheRecord>().Where(row => row.Qty == 1)
            .Select(row => row.Qty + (input.Current + 1));

        Assert.Equal(12, query.Single());
        Assert.Equal(1, input.Reads);
        input.Increment = 20;
        Assert.Equal(22, query.Single());
        Assert.Equal(2, input.Reads);
    }

    [ConformanceFact]
    public void AComputedProjectionOutsideThePlanSubsetStillRunsAndIsCounted()
    {
        var model = Seed();
        using var space = Open(model);
        var cache = model.StatementCache!;
        var before = cache.Uncacheable;
        var query = space.Query<CacheRecord>().Where(row => row.Qty == 1).Select(row => row.Name.Trim());
        Assert.Equal("a", query.Single());
        Assert.Equal("a", query.Single());
        Assert.Equal(before + 2, cache.Uncacheable);
        Assert.Equal(0, cache.Count(StatementPartition.Queries));
    }

    [ConformanceFact]
    public void AGroupReusesItsPlanAndBindsCurrentRowAndGroupThresholds()
    {
        var model = Seed();
        using var space = Open(model);
        var cache = model.StatementCache!;
        cache.Verify = true;

        (int Qty, int Rows, int Total)[] Run(int minimumQty, int minimumRows) =>
            [.. space.Query<CacheRecord>().Where(row => row.Qty >= minimumQty)
                .GroupBy(row => row.Qty).Where(group => group.Count() >= minimumRows)
                .Select(group => new { Qty = group.Key, Rows = group.Count(), Total = group.Sum(row => row.Qty) })
                .OrderBy(row => row.Qty).ToList().Select(row => (row.Qty, row.Rows, row.Total))];

        Assert.Equal([(2, 2, 4), (3, 3, 9)], Run(1, 2));
        var (hits, misses) = (cache.Hits, cache.Misses);
        Assert.Equal([(3, 3, 9)], Run(3, 1));
        Assert.Equal([(1, 1, 1), (2, 2, 4), (3, 3, 9)], Run(1, 1));
        Assert.Equal((hits + 2, misses), (cache.Hits, cache.Misses));

        // The group count's SQL type is Int64 and its LINQ type is Int32. A promoted fractional threshold changes the operator,
        // so it must not reuse a plan bound to the whole-number threshold.
        double threshold = 2;
        var promoted = space.Query<CacheRecord>().GroupBy(row => row.Qty)
            .Where(group => group.Count() >= threshold).Select(group => group.Key).OrderBy(key => key);
        Assert.Equal([2, 3], promoted.ToList());
        threshold = 2.5;
        Assert.Equal([3], promoted.ToList());
        threshold = 2;
        Assert.Equal([2, 3], promoted.ToList());
    }

    [ConformanceFact]
    public void AReusedCursorPlanStillChecksTheCurrentQueryFingerprint()
    {
        var model = Seed();
        using var space = Open(model);
        var cache = model.StatementCache!;
        cache.Verify = true;
        var minimum = 1;
        var query = space.Query<CacheRecord>().Where(row => row.Qty >= minimum).OrderBy(row => row.Name);
        var first = query.ToPageAfter(null, 2);
        Assert.Equal(["a", "b"], first.Items.Select(row => row.Name));
        Assert.NotNull(first.NextCursor);

        var hits = cache.Hits;
        minimum = 2;
        Assert.Throws<SpoCursorException>(() => query.ToPageAfter(first.NextCursor, 2));
        Assert.Equal(hits + 1, cache.Hits);

        minimum = 1;
        var second = query.ToPageAfter(first.NextCursor, 2);
        Assert.Equal(["c", "d"], second.Items.Select(row => row.Name));
        Assert.Equal(hits + 2, cache.Hits);
        Assert.NotNull(second.NextCursor);
        Assert.Equal(["e", "f"], query.ToPageAfter(second.NextCursor, 2).Items.Select(row => row.Name));
        Assert.Equal(hits + 3, cache.Hits);
    }
}
