using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>The key cache, the configuration provider and the chain's refusals that need no database (card P1.F16.3c, D-93).</summary>
public sealed class KeyCacheTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Other = new("bbbbbbbb-0000-0000-0000-00000000000b");

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }

    private static Clock NewClock() => new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));

    private static byte[] Key(int seed) => [.. Enumerable.Range(seed, 32).Select(i => (byte)i)];

    [Fact]
    public void ACachedKeyIsCopiedOutAndTheCopyIsTheCallersToChange()
    {
        using var cache = new KeyCache(NewClock(), TimeSpan.FromMinutes(5));
        var id = Guid.CreateVersion7();
        cache.Put(Tenant, id, Key(1), KeyKind.Person);

        var copy = new byte[32];
        Assert.True(cache.TryCopy(Tenant, id, copy, out var kind));
        Assert.Equal(Key(1), copy);
        Assert.Equal(KeyKind.Person, kind);
        Array.Clear(copy);

        Assert.Equal(Key(1), cache.Peek(Tenant, id));
        Assert.False(cache.TryCopy(Other, id, new byte[32]));
        Assert.False(cache.TryCopy(Tenant, Guid.CreateVersion7(), new byte[32]));
    }

    [Fact]
    public void AKeyThatExpiredIsZeroedAndGone()
    {
        var clock = NewClock();
        using var cache = new KeyCache(clock, TimeSpan.FromMinutes(2));
        var id = Guid.CreateVersion7();
        cache.Put(Tenant, id, Key(1));
        var held = cache.Peek(Tenant, id)!;

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(cache.TryCopy(Tenant, id, new byte[32]));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(cache.TryCopy(Tenant, id, new byte[32]));

        Assert.All(held, static b => Assert.Equal(0, b));
        Assert.Null(cache.Peek(Tenant, id));
        Assert.Equal(0, cache.Count(Tenant));
    }

    [Fact]
    public void AnIdleKeyIsDroppedWhenSomethingElseIsCached()
    {
        var clock = NewClock();
        using var cache = new KeyCache(clock, TimeSpan.FromMinutes(1));
        var idle = Guid.CreateVersion7();
        cache.Put(Tenant, idle, Key(1));
        var held = cache.Peek(Tenant, idle)!;
        cache.PutSlot(Tenant, KeyKind.Privacy, string.Empty, idle);

        clock.Advance(TimeSpan.FromMinutes(2));
        cache.Put(Other, Guid.CreateVersion7(), Key(2));

        Assert.All(held, static b => Assert.Equal(0, b));
        Assert.Equal(0, cache.Count(Tenant));
        Assert.False(cache.TryGetSlot(Tenant, KeyKind.Privacy, string.Empty, out _));
    }

    [Fact]
    public void ClearingATenantZeroesItsKeysAndItsVersionAndLeavesOthersAlone()
    {
        using var cache = new KeyCache(NewClock(), TimeSpan.FromMinutes(5));
        var id = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        cache.Put(Tenant, id, Key(1));
        cache.Put(Other, otherId, Key(2));
        cache.SetVersion(Tenant, 4);
        var held = cache.Peek(Tenant, id)!;

        cache.Clear(Tenant);

        Assert.All(held, static b => Assert.Equal(0, b));
        Assert.False(cache.TryCopy(Tenant, id, new byte[32]));
        Assert.False(cache.TryGetVersion(Tenant, out _, out _));
        Assert.True(cache.TryCopy(Other, otherId, new byte[32]));
    }

    [Fact]
    public void DisposingTheCacheZeroesEveryKey()
    {
        var cache = new KeyCache(NewClock(), TimeSpan.FromMinutes(5));
        cache.Put(Tenant, Guid.CreateVersion7(), Key(1));
        cache.Put(Other, KeyCache.RootId, Key(2));
        var held = new[] { cache.Peek(Other, KeyCache.RootId)! };

        cache.Dispose();

        Assert.All(held[0], static b => Assert.Equal(0, b));
        Assert.Throws<ObjectDisposedException>(() => cache.Put(Tenant, Guid.CreateVersion7(), Key(3)));
    }

    [Fact]
    public void TheVersionRemembersWhenItWasLastCompared()
    {
        var clock = NewClock();
        using var cache = new KeyCache(clock, TimeSpan.FromMinutes(5));
        Assert.False(cache.TryGetVersion(Tenant, out _, out _));

        cache.SetVersion(Tenant, 7);
        var first = cache.Now();
        clock.Advance(TimeSpan.FromSeconds(20));

        Assert.True(cache.TryGetVersion(Tenant, out var version, out var checkedAt));
        Assert.Equal((7L, first), (version, checkedAt));
        Assert.Equal(TimeSpan.FromSeconds(20), cache.Elapsed(checkedAt));
    }

    [Fact]
    public async Task ARootKeyFromConfigurationIsReadAtEveryUseAndAnythingUnreadableIsNone()
    {
        var text = Convert.ToBase64String(Key(1));
        var lookups = 0;
        var provider = SpoTenantKeys.FromConfiguration(tenant =>
        {
            lookups++;
            return tenant == Tenant ? text : tenant == Other ? "not base64!" : tenant == Guid.Empty ? Convert.ToBase64String(Key(1)[..31]) : null;
        });

        Assert.Equal(Key(1), provider.GetRootKey(Tenant));
        Assert.Equal(Key(1), await provider.GetRootKeyAsync(Tenant));
        // Another call gives another array: the caller may clear its own.
        Assert.NotSame(provider.GetRootKey(Tenant), provider.GetRootKey(Tenant));
        Assert.Null(provider.GetRootKey(Other));
        Assert.Null(provider.GetRootKey(Guid.Empty));
        Assert.Null(provider.GetRootKey(Guid.CreateVersion7()));
        Assert.Equal(7, lookups);
        Assert.Throws<ArgumentNullException>(() => SpoTenantKeys.FromConfiguration(null!));
    }

    [Fact]
    public void AServerKeyOfTheWrongLengthIsRefusedWithoutShowingIt()
    {
        var failure = Assert.Throws<ArgumentException>(() => SpoTenantKeys.StoredInDatabase(new byte[31]));
        Assert.DoesNotContain("31", failure.Message, StringComparison.Ordinal);
        Assert.NotNull(SpoTenantKeys.StoredInDatabase());
        Assert.NotNull(SpoTenantKeys.StoredInDatabase(new byte[32]));
    }

    [Fact]
    public async Task ASyncCallInABrowserHostIsRefusedBeforeAnythingIsAskedOrRead()
    {
        var chain = new KeyChain(SpoTenantKeys.FromConfiguration(static _ => null), KeyTable.Table("x_", new SpoStorageFormats(), 63),
            TenantKeyTable.Table("x_", new SpoStorageFormats()), TimeProvider.System, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), refuseSync: true);
        using var scope = new KeyScope(Tenant);

        var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            chain.GetActiveKeyAsync(false, null!, null!, null!, scope, Tenant, KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty), CancellationToken.None).AsTask());
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, failure.Code);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => chain.GetKeyAsync(false, null!, Tenant, Guid.CreateVersion7(), CancellationToken.None).AsTask());
    }

    [Fact]
    public void KeysDroppedInOneChainAreDroppedInEveryChainOfTheModel()
    {
        using var shared = new KeyChain(SpoTenantKeys.FromConfiguration(static _ => null), KeyTable.Table("x_", new SpoStorageFormats(), 63),
            TenantKeyTable.Table("x_", new SpoStorageFormats()), TimeProvider.System, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));
        using var first = shared.Isolated();
        using var second = shared.Isolated();
        KeyChain[] chains = [shared, first, second];
        var id = Guid.CreateVersion7();
        foreach (var dropping in chains)
        {
            foreach (var chain in chains)
            {
                chain.Cache.Put(Tenant, id, Key(1));
                chain.Cache.Put(Other, id, Key(2));
            }
            dropping.Evict(Tenant);
            Assert.All(chains, chain => Assert.Null(chain.Cache.Peek(Tenant, id)));
            Assert.All(chains, chain => Assert.NotNull(chain.Cache.Peek(Other, id)));
        }
    }

    [Fact]
    public void TheOptionsOfTheLayerRefuseNonsense()
    {
        var options = new Frelis.SPO.Core.Model.SpoDataLayerOptions();
        var provider = SpoTenantKeys.FromConfiguration(static _ => null);

        Assert.Throws<ArgumentNullException>(() => options.UseTenantKeys(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.UseTenantKeys(provider, TimeSpan.FromMilliseconds(10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.UseTenantKeys(provider, TimeSpan.FromDays(2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.UseTenantKeys(provider, null, TimeSpan.FromSeconds(-1)));
        options.UseTenantKeys(provider, TimeSpan.FromMinutes(1), TimeSpan.Zero);
    }
}
