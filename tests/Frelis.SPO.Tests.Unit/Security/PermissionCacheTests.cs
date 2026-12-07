using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Security;

// The bounded cache of compiled permission sets (card P1.F14.5): no database, sets made without rules.
public sealed class PermissionCacheTests
{
    private static readonly RuleModel Model = new(Array.Empty<EntityMetadata>());

    private static EffectivePermissions Set(params string[] operations) => EffectivePermissions.WithoutRules(Model, false, operations);

    private static PermissionKey Key(Guid tenant, string user, long version = 1, string roles = "") => new(tenant, user, null, version, null, roles);

    // An external identity with a random role set, as a flood of sign-ins with made-up role claims would bring.
    private static PermissionKey RandomExternalKey(Random random, Guid tenant)
    {
        var names = Enumerable.Range(0, random.Next(1, 6)).Select(_ => "role" + random.Next(0, 1000).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new PermissionKey(tenant, "user" + random.Next(0, 50).ToString(System.Globalization.CultureInfo.InvariantCulture), null, random.Next(1, 4), null, PermissionKey.Of(names));
    }

    [Fact]
    public void ThousandsOfRandomRoleSetsKeepTheCacheWithinItsBound()
    {
        var cache = new PermissionCache(64);
        var random = new Random(4711);
        var tenant = Guid.CreateVersion7();
        for (var i = 0; i < 5000; i++)
        {
            var key = RandomExternalKey(random, tenant);
            if (!cache.TryGet(key, out _))
                cache.Add(key, Set());
            Assert.InRange(cache.Count, 1, cache.Capacity);
        }
        Assert.Equal(64, cache.Count);
    }

    [Fact]
    public async Task ParallelAddsNeverOvershootTheBound()
    {
        var cache = new PermissionCache(100);
        var tenant = Guid.CreateVersion7();
        var overshoot = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            var random = new Random(worker);
            for (var i = 0; i < 4000; i++)
            {
                var key = RandomExternalKey(random, tenant);
                if (!cache.TryGet(key, out _))
                    cache.Add(key, Set());
                if (cache.Count > cache.Capacity)
                    Interlocked.Increment(ref overshoot);
            }
        })));
        Assert.Equal(0, overshoot);
        Assert.InRange(cache.Count, 1, cache.Capacity);
    }

    [Fact]
    public async Task RacingAddsOfOneKeyKeepOneInstance()
    {
        var cache = new PermissionCache(16);
        var key = Key(Guid.CreateVersion7(), "u");
        using var start = new Barrier(16);
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            start.SignalAndWait();
            return cache.Add(key, Set());
        })));
        Assert.All(results, r => Assert.Same(results[0], r));
        Assert.True(cache.TryGet(key, out var held));
        Assert.Same(results[0], held);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void AnEntryHeldAcrossAnEvictionStaysValidAndUnchanged()
    {
        var cache = new PermissionCache(8);
        var tenant = Guid.CreateVersion7();
        var key = Key(tenant, "u");
        var held = cache.Add(key, Set("orders.approve"));

        cache.EvictTenant(tenant);
        // The next version of the rules is another key and another instance; the held one answers as before.
        var newer = cache.Add(Key(tenant, "u", version: 2), Set());

        Assert.False(cache.TryGet(key, out _));
        Assert.NotSame(held, newer);
        Assert.True(held.HasOperation("orders.approve"));
        Assert.False(held.Administrative);
        Assert.False(newer.HasOperation("orders.approve"));
    }

    [Fact]
    public void AnEntryHeldAcrossCapacityEvictionStaysValidAndUnchanged()
    {
        var cache = new PermissionCache(2);
        var tenant = Guid.CreateVersion7();
        var held = cache.Add(Key(tenant, "first"), Set("orders.approve"));
        for (var i = 0; i < 10; i++)
            cache.Add(Key(tenant, "other" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), Set());

        Assert.False(cache.TryGet(Key(tenant, "first"), out _));
        Assert.True(held.HasOperation("orders.approve"));
    }

    [Fact]
    public void TryGetHitsAddedKeysAndMissesOthers()
    {
        var cache = new PermissionCache(8);
        var tenant = Guid.CreateVersion7();
        var set = cache.Add(Key(tenant, "u", roles: PermissionKey.Of(["a", "b"])), Set());

        // The role set is part of the key, sorted: the same names in another order are the same entry, another set is not.
        Assert.True(cache.TryGet(Key(tenant, "u", roles: PermissionKey.Of(["b", "a"])), out var hit));
        Assert.Same(set, hit);
        Assert.False(cache.TryGet(Key(tenant, "u", roles: PermissionKey.Of(["a"])), out _));
        Assert.False(cache.TryGet(Key(tenant, "u", version: 2, roles: PermissionKey.Of(["a", "b"])), out _));
        Assert.False(cache.TryGet(Key(Guid.CreateVersion7(), "u", roles: PermissionKey.Of(["a", "b"])), out _));
    }

    [Fact]
    public void EvictingOneTenantLeavesTheOthers()
    {
        var cache = new PermissionCache(8);
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        cache.Add(Key(a, "u"), Set());
        cache.Add(Key(a, "v"), Set());
        var kept = cache.Add(Key(b, "u"), Set());

        cache.EvictTenant(a);

        Assert.Equal(1, cache.Count);
        Assert.False(cache.TryGet(Key(a, "u"), out _));
        Assert.False(cache.TryGet(Key(a, "v"), out _));
        Assert.True(cache.TryGet(Key(b, "u"), out var hit));
        Assert.Same(kept, hit);
        // Freed slots are used again before the clock evicts anything.
        cache.Add(Key(a, "w"), Set());
        Assert.True(cache.TryGet(Key(b, "u"), out _));
    }

    [Fact]
    public void AnEntryInUseSurvivesAFloodOfOneOffKeys()
    {
        var cache = new PermissionCache(16);
        var tenant = Guid.CreateVersion7();
        var hot = Key(tenant, "active");
        var set = cache.Add(hot, Set());
        for (var i = 0; i < 1000; i++)
        {
            Assert.True(cache.TryGet(hot, out _));
            cache.Add(Key(tenant, "once" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), Set());
        }
        Assert.True(cache.TryGet(hot, out var hit));
        Assert.Same(set, hit);
    }

    [Fact]
    public void ACapacityBelowOneIsRefused() => Assert.Throws<ArgumentOutOfRangeException>(() => new PermissionCache(0));
}
