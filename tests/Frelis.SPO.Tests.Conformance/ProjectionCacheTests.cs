using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("4f8a2c17-9d3e-4b60-8a51-e7c0b2d9f313")]
public partial class WideRecord : SPOBaseObject
{
    [SpoField(1)] public int C0 { get => field; set => SetPropertyValue(nameof(C0), ref field, value); }
    [SpoField(2)] public int C1 { get => field; set => SetPropertyValue(nameof(C1), ref field, value); }
    [SpoField(3)] public int C2 { get => field; set => SetPropertyValue(nameof(C2), ref field, value); }
    [SpoField(4)] public int C3 { get => field; set => SetPropertyValue(nameof(C3), ref field, value); }
    [SpoField(5)] public int C4 { get => field; set => SetPropertyValue(nameof(C4), ref field, value); }
    [SpoField(6)] public int C5 { get => field; set => SetPropertyValue(nameof(C5), ref field, value); }
    [SpoField(7)] public int C6 { get => field; set => SetPropertyValue(nameof(C6), ref field, value); }
    [SpoField(8)] public int C7 { get => field; set => SetPropertyValue(nameof(C7), ref field, value); }
    [SpoField(9)] public int C8 { get => field; set => SetPropertyValue(nameof(C8), ref field, value); }
    [SpoField(10)] public int C9 { get => field; set => SetPropertyValue(nameof(C9), ref field, value); }
    [SpoField(11)] public int C10 { get => field; set => SetPropertyValue(nameof(C10), ref field, value); }
    [SpoField(12)] public int C11 { get => field; set => SetPropertyValue(nameof(C11), ref field, value); }
    [SpoField(13)] public int C12 { get => field; set => SetPropertyValue(nameof(C12), ref field, value); }
    [SpoField(14)] public int C13 { get => field; set => SetPropertyValue(nameof(C13), ref field, value); }
    [SpoField(15)] public int C14 { get => field; set => SetPropertyValue(nameof(C14), ref field, value); }
    [SpoField(16)] public int C15 { get => field; set => SetPropertyValue(nameof(C15), ref field, value); }
    [SpoField(17)] public int C16 { get => field; set => SetPropertyValue(nameof(C16), ref field, value); }
    [SpoField(18)] public int C17 { get => field; set => SetPropertyValue(nameof(C17), ref field, value); }
    [SpoField(19)] public int C18 { get => field; set => SetPropertyValue(nameof(C18), ref field, value); }
    [SpoField(20)] public int C19 { get => field; set => SetPropertyValue(nameof(C19), ref field, value); }
}

public sealed record WidePair(int A, int B);

public sealed class WideModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WideRecord.SpoMetadata];
}

public sealed record CacheRow(string Name, int Qty);

[SpoEntity("4f8a2c17-9d3e-4b60-8a51-e7c0b2d9f314")]
public partial class CacheRecord : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
}

public sealed class CacheModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CacheRecord.SpoMetadata];
}

// The projection is compiled once per shape and kept per entity; captured values are read per run (S-35).
public abstract class ProjectionCacheTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private SpoModel? _model;

    // The model of the latest Open: the cache under test belongs to the model the ObjectSpace runs on (a remote ObjectSpace's is the client's).
    private ISpoObjectSpace Open<TModule>(bool useQueryPlans = true) where TModule : ISpoModule, new()
    {
        var definition = new SpoModelBuilder().AddModule<TModule>().Define();
        _model = useQueryPlans ? definition.Bind(NewProvider())
            : definition.Bind(NewProvider(), definition.Options with { StatementCacheSize = 0 });
        return _model.OpenObjectSpace(Db);
    }

    private static ProjectionCache CacheOf(ISpoObjectSpace space, Type entity) => ((SpoObjectSpace)space).Model.FindEntity(entity)!.Projections;

    [ConformanceFact]
    public void TheSecondRunOfTheSameShapeCompilesNothing()
    {
        using (var seed = Open<CacheModule>())
        {
            var cacheRecord = seed.CreateObject<CacheRecord>();
            cacheRecord.Name = "a";
            cacheRecord.Qty = 1;
            seed.CommitChanges();
        }

        using var space = Open<CacheModule>();
        var cache = CacheOf(space, typeof(CacheRecord));
        var first = space.Query<CacheRecord>().Select(x => new CacheRow(x.Name, x.Qty)).ToList();
        var afterFirst = cache.Compiles;
        var second = space.Query<CacheRecord>().Select(x => new CacheRow(x.Name, x.Qty)).ToList();

        Assert.Equal(first, second);
        Assert.Equal(1, afterFirst);
        Assert.Equal(afterFirst, cache.Compiles);
    }

    [ConformanceFact]
    public void OneShapeWithTwoCapturedValuesReturnsTheRightRowsEachTime()
    {
        using (var seed = Open<CacheModule>())
        {
            var cacheRecord2 = seed.CreateObject<CacheRecord>();
            cacheRecord2.Name = "low";
            cacheRecord2.Qty = 1;
            var cacheRecord3 = seed.CreateObject<CacheRecord>();
            cacheRecord3.Name = "mid";
            cacheRecord3.Qty = 5;
            var cacheRecord = seed.CreateObject<CacheRecord>();
            cacheRecord.Name = "high";
            cacheRecord.Qty = 9;
            seed.CommitChanges();
        }

        using var space = Open<CacheModule>();
        var cache = CacheOf(space, typeof(CacheRecord));
        var threshold = 3;
        var above = space.Query<CacheRecord>().Where(x => x.Qty > threshold).Select(x => new CacheRow(x.Name, x.Qty)).ToList();
        var compiled = cache.Compiles;

        threshold = 7;
        var later = space.Query<CacheRecord>().Where(x => x.Qty > threshold).Select(x => new CacheRow(x.Name, x.Qty)).ToList();

        Assert.Equal(new[] { "high", "mid" }, above.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "high" }, later.Select(r => r.Name));
        Assert.Equal(compiled, cache.Compiles);
    }

    [ConformanceFact]
    public void ACapturedFieldOfAClosureIsReadPerRun()
    {
        using (var seed = Open<CacheModule>())
        {
            var cacheRecord = seed.CreateObject<CacheRecord>();
            cacheRecord.Name = "first";
            cacheRecord.Qty = 1;
            var cacheRecord2 = seed.CreateObject<CacheRecord>();
            cacheRecord2.Name = "second";
            cacheRecord2.Qty = 2;
            seed.CommitChanges();
        }

        using var space = Open<CacheModule>();
        var closure = new Captured { Wanted = "first" };
        Assert.Equal("first", space.Query<CacheRecord>().Where(x => x.Name == closure.Wanted).Single().Name);
        closure.Wanted = "second";
        Assert.Equal("second", space.Query<CacheRecord>().Where(x => x.Name == closure.Wanted).Single().Name);
    }

    private sealed class Captured
    {
        public string Wanted { get; set; } = "";
    }

    // 400 shapes: a pair of two of the twenty columns. The cache keeps 256; the rest compile on every run, and are still right.
    [ConformanceFact]
    public void TheCacheIsBoundedAndShapesPastItAreStillRight()
    {
        using (var seed = Open<WideModule>())
        {
            var row = seed.CreateObject<WideRecord>();
            for (var i = 0; i < 20; i++)
                typeof(WideRecord).GetProperty("C" + i)!.SetValue(row, i);
            seed.CommitChanges();
        }

        // Measure the independent selector cache's limit without the layer's whole-query plan cache.
        using var space = Open<WideModule>(useQueryPlans: false);
        var cache = CacheOf(space, typeof(WideRecord));
        var shapes = Enumerable.Range(0, 20).SelectMany(a => Enumerable.Range(0, 20).Select(b => (a, b))).ToList();

        foreach (var (a, b) in shapes)
            Assert.Equal(new WidePair(a, b), PairOf(space, a, b));
        Assert.Equal(400, cache.Compiles);

        foreach (var (a, b) in shapes)
            Assert.Equal(new WidePair(a, b), PairOf(space, a, b));
        Assert.Equal(400 + (400 - ProjectionCache.Capacity), cache.Compiles);
    }

    private static WidePair PairOf(ISpoObjectSpace space, int a, int b)
    {
        var source = space.Query<WideRecord>();
        var parameter = Expression.Parameter(typeof(WideRecord), "x");
        var body = Expression.New(typeof(WidePair).GetConstructors().Single(),
            Expression.Property(parameter, "C" + a), Expression.Property(parameter, "C" + b));
        var lambda = Expression.Lambda<Func<WideRecord, WidePair>>(body, parameter);
        var select = typeof(Queryable).GetMethods()
            .Single(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(typeof(WideRecord), typeof(WidePair));
        var call = Expression.Call(select, source.Expression, Expression.Quote(lambda));
        return source.Provider.CreateQuery<WidePair>(call).Single();
    }

    [ConformanceFact]
    public void ConcurrentRunsOfOneShapeAllReturnTheRightRows()
    {
        using (var seed = Open<CacheModule>())
        {
            for (var i = 0; i < 20; i++)
                {
                    var cacheRecord = seed.CreateObject<CacheRecord>();
                    cacheRecord.Name = "n" + i;
                    cacheRecord.Qty = i;
                }
            seed.CommitChanges();
        }

        using var probe = Open<CacheModule>(); // the model the spaces below open from; each of them opens its own connection
        var cache = CacheOf(probe, typeof(CacheRecord));
        var expected = Enumerable.Range(0, 20).Select(i => new CacheRow("n" + i, i)).OrderBy(r => r.Qty).ToList();
        var results = new List<List<CacheRow>>();
        // An ObjectSpace serves one caller at a time, so each thread opens its own, all from the model that owns the cache.
        // Eight at a time: a remote space's synchronous read blocks a pool thread (the server's answer comes from another), and 32 of them starved the
        // pool and held 64 connections at once, so unrelated tests of the run timed out on PostgreSQL.
        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ =>
        {
            using var space = _model!.OpenObjectSpace(Db);
            var rows = space.Query<CacheRecord>().OrderBy(x => x.Qty).Select(x => new CacheRow(x.Name, x.Qty)).ToList();
            lock (results)
                results.Add(rows);
        });

        Assert.All(results, rows => Assert.Equal(expected, rows));
        Assert.InRange(cache.Compiles, 1, 32);
    }
}
