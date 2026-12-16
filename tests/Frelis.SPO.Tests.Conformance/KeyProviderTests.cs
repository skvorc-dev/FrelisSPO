using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000d01")]
public partial class KpItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class KpModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [KpItem.SpoMetadata];
}

/// <summary>
/// The providers of tenant root keys, the key chain, its cache and its invalidation (card P1.F16.3c, D-93) on every provider. The model asks for
/// the key table itself, since a model with a protected field does not activate yet.
/// </summary>
public abstract class KeyProviderTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-0000-0000-00000000000b");
    private static readonly Guid Company = new("cccccccc-0000-0000-0000-00000000000c");

    private static byte[] Root(int seed) => [.. Enumerable.Range(seed, 32).Select(i => (byte)i)];

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }

    /// <summary>A provider with a root per tenant that can fail, and counts its calls.</summary>
    private sealed class Roots : ISpoTenantKeyProvider
    {
        public Dictionary<Guid, byte[]?> ByTenant { get; } = [];

        public HashSet<Guid> Failing { get; } = [];

        public int Calls { get; private set; }

        public int SyncCalls { get; private set; }

        public byte[]? GetRootKey(Guid tenantId)
        {
            Calls++;
            SyncCalls++;
            return Get(tenantId);
        }

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(Get(tenantId));
        }

        private byte[]? Get(Guid tenantId) => Failing.Contains(tenantId)
            ? throw new TimeoutException("the key service did not answer")
            : ByTenant.GetValueOrDefault(tenantId) is { } root ? (byte[])root.Clone() : null;
    }

    private SpoModelBuilder Builder(ISpoTenantKeyProvider provider, Clock? clock = null, ISpoTrace? trace = null, TimeSpan? cacheTime = null, TimeSpan? interval = null)
    {
        var builder = new SpoModelBuilder().AddModule<KpModule>().UseTablePrefix("kp_").UseTenantMode().UseKeyTable()
            .UseTenantKeys(provider, cacheTime ?? TimeSpan.FromMinutes(5), interval ?? TimeSpan.FromSeconds(10));
        if (clock is not null)
            builder.UseTimeProvider(clock);
        if (trace is not null)
            builder.UseTrace(trace);
        return builder;
    }

    // A model whose schema exists, built on the provider's one database.
    private SpoModel Model(SpoModelBuilder builder)
    {
        var model = builder.Build(NewProvider());
        using (Space(model, TenantA))
        {
        }
        return model;
    }

    private ISpoObjectSpace Space(SpoModel model, Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));

    private static KeyStore.Slot Person(object? row = null) => KeyStore.Slot.Person(KpItem.SpoMetadata.Id, row ?? Guid.NewGuid(), Guid.Empty);

    private static readonly KeyStore.Slot Privacy = KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty);

    // One save: the key of a slot in its own transaction, committed; the scope published after the commit.
    private static async Task<UnwrappedKey> Active(ISpoObjectSpace space, KeyStore.Slot slot, bool async = true, bool publish = true)
    {
        using var scope = new KeyScope(((SpoObjectSpace)space).Context.TenantId ?? Guid.Empty);
        var key = await space.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)space).RunInBlockOnKeyChainAsync(
            (chain, connection, transaction, savepoint, tenant, ct) =>
                chain.GetActiveKeyAsync(async, connection, transaction, savepoint, scope, tenant, slot, ct).AsTask(), CancellationToken.None));
        if (publish)
            scope.Publish(((SpoObjectSpace)space).TenantKeyChain!);
        return key;
    }

    private static Task<UnwrappedKey> ById(ISpoObjectSpace space, Guid keyId, bool async = true) => ((SpoObjectSpace)space).RunOnKeyChainAsync(
        (chain, connection, tenant, ct) => chain.GetKeyAsync(async, connection, tenant, keyId, ct).AsTask(), CancellationToken.None);

    private static Task<byte[]> CreateRoot(ISpoObjectSpace space) => space.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)space).RunInBlockOnKeyChainAsync(
        (chain, connection, transaction, savepoint, tenant, ct) => chain.CreateRootAsync(true, connection, transaction, savepoint, tenant, ct).AsTask(), CancellationToken.None));

    private static Task<bool> Destroy(ISpoObjectSpace space, Guid keyId) => space.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)space).RunInBlockOnKeyChainAsync(
        (chain, connection, transaction, savepoint, tenant, ct) => chain.DestroyAsync(true, connection, transaction, savepoint, tenant, keyId, "erasure request", ct).AsTask(), CancellationToken.None));

    private long KeyRows(SpoModel model, Guid tenant)
    {
        using var connection = OpenConnection(model.Provider);
        return connection.Count(new SpoQuery(model.KeyTable!, new SpoComparisonPredicate(KeyTable.TenantId, SpoComparisonOperator.Equal, tenant), [], null, null));
    }

    private IReadOnlyList<object?>? TenantRow(SpoModel model, Guid tenant)
    {
        using var connection = OpenConnection(model.Provider);
        return connection.ReadRow(model.TenantKeyTable!, new SpoKeyValue(tenant));
    }

    private static async Task Save(ISpoObjectSpace space, string name)
    {
        space.CreateObject<KpItem>().Name = name;
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public void TheTenantKeyTableIsCreatedWithTheKeyTableAndBelongsToNoEntity()
    {
        var model = Model(Builder(new Roots()));

        Assert.Equal("kp_spo_tenant_keys", model.TenantKeyTable!.Name);
        Assert.Contains(TenantKeyTable.Stream, model.Streams);
        Assert.Contains("kp_spo_tenant_keys", Db.TableNames());
        Assert.Equal(model.TenantKeyTable.Columns.Select(static c => c.Name), Db.ColumnNames("kp_spo_tenant_keys"));
        Assert.Equal([typeof(KpItem).FullName], model.Entities.Select(static e => e.ClrName));
    }

    [ConformanceFact]
    public async Task WhenTheProviderFailsForOneTenantItsProtectedKeysThrowAndEveryOtherTenantAndFieldWorks()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        roots.ByTenant[TenantB] = Root(50);
        roots.Failing.Add(TenantA);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        using var b = Space(model, TenantB);

        var failure = await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(a, Privacy));
        Assert.Equal((SpoTenantKeyUnavailableException.ErrorCode, TenantA), (failure.Code, failure.TenantId));
        Assert.IsType<TimeoutException>(failure.InnerException);
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(a, Person(), async: false));
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => ById(a, Guid.CreateVersion7()));

        // A's unprotected fields and all of B's work.
        await Save(a, "plain value of A");
        var key = await Active(b, Privacy);
        await Save(b, "plain value of B");
        Assert.Equal(["plain value of A"], await a.Query<KpItem>().Select(i => i.Name).ToListAsync());
        Assert.Equal(7, key.Id.Version);
        Assert.Equal(0, KeyRows(model, TenantA));
        Assert.Equal(1, KeyRows(model, TenantB));

        // A returns later: its protected fields work again, nothing was cached from the failure.
        roots.Failing.Clear();
        Assert.NotNull(await Active(a, Privacy));
    }

    [ConformanceFact]
    public async Task AProviderThatReturnsNothingOrTheWrongLengthIsUnavailableToo()
    {
        var roots = new Roots();
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);

        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(a, Privacy));
        roots.ByTenant[TenantA] = new byte[31];
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(a, Privacy));
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(a, Privacy, async: false));
        Assert.Equal(0, KeyRows(model, TenantA));
    }

    [ConformanceFact]
    public async Task AWrongRootIsAMismatchAtTheTenantsFirstUseAndNothingIsReadOrWrittenUnderIt()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        var person = Person();
        var made = await Active(a, person);
        await Active(a, Privacy);
        Assert.Equal(2, KeyRows(model, TenantA));

        // A second instance whose provider gives another tenant's root: its first use fails, before it reads or writes anything.
        var wrong = new Roots();
        wrong.ByTenant[TenantA] = Root(90);
        var other = Model(Builder(wrong));
        using var b = Space(other, TenantA);
        var byActive = await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => Active(b, Person()));
        Assert.Equal((SpoTenantKeyMismatchException.ErrorCode, TenantA), (byActive.Code, byActive.TenantId));
        await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => ById(b, made.Id));
        await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => Active(b, person, async: false));
        Assert.Equal(2, KeyRows(model, TenantA));
        Assert.Equal(0, other.TenantKeys!.Cache.Count(TenantA));

        // The right root works for the same instance once the provider has it; the wrong one was never kept.
        wrong.ByTenant[TenantA] = Root(1);
        Assert.Equal(made.Id, (await Active(b, person)).Id);
    }

    [ConformanceFact]
    public async Task ACompanyKeyAndTheKeysUnderItAreUnwrappedThroughTheRoot()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);

        var owned = await Active(a, KeyStore.Slot.Person(KpItem.SpoMetadata.Id, Guid.NewGuid(), Company));
        var free = await Active(a, Person());
        var purpose = await Active(a, KeyStore.Slot.Purpose(KeyKind.Search, Company));

        Assert.All(new[] { owned, free, purpose }, key => Assert.Equal(32, key.Key.Length));
        Assert.NotEqual(owned.Key, free.Key);
        // A cold instance reads them by id: the company key is the parent it has to unwrap first.
        var cold = Model(Builder(roots));
        using var space = Space(cold, TenantA);
        Assert.Equal(owned.Key, (await ById(space, owned.Id)).Key);
        Assert.Equal(purpose.Key, (await ById(space, purpose.Id)).Key);
        Assert.Equal(KeyKind.Person, (await ById(space, free.Id)).Kind);
    }

    [ConformanceFact]
    public async Task AValueThatNamesAnUnknownKeyIsNeverReadAsErased()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        var key = await Active(a, Person());

        var unknown = Guid.CreateVersion7();
        var failure = await Assert.ThrowsAsync<SpoKeyUnknownException>(() => ById(a, unknown));
        Assert.Equal((SpoKeyUnknownException.ErrorCode, unknown), (failure.Code, failure.KeyId));
        // The root is cached under the empty id; a value cannot name it.
        await Assert.ThrowsAsync<SpoKeyUnknownException>(() => ById(a, Guid.Empty));
        // Another tenant's key id is unknown to this tenant.
        roots.ByTenant[TenantB] = Root(50);
        using var b = Space(model, TenantB);
        await Assert.ThrowsAsync<SpoKeyUnknownException>(() => ById(b, key.Id));
    }

    [ConformanceFact]
    public async Task ADestroyedKeyAnswersDestroyedWhileAnUnknownOneThrows()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        var key = await Active(a, Person());

        Assert.True(await Destroy(a, key.Id));
        Assert.False(await Destroy(a, key.Id));

        var tombstone = await ById(a, key.Id);
        Assert.True(tombstone.IsDestroyed);
        Assert.Empty(tombstone.Key);
        Assert.Equal(key.Id, tombstone.Id);
    }

    [ConformanceFact]
    public async Task ARollbackLeavesNoKeyAndOnlyAPublishedScopeFillsTheCache()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        var person = Person();
        var chain = model.TenantKeys!;

        // The transaction makes a key and rolls back: no row, and nothing cached that a later save could use.
        Guid rolledBack = Guid.Empty;
        using (var scope = new KeyScope(TenantA))
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => a.ExecuteInTransactionAsync(async _ =>
            {
                var key = await ((SpoObjectSpace)a).RunInBlockOnKeyChainAsync((c, connection, transaction, savepoint, tenant, ct) =>
                    c.GetActiveKeyAsync(true, connection, transaction, savepoint, scope, tenant, person, ct).AsTask(), CancellationToken.None);
                rolledBack = key.Id;
                // The same transaction finds its own key again without a second one.
                using var again = await ((SpoObjectSpace)a).RunInBlockOnKeyChainAsync((c, connection, transaction, savepoint, tenant, ct) =>
                    c.GetActiveKeyAsync(true, connection, transaction, savepoint, scope, tenant, person, ct).AsTask(), CancellationToken.None);
                Assert.Equal(key.Id, again.Id);
                throw new NotSupportedException("rolled back by the test");
            }));
            Assert.Equal(1, scope.Count);
        }
        Assert.Equal(0, KeyRows(model, TenantA));
        Assert.Null(chain.Cache.Peek(TenantA, rolledBack));

        // After a commit and a publish the key is in the cache, for every ObjectSpace of the layer.
        var committed = await Active(a, person, publish: false);
        Assert.Null(chain.Cache.Peek(TenantA, committed.Id));
        using var published = new KeyScope(TenantA);
        published.Add(KeyKind.Person, "x", committed.Id, committed.Key);
        published.Publish(chain);
        Assert.NotNull(chain.Cache.Peek(TenantA, committed.Id));
        Assert.NotEqual(rolledBack, committed.Id);
    }

    [ConformanceFact]
    public async Task TheCacheServesKeysWithoutAskingTheProviderAgainUntilTheyExpire()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots, clock, cacheTime: TimeSpan.FromMinutes(2), interval: TimeSpan.FromHours(1)));
        using var a = Space(model, TenantA);
        var person = Person();
        var first = await Active(a, person);
        var calls = roots.Calls;

        var second = await Active(a, person);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Key, second.Key);
        Assert.Equal(calls, roots.Calls);

        var held = model.TenantKeys!.Cache.Peek(TenantA, first.Id);
        Assert.NotNull(held);
        clock.Advance(TimeSpan.FromMinutes(3));
        var third = await Active(a, person);
        Assert.Equal(first.Key, third.Key);
        // The expired copy was zeroed when it left, and the root was asked for again.
        Assert.All(held, static b => Assert.Equal(0, b));
        Assert.True(roots.Calls > calls);
    }

    [ConformanceFact]
    public async Task AKeyDestroyedThroughOneInstanceIsUnusableInAnotherAfterTheInvalidationInterval()
    {
        var clockOne = new Clock(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
        var clockTwo = new Clock(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var interval = TimeSpan.FromSeconds(30);
        var one = Model(Builder(roots, clockOne, interval: interval));
        var two = Model(Builder(roots, clockTwo, interval: interval));
        using var spaceOne = Space(one, TenantA);
        using var spaceTwo = Space(two, TenantA);
        var key = await Active(spaceOne, Person());
        // Instance two reads and caches it.
        Assert.False((await ById(spaceTwo, key.Id)).IsDestroyed);

        Assert.True(await Destroy(spaceOne, key.Id));
        // Instance one drops it at once; instance two keeps what it has until its interval is over.
        Assert.True((await ById(spaceOne, key.Id)).IsDestroyed);
        var held = two.TenantKeys!.Cache.Peek(TenantA, key.Id);
        Assert.False((await ById(spaceTwo, key.Id)).IsDestroyed);

        clockTwo.Advance(interval + TimeSpan.FromSeconds(1));
        Assert.True((await ById(spaceTwo, key.Id)).IsDestroyed);
        Assert.All(held!, static b => Assert.Equal(0, b));
        Assert.Equal(1, (long)TenantRow(one, TenantA)![3]!);
    }

    [ConformanceFact]
    public async Task TheSyncAndTheAsyncPathsGiveTheSameKeysAndAskTheProviderInTheirOwnForm()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        var person = Person();

        var sync = await Active(a, person, async: false);
        Assert.Equal(1, roots.SyncCalls);
        model.TenantKeys!.Evict(TenantA);
        var async = await Active(a, person);

        Assert.Equal(sync.Id, async.Id);
        Assert.Equal(sync.Key, async.Key);
        Assert.Equal(1, roots.SyncCalls);
        model.TenantKeys.Evict(TenantA);
        Assert.Equal(sync.Key, (await ById(a, sync.Id, async: false)).Key);
        Assert.Equal(2, roots.SyncCalls);
    }

    [ConformanceFact]
    public async Task StoredInDatabaseWithAServerKeyKeepsTheRootWrappedAndUselessWithoutIt()
    {
        var serverKey = Root(200);
        var model = Model(Builder(SpoTenantKeys.StoredInDatabase(serverKey)));
        using var a = Space(model, TenantA);

        var root = await CreateRoot(a);
        var key = await Active(a, Person());

        Assert.Equal(32, root.Length);
        var row = TenantRow(model, TenantA)!;
        Assert.Equal(TenantKeyTable.WrappedRoot, (int)row[1]!);
        var stored = (byte[])row[2]!;
        Assert.Equal(KeyWrap.WrappedLength, stored.Length);
        Assert.False(stored.AsSpan().IndexOf(root) >= 0);
        // The cache of a second instance with the same server key opens the chain from the database alone.
        var again = Model(Builder(SpoTenantKeys.StoredInDatabase(serverKey)));
        using var second = Space(again, TenantA);
        Assert.Equal(key.Key, (await ById(second, key.Id)).Key);
        // Without the server key the wrapped root is unavailable; with another it does not open the keys.
        var without = Model(Builder(SpoTenantKeys.StoredInDatabase()));
        using var plain = Space(without, TenantA);
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => ById(plain, key.Id));
        var wrong = Model(Builder(SpoTenantKeys.StoredInDatabase(Root(7))));
        using var other = Space(wrong, TenantA);
        await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => ById(other, key.Id));
        // A tenant that was never given a root has none to read.
        using var unknown = Space(again, TenantB);
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => Active(unknown, Privacy));
    }

    [ConformanceFact]
    public async Task AServerKeyConfigurationRefusesAnOlderUnwrappedRootWithoutChangingIt()
    {
        var storedPlain = Model(Builder(SpoTenantKeys.StoredInDatabase()));
        using var original = Space(storedPlain, TenantA);
        await CreateRoot(original);
        using var existing = await Active(original, Privacy);
        var serverKey = Root(200);
        var requiresWrap = Model(Builder(SpoTenantKeys.StoredInDatabase(serverKey)));
        using var reopened = Space(requiresWrap, TenantA);

        var failure = await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => ById(reopened, existing.Id));

        Assert.Equal((SpoTenantKeyMismatchException.ErrorCode, TenantA), (failure.Code, failure.TenantId));
        Assert.DoesNotContain(Convert.ToBase64String(serverKey), failure.ToString(), StringComparison.Ordinal);
        Assert.Equal(TenantKeyTable.PlainRoot, Assert.IsType<int>(TenantRow(storedPlain, TenantA)![1]));
        Assert.Equal(1, KeyRows(storedPlain, TenantA));
        using var stillReadable = await ById(original, existing.Id);
        Assert.Equal(existing.Key, stillReadable.Key);
    }

    [ConformanceFact]
    public async Task StoredInDatabaseWithoutAServerKeyKeepsTheRootAsItIsAndWarnsAtEveryStart()
    {
        var trace = new RecordingTrace();
        var model = Model(Builder(SpoTenantKeys.StoredInDatabase(), trace: trace));
        using var a = Space(model, TenantA);
        var root = await CreateRoot(a);
        await Active(a, Person());

        var row = TenantRow(model, TenantA)!;
        Assert.Equal(TenantKeyTable.PlainRoot, (int)row[1]!);
        Assert.Equal(root, (byte[])row[2]!);
        // Said once at the model's start, however many ObjectSpaces open, and never with a tenant or a key in it.
        var warnings = trace.Entries.Where(static e => e.Id == SpoTraceEvent.TenantKeysUnprotected).ToList();
        Assert.Single(warnings);
        Assert.DoesNotContain(TenantA.ToString("D"), warnings[0].Message, StringComparison.OrdinalIgnoreCase);

        // A new start says it again.
        var restarted = new RecordingTrace();
        var next = Model(Builder(SpoTenantKeys.StoredInDatabase(), trace: restarted));
        using var b = Space(next, TenantA);
        await Active(b, Privacy);
        Assert.Single(restarted.Entries, static e => e.Id == SpoTraceEvent.TenantKeysUnprotected);

        // The wrapped form and every other provider stay quiet.
        var quiet = new RecordingTrace();
        using (var c = Space(Model(Builder(SpoTenantKeys.StoredInDatabase(Root(5)), trace: quiet)), TenantA))
            await Save(c, "quiet");
        Assert.DoesNotContain(quiet.Entries, static e => e.Id == SpoTraceEvent.TenantKeysUnprotected);
    }

    [ConformanceFact]
    public async Task ARootKeyIsNeverMadeTwiceOrOverExistingKeys()
    {
        var model = Model(Builder(SpoTenantKeys.StoredInDatabase(Root(200))));
        using var a = Space(model, TenantA);
        await CreateRoot(a);

        var again = await Assert.ThrowsAsync<SpoModelException>(() => CreateRoot(a));
        Assert.Equal(SpoModelException.TenantKeysExist, again.Code);

        // Another provider: a tenant with keys under some root is refused, one with a root at its provider too.
        var roots = new Roots();
        roots.ByTenant[TenantB] = Root(50);
        var other = Model(Builder(roots));
        using var b = Space(other, TenantB);
        Assert.Equal(SpoModelException.TenantKeysExist, (await Assert.ThrowsAsync<SpoModelException>(() => CreateRoot(b))).Code);
        roots.ByTenant.Remove(TenantB);
        var fresh = await CreateRoot(b);
        Assert.Equal(32, fresh.Length);
        // The application hands it to its provider; this provider's tenant has keys afterwards, so another root is refused.
        roots.ByTenant[TenantB] = fresh;
        await Active(b, Privacy);
        Assert.Equal(SpoModelException.TenantKeysExist, (await Assert.ThrowsAsync<SpoModelException>(() => CreateRoot(b))).Code);
    }

    [ConformanceFact]
    public async Task TheVersionCounterIsRaisedByADestroyAndFollowsTheRowThatWasThereOrNot()
    {
        var roots = new Roots();
        roots.ByTenant[TenantA] = Root(1);
        var model = Model(Builder(roots));
        using var a = Space(model, TenantA);
        Assert.Null(TenantRow(model, TenantA));

        var first = await Active(a, Person());
        var second = await Active(a, Person());
        await Destroy(a, first.Id);
        Assert.Equal((TenantKeyTable.NoRoot, 1L), ((int)TenantRow(model, TenantA)![1]!, (long)TenantRow(model, TenantA)![3]!));
        await Destroy(a, second.Id);
        Assert.Equal(2L, (long)TenantRow(model, TenantA)![3]!);
    }

    [ConformanceFact]
    public async Task NoKeyByteShowsInAnExceptionOrInTheTrace()
    {
        var trace = new RecordingTrace();
        var rootBytes = Root(33);
        var roots = new Roots();
        roots.ByTenant[TenantA] = rootBytes;
        var model = Model(Builder(roots, trace: trace));
        using var a = Space(model, TenantA);
        var key = await Active(a, Person());

        var wrongRoots = new Roots();
        wrongRoots.ByTenant[TenantA] = Root(66);
        var other = Model(Builder(wrongRoots, trace: trace));
        using var b = Space(other, TenantA);
        var mismatch = await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => Active(b, Person()));
        wrongRoots.Failing.Add(TenantA);
        var unavailable = await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => ById(b, key.Id));
        var unknown = await Assert.ThrowsAsync<SpoKeyUnknownException>(() => ById(a, Guid.CreateVersion7()));

        var seen = new List<string?> { mismatch.ToString(), unavailable.ToString(), unknown.ToString() };
        seen.AddRange(trace.Entries.Select(static e => $"{e.Message} {e.Command?.Sql} {string.Join(' ', e.Command?.Parameters.Select(static p => p.Name) ?? [])}"));
        foreach (var secret in new[] { rootBytes, Root(66), key.Key })
        {
            var hex = Convert.ToHexString(secret);
            var base64 = Convert.ToBase64String(secret);
            Assert.DoesNotContain(seen, text => text!.Contains(hex, StringComparison.OrdinalIgnoreCase) || text.Contains(base64, StringComparison.Ordinal)
                || text.Contains(string.Join(", ", secret.Take(8)), StringComparison.Ordinal));
        }
    }
}
