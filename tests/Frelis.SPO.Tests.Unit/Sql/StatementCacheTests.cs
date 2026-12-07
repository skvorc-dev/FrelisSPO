using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

public sealed class StatementCacheTests
{
    private static StatementShapeKey Key(int n) =>
        new StatementShapeKeyBuilder().Operation(StatementOperation.SelectWhere).Text("shape-" + n).TryBuild(out var key) ? key : throw new InvalidOperationException();

    private static StatementCacheEntry Entry(string sql) => new(sql, [new StatementParameter("@p0", SpoStorageType.Int64, false)]);

    [Fact]
    public void EqualShapesShareOneEntryAndTheCountersCountHitsAndMisses()
    {
        var cache = new SpoStatementCache(64);
        var renders = 0;
        StatementCacheEntry Render()
        {
            renders++;
            return Entry("select 1");
        }

        var first = cache.GetOrAdd(StatementPartition.Statements, Key(1), Render);
        var second = cache.GetOrAdd(StatementPartition.Statements, Key(1), Render);
        cache.GetOrAdd(StatementPartition.Statements, Key(2), Render);

        Assert.Same(first, second);
        Assert.Equal(2, renders);
        Assert.Equal((1L, 2L), (cache.Hits, cache.Misses));
    }

    [Fact]
    public void ThePartitionsAreSeparate()
    {
        var cache = new SpoStatementCache(64);
        cache.Add(StatementPartition.Statements, Key(1), Entry("a"));

        Assert.Null(cache.TryGet(StatementPartition.Queries, Key(1)));
        Assert.NotNull(cache.TryGet(StatementPartition.Statements, Key(1)));
        Assert.Equal(1, cache.Count(StatementPartition.Statements));
        Assert.Equal(0, cache.Count(StatementPartition.Queries));
    }

    [Fact]
    public void EqualHashesWithDifferentBytesAreNoHit()
    {
        var cache = new SpoStatementCache(64);
        var one = Key(1).WithHash(42);
        var other = Key(2).WithHash(42);
        cache.Add(StatementPartition.Queries, one, Entry("one"));

        Assert.Equal(one.GetHashCode(), other.GetHashCode());
        Assert.Null(cache.TryGet(StatementPartition.Queries, other));
        Assert.Equal("one", cache.TryGet(StatementPartition.Queries, one)!.Sql);
        // Both live side by side under the same hash.
        cache.Add(StatementPartition.Queries, other, Entry("two"));
        Assert.Equal("two", cache.TryGet(StatementPartition.Queries, other)!.Sql);
        Assert.Equal("one", cache.TryGet(StatementPartition.Queries, one)!.Sql);
    }

    [Fact]
    public void TheBoundHoldsUnderTenThousandDistinctShapesAndTheOldestGoFirst()
    {
        var cache = new SpoStatementCache(1_024);
        for (var i = 0; i < 10_000; i++)
            cache.Add(StatementPartition.Statements, Key(i), Entry("s" + i));

        Assert.True(cache.Count(StatementPartition.Statements) <= 1_024);
        Assert.True(cache.Evictions >= 10_000 - 1_024);
        Assert.NotNull(cache.TryGet(StatementPartition.Statements, Key(9_999))); // the newest is still there
    }

    [Fact]
    public void ARecentlyUsedEntryOutlivesOlderOnes()
    {
        var cache = new SpoStatementCache(64); // four places per shard
        var kept = Key(0);
        cache.Add(StatementPartition.Statements, kept, Entry("kept"));
        for (var i = 1; i < 2_000; i++)
        {
            cache.TryGet(StatementPartition.Statements, kept);
            cache.Add(StatementPartition.Statements, Key(i), Entry("x" + i));
        }

        Assert.NotNull(cache.TryGet(StatementPartition.Statements, kept));
    }

    [Fact]
    public void ConcurrentReadersAndWritersDoNotCorruptTheCache()
    {
        var cache = new SpoStatementCache(256);
        var failures = 0;
        Parallel.For(0, 8, worker =>
        {
            var random = new Random(1_000 + worker); // fixed seeds
            for (var i = 0; i < 20_000; i++)
            {
                var n = random.Next(0, 2_000);
                var entry = cache.GetOrAdd(n % 2 == 0 ? StatementPartition.Statements : StatementPartition.Queries, Key(n), () => Entry("s" + n));
                if (entry.Sql != "s" + n)
                    Interlocked.Increment(ref failures);
                if (i % 5_000 == 0)
                    cache.Clear();
            }
        });

        Assert.Equal(0, failures);
        Assert.True(cache.Count(StatementPartition.Statements) <= 256);
        Assert.True(cache.Count(StatementPartition.Queries) <= 256);
    }

    [Fact]
    public void ClearDropsEveryEntryButKeepsTheCounters()
    {
        var cache = new SpoStatementCache(64);
        cache.Add(StatementPartition.Statements, Key(1), Entry("a"));
        cache.TryGet(StatementPartition.Statements, Key(1));
        cache.NoteUncacheable();

        cache.Clear();

        Assert.Equal(0, cache.Count(StatementPartition.Statements));
        Assert.Null(cache.TryGet(StatementPartition.Statements, Key(1)));
        Assert.Equal((1L, 1L), (cache.Hits, cache.Uncacheable));
    }

    [Fact]
    public void VerifyModeThrowsOnTheNextHitOfAPlantedWrongEntry()
    {
        var cache = new SpoStatementCache(64);
        cache.Add(StatementPartition.Statements, Key(1), Entry("select wrong")); // planted: the cold rendering is another statement
        cache.Verify = true;
        {
            Assert.Throws<StatementCacheMismatchException>(() => cache.GetOrAdd(StatementPartition.Statements, Key(1), () => Entry("select right")));
            // A matching entry passes, and a different parameter type is a difference too.
            cache.Add(StatementPartition.Statements, Key(2), Entry("same"));
            cache.GetOrAdd(StatementPartition.Statements, Key(2), () => Entry("same"));
            Assert.Throws<StatementCacheMismatchException>(() =>
                cache.GetOrAdd(StatementPartition.Statements, Key(2), () => new StatementCacheEntry("same", [new StatementParameter("@p0", SpoStorageType.String, false)])));
        }
        cache.Verify = false;
        // Switched off, the same wrong entry is simply returned.
        Assert.Equal("select wrong", cache.GetOrAdd(StatementPartition.Statements, Key(1), () => Entry("select right")).Sql);
    }

    [Fact]
    public void ACapacityOfZeroOrLessIsRefused() => Assert.Throws<ArgumentOutOfRangeException>(() => new SpoStatementCache(0));
}
