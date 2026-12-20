namespace Frelis.SPO.Core.Sql;

/// <summary>The two partitions of the statement cache (card P1.F6b.1).</summary>
internal enum StatementPartition
{
    /// <summary>Statements by key: get-by-key.</summary>
    Statements = 0,

    /// <summary>Queries: the simple filters of step F6b and the shapes step F6 adds.</summary>
    Queries = 1,
}

/// <summary>
/// The statement cache of one data layer (D-118 (2), card P1.F6b.1): sharded, bounded, with least-recently-used eviction per shard and two
/// partitions. A hit needs equal key bytes; entries are immutable.
/// </summary>
/// <remarks>
/// <para>
/// Bound: each partition holds at most <c>capacity</c> shapes (rounded up to a multiple of the shard count), whatever the number of
/// distinct shapes asked for. Eviction takes the entry least recently used in the shard that is full, so the cache is exactly LRU per shard
/// and approximately LRU as a whole. The cache never fails a caller: a shape that cannot be keyed is counted with
/// <see cref="NoteUncacheable"/> and the caller renders as before.
/// </para>
/// <para>
/// <b>Verify mode</b> (<see cref="Verify"/>, tests only): on a hit <see cref="GetOrAdd"/> also renders the statement cold and compares
/// it with the entry, so a key that misses an input fails loudly in any test that happens to hit it.
/// </para>
/// </remarks>
internal sealed class SpoStatementCache
{
    private const int ShardCount = 16;

    private sealed class Shard(int capacity)
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<StatementShapeKey, LinkedListNode<(StatementShapeKey Key, StatementCacheEntry Entry)>> Map = new();
        public readonly LinkedList<(StatementShapeKey Key, StatementCacheEntry Entry)> Recent = new(); // most recent first
        public readonly int Capacity = capacity;
    }

    private readonly Shard[][] shards;
    private long hits;
    private long misses;
    private long uncacheable;
    private long evictions;
    private long renderedCold;
    private long renderedWarm;

    /// <summary>Whether a cache made from now on checks every hit against a cold rendering. Set by the test fixtures; never in production.</summary>
    internal static volatile bool VerifyHits;

    /// <summary>Whether this cache checks every hit against a cold rendering; taken from <see cref="VerifyHits"/> when the cache is made.</summary>
    internal bool Verify { get; set; } = VerifyHits;

    public SpoStatementCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        var perShard = (capacity + ShardCount - 1) / ShardCount;
        shards = [[.. Enumerable.Range(0, ShardCount).Select(_ => new Shard(perShard))], [.. Enumerable.Range(0, ShardCount).Select(_ => new Shard(perShard))]];
    }

    /// <summary>The bound the cache was made with (per partition).</summary>
    public int Capacity { get; }

    public long Hits => Interlocked.Read(ref hits);

    public long Misses => Interlocked.Read(ref misses);

    /// <summary>Shapes that could not be keyed or were refused; the caller rendered them as before.</summary>
    public long Uncacheable => Interlocked.Read(ref uncacheable);

    /// <summary>Statements of cached plans that were rendered (card P1.F6.15): the first of each shape, and any a template did not fit.</summary>
    public long RenderedCold => Interlocked.Read(ref renderedCold);

    /// <summary>Statements of cached plans that came from the plan's SQL template, with no rendering.</summary>
    public long RenderedWarm => Interlocked.Read(ref renderedWarm);

    /// <summary>Counts one statement of a cached plan, rendered or served from its template.</summary>
    public void NoteRender(bool warm)
    {
        if (warm)
            Interlocked.Increment(ref renderedWarm);
        else
            Interlocked.Increment(ref renderedCold);
    }

    public long Evictions => Interlocked.Read(ref evictions);

    /// <summary>The number of shapes held in a partition.</summary>
    public int Count(StatementPartition partition)
    {
        var total = 0;
        foreach (var shard in shards[(int)partition])
            lock (shard.Gate)
                total += shard.Map.Count;
        return total;
    }

    /// <summary>A snapshot for tests verifying what the cache retains.</summary>
    internal IReadOnlyList<(StatementShapeKey Key, StatementCacheEntry Entry)> Snapshot(StatementPartition partition)
    {
        var entries = new List<(StatementShapeKey, StatementCacheEntry)>();
        foreach (var shard in shards[(int)partition])
            lock (shard.Gate)
                entries.AddRange(shard.Recent);
        return entries;
    }

    /// <summary>Counts a shape the caller could not key safely.</summary>
    public void NoteUncacheable()
    {
        Interlocked.Increment(ref uncacheable);
        Diagnostics.SpoMetrics.CacheUncacheable.Add(1); // card P1.F23.3: no tags, one check while nobody listens
    }

    /// <summary>The entry of <paramref name="key"/>, or null (counted as a miss).</summary>
    public StatementCacheEntry? TryGet(StatementPartition partition, StatementShapeKey key)
    {
        var shard = ShardOf(partition, key);
        lock (shard.Gate)
        {
            if (shard.Map.TryGetValue(key, out var node))
            {
                shard.Recent.Remove(node);
                shard.Recent.AddFirst(node);
                Interlocked.Increment(ref hits);
                Diagnostics.SpoMetrics.CacheHits.Add(1);
                return node.Value.Entry;
            }
        }
        Interlocked.Increment(ref misses);
        Diagnostics.SpoMetrics.CacheMisses.Add(1);
        return null;
    }

    /// <summary>
    /// Stores <paramref name="entry"/> under <paramref name="key"/> and returns the entry the cache holds: the one already there when
    /// another caller was first.
    /// </summary>
    public StatementCacheEntry Add(StatementPartition partition, StatementShapeKey key, StatementCacheEntry entry)
    {
        var shard = ShardOf(partition, key);
        lock (shard.Gate)
        {
            if (shard.Map.TryGetValue(key, out var existing))
                return existing.Value.Entry;
            if (shard.Map.Count >= shard.Capacity && shard.Recent.Last is { } oldest)
            {
                shard.Recent.RemoveLast();
                shard.Map.Remove(oldest.Value.Key);
                Interlocked.Increment(ref evictions);
                Diagnostics.SpoMetrics.CacheEvictions.Add(1);
            }
            shard.Map[key] = shard.Recent.AddFirst((key, entry));
            return entry;
        }
    }

    /// <summary>
    /// The entry of <paramref name="key"/>, rendered and stored by <paramref name="render"/> on a miss. In verify mode a hit renders cold as well and
    /// throws <see cref="StatementCacheMismatchException"/> when the statement differs from the entry.
    /// </summary>
    public StatementCacheEntry GetOrAdd(StatementPartition partition, StatementShapeKey key, Func<StatementCacheEntry> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        if (TryGet(partition, key) is { } hit)
        {
            if (Verify && !hit.SameStatementAs(render()))
                throw new StatementCacheMismatchException();
            return hit;
        }
        return Add(partition, key, render());
    }

    /// <summary>
    /// <see cref="GetOrAdd(StatementPartition, StatementShapeKey, Func{StatementCacheEntry})"/> for a caller whose hot path must not allocate a
    /// closure: <paramref name="render"/> is a static function of <paramref name="state"/>.
    /// </summary>
    public StatementCacheEntry GetOrAdd<TState>(StatementPartition partition, StatementShapeKey key, TState state, Func<TState, StatementCacheEntry> render) =>
        GetOrAdd(partition, key, state, render, out _);

    /// <summary>The same, saying whether the entry was there already (<paramref name="found"/>).</summary>
    public StatementCacheEntry GetOrAdd<TState>(StatementPartition partition, StatementShapeKey key, TState state, Func<TState, StatementCacheEntry> render, out bool found)
    {
        ArgumentNullException.ThrowIfNull(render);
        found = false;
        if (TryGet(partition, key) is { } hit)
        {
            found = true;
            if (Verify && !hit.SameStatementAs(render(state)))
                throw new StatementCacheMismatchException();
            return hit;
        }
        return Add(partition, key, render(state));
    }

    /// <summary>Drops every entry of both partitions (a migration run); the counters stay.</summary>
    public void Clear()
    {
        foreach (var partition in shards)
            foreach (var shard in partition)
                lock (shard.Gate)
                {
                    shard.Map.Clear();
                    shard.Recent.Clear();
                }
    }

    private Shard ShardOf(StatementPartition partition, StatementShapeKey key) =>
        shards[(int)partition][(int)((uint)key.GetHashCode() % ShardCount)];
}

/// <summary>Verify mode found a cached statement that differs from the one rendered cold: the key missed an input. Never thrown outside tests.</summary>
internal sealed class StatementCacheMismatchException() : InvalidOperationException("A cached statement differs from the statement rendered cold: its shape key misses an input.");
