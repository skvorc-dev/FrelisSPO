using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// Gets the unwrapped keys of a tenant for a data layer (D-93, card P1.F16.3c): the root from the provider, the company, purpose and person
/// keys under it from the key table, all behind a short-lived cache that other instances can invalidate.
/// </summary>
/// <remarks>
/// <para><b>First use.</b> The first call for a tenant asks the provider for its root key and checks it against a key stored under the root
/// (the keys are the check values): a root that does not unwrap it is <see cref="SpoTenantKeyMismatchException"/> and nothing is read or
/// written under it. A provider that fails or returns nothing is <see cref="SpoTenantKeyUnavailableException"/>. Both concern that tenant
/// only. A tenant with no stored key yet has nothing to check.</para>
/// <para><b>Cache.</b> Unwrapped keys are kept for the time to live. On a cache hit the tenant's <c>keys_version</c> is read at most once
/// per check interval; when it changed (a key was destroyed or replaced through any instance), the tenant's keys are dropped and zeroed.
/// Every call returns copies, which the caller zeroes.</para>
/// <para><b>Transactions.</b> A key made in a transaction is not cached for other transactions until <see cref="KeyScope.Publish"/>,
/// after the commit; see <see cref="KeyScope"/>. Calls take the sync or the async path; a sync call in a browser host is refused.</para>
/// <para>Messages and exceptions name tenants and key ids, never key bytes.</para>
/// </remarks>
internal sealed class KeyChain : IDisposable
{
    private readonly ISpoTenantKeyProvider provider;
    private readonly SchemaTable keyTable;
    private readonly TenantKeyStore tenantKeys;
    private readonly TimeProvider clock;
    private readonly TimeSpan checkInterval;
    private readonly ValueCodec.RandomFill random;
    private readonly bool refuseSync;
    private readonly KeyCache cache;
    private readonly TimeSpan cacheTime;
    private readonly KeyChain? shared; // of a chain made by Isolated: the model's
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<KeyChain, KeyCache> isolated = []; // the chains Isolated made that are still used

    /// <summary>The default time a key stays cached.</summary>
    public static readonly TimeSpan DefaultCacheTime = TimeSpan.FromMinutes(5);

    /// <summary>The default interval at which a tenant's <c>keys_version</c> is compared with the cache's.</summary>
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromSeconds(10);

    public KeyChain(ISpoTenantKeyProvider provider, SchemaTable keyTable, SchemaTable tenantKeyTable, TimeProvider clock, TimeSpan cacheTime,
        TimeSpan checkInterval, ValueCodec.RandomFill? random = null, bool? refuseSync = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(keyTable);
        ArgumentNullException.ThrowIfNull(tenantKeyTable);
        ArgumentNullException.ThrowIfNull(clock);
        this.provider = provider;
        this.keyTable = keyTable;
        tenantKeys = new TenantKeyStore(tenantKeyTable, clock);
        this.clock = clock;
        this.checkInterval = checkInterval;
        this.random = random ?? RandomNumberGenerator.Fill;
        this.refuseSync = refuseSync ?? OperatingSystem.IsBrowser();
        cache = new KeyCache(clock, cacheTime);
        this.cacheTime = cacheTime;
    }

    private KeyChain(KeyChain shared)
        : this(shared.provider, shared.keyTable, shared.tenantKeys.Table, shared.clock, shared.cacheTime, shared.checkInterval, shared.random, shared.refuseSync) =>
        this.shared = shared;

    /// <summary>
    /// A chain over the same tables with a cache of its own, for an ObjectSpace in the application's own transaction: a key it makes or reads
    /// there, and the version it sees, may be rolled back by the application after every commit of the ObjectSpace, so no other ObjectSpace may
    /// learn of them from a cache. They find what was committed in the tables. Dropping a tenant's keys in one of these chains drops them in all.
    /// </summary>
    public KeyChain Isolated()
    {
        var chain = new KeyChain(this);
        isolated.Add(chain, chain.cache);
        return chain;
    }

    /// <summary>True when the roots are kept in the database as they are, which the application is warned about at every start.</summary>
    public bool StoresUnwrappedRoots => provider is SpoTenantKeys.DatabaseTenantKeyProvider { ServerKey: null };

    /// <summary>The cache; for the tests.</summary>
    internal KeyCache Cache => cache;

    /// <summary>
    /// The active key of a slot, made under its place in the hierarchy when it has none. Run it inside the transaction of the save that needs the key.
    /// </summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="connection">The connection of the transaction.</param>
    /// <param name="transaction">The transaction the key is made in.</param>
    /// <param name="savepoint">A savepoint of the transaction not used before, on each call.</param>
    /// <param name="scope">Holds what the transaction made until it commits.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="slot">The key wanted.</param>
    /// <param name="cancellationToken">Cancels the statements and the provider call.</param>
    /// <exception cref="SpoTenantKeyUnavailableException">The provider failed or has no root for the tenant.</exception>
    /// <exception cref="SpoTenantKeyMismatchException">The root does not open the tenant's stored keys.</exception>
    public async ValueTask<UnwrappedKey> GetActiveKeyAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint,
        KeyScope scope, Guid tenantId, KeyStore.Slot slot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireAsyncInBrowser(async);
        await EnsureFreshAsync(async, connection, tenantId, cancellationToken);
        if (scope.TryFind(slot.Kind, slot.Owner, out var madeId, out var madeKey))
            return UnwrappedKey.Live(madeId, slot.Kind, madeKey);
        if (cache.TryGetSlot(tenantId, slot.Kind, slot.Owner, out var cachedId))
        {
            var copy = new byte[ValueCodec.KeyLength];
            if (cache.TryCopy(tenantId, cachedId, copy))
                return UnwrappedKey.Live(cachedId, slot.Kind, copy);
        }

        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            var found = await store.FindActiveAsync(async, connection, slot, cancellationToken);
            var record = found
                ?? await store.GetOrCreateAsync(async, connection, transaction, savepoint, slot, root, cancellationToken)
                ?? throw new SpoTenantKeyMismatchException(tenantId);
            var key = new byte[ValueCodec.KeyLength];
            if (!await UnwrapAsync(async, connection, store, tenantId, record, root, key, cancellationToken))
            {
                CryptographicOperations.ZeroMemory(key);
                throw new SpoTenantKeyMismatchException(tenantId);
            }
            if (found is null)
            {
                scope.Add(slot.Kind, slot.Owner, record.Id, key);
            }
            else
            {
                cache.Put(tenantId, record.Id, key, record.Kind);
                cache.PutSlot(tenantId, slot.Kind, slot.Owner, record.Id);
            }
            return UnwrappedKey.Live(record.Id, slot.Kind, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
        }
    }

    /// <summary>
    /// The active key of a slot when it exists, and null when it has none: unlike <see cref="GetActiveKeyAsync"/> it never makes a key, so a query for a searchable
    /// value (card P1.F16.5) does not write. The keys the running transaction made come first (<paramref name="scope"/>), as there.
    /// </summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="scope">The keys the running transaction made, or null outside one.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="slot">The key wanted.</param>
    /// <param name="cancellationToken">Cancels the statements and the provider call.</param>
    /// <exception cref="SpoTenantKeyUnavailableException">The provider failed or has no root for the tenant.</exception>
    /// <exception cref="SpoTenantKeyMismatchException">The root does not open the tenant's stored keys.</exception>
    public async ValueTask<UnwrappedKey?> FindActiveKeyAsync(bool async, ISpoConnection connection, KeyScope? scope, Guid tenantId, KeyStore.Slot slot,
        CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        await EnsureFreshAsync(async, connection, tenantId, cancellationToken);
        if (scope is not null && scope.TryFind(slot.Kind, slot.Owner, out var madeId, out var madeKey))
            return UnwrappedKey.Live(madeId, slot.Kind, madeKey);
        if (cache.TryGetSlot(tenantId, slot.Kind, slot.Owner, out var cachedId))
        {
            var copy = new byte[ValueCodec.KeyLength];
            if (cache.TryCopy(tenantId, cachedId, copy))
                return UnwrappedKey.Live(cachedId, slot.Kind, copy);
        }

        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            if (await store.FindActiveAsync(async, connection, slot, cancellationToken) is not { } record)
                return null;
            var key = new byte[ValueCodec.KeyLength];
            if (!await UnwrapAsync(async, connection, store, tenantId, record, root, key, cancellationToken))
            {
                CryptographicOperations.ZeroMemory(key);
                throw new SpoTenantKeyMismatchException(tenantId);
            }
            cache.Put(tenantId, record.Id, key, record.Kind);
            cache.PutSlot(tenantId, slot.Kind, slot.Owner, record.Id);
            return UnwrappedKey.Live(record.Id, slot.Kind, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
        }
    }

    /// <summary>
    /// The key a protected value names, whatever its state: a live key with its bytes, or a destroyed one without (the value is erased).
    /// </summary>
    /// <exception cref="SpoKeyUnknownException">The tenant's key table holds no such key; this is never read as "erased".</exception>
    /// <exception cref="SpoTenantKeyUnavailableException">The provider failed or has no root for the tenant.</exception>
    /// <exception cref="SpoTenantKeyMismatchException">The root does not open the tenant's stored keys.</exception>
    public async ValueTask<UnwrappedKey> GetKeyAsync(bool async, ISpoConnection connection, Guid tenantId, Guid keyId, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        await EnsureFreshAsync(async, connection, tenantId, cancellationToken);
        // The root is cached under the empty id; a value never names it.
        var cached = new byte[ValueCodec.KeyLength];
        if (keyId != KeyCache.RootId && cache.TryCopy(tenantId, keyId, cached, out var cachedKind))
            return UnwrappedKey.Live(keyId, cachedKind, cached);
        CryptographicOperations.ZeroMemory(cached);

        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            var record = await store.FindAsync(async, connection, keyId, cancellationToken) ?? throw new SpoKeyUnknownException(keyId);
            if (record.State == KeyState.Destroyed)
                return UnwrappedKey.Destroyed(record.Id, record.Kind);
            var key = new byte[ValueCodec.KeyLength];
            if (!await UnwrapAsync(async, connection, store, tenantId, record, root, key, cancellationToken))
            {
                CryptographicOperations.ZeroMemory(key);
                // A parent that is destroyed makes the key a tombstone's child: its values are erased too.
                return await ParentDestroyedAsync(async, connection, store, record, cancellationToken)
                    ? UnwrappedKey.Destroyed(record.Id, record.Kind)
                    : throw new SpoTenantKeyMismatchException(tenantId);
            }
            cache.Put(tenantId, record.Id, key, record.Kind);
            return UnwrappedKey.Live(record.Id, record.Kind, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
        }
    }

    /// <summary>
    /// Destroys a key (storage only; card P1.F16.6 adds what a subject's erasure clears): the row becomes a tombstone, the tenant's
    /// <c>keys_version</c> is raised in the same transaction, and this instance drops the tenant's cached keys at once. Other instances do it within
    /// their check interval of the commit.
    /// </summary>
    public async ValueTask<bool> DestroyAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        Guid keyId, string reason, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        var store = new KeyStore(keyTable, tenantId, clock, random);
        if (!await store.DestroyAsync(async, connection, transaction, keyId, reason, cancellationToken))
            return false;
        await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
        Forget(tenantId);
        return true;
    }

    /// <summary>
    /// Destroys every key of one owner and kind that is not destroyed, the retired ones too (card P1.F16.6), in the caller's transaction: a retired key left
    /// readable would leave the values still under it readable after an erasure. Raises <c>keys_version</c> when it destroyed any.
    /// </summary>
    /// <returns>How many keys became tombstones.</returns>
    public async ValueTask<int> DestroyOwnerKeysAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        KeyKind kind, string owner, string reason, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        var store = new KeyStore(keyTable, tenantId, clock, random);
        var destroyed = 0;
        foreach (var record in await store.ListAsync(async, connection, kind, cancellationToken))
            if (record.State != KeyState.Destroyed && string.Equals(record.Owner, owner, StringComparison.Ordinal)
                && await store.DestroyAsync(async, connection, transaction, record.Id, reason, cancellationToken))
                destroyed++;
        if (destroyed > 0)
        {
            await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
            Forget(tenantId);
        }
        return destroyed;
    }

    /// <summary>Destroys every key of the tenant that is not destroyed yet (card P1.F16.6), in the caller's transaction; raises <c>keys_version</c> when it destroyed any.</summary>
    /// <returns>How many keys became tombstones.</returns>
    public async ValueTask<int> DestroyAllKeysAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        string reason, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        var store = new KeyStore(keyTable, tenantId, clock, random);
        var destroyed = 0;
        foreach (var record in await store.ListAsync(async, connection, null, cancellationToken))
            if (record.State != KeyState.Destroyed && await store.DestroyAsync(async, connection, transaction, record.Id, reason, cancellationToken))
                destroyed++;
        if (destroyed > 0)
        {
            await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
            Forget(tenantId);
        }
        return destroyed;
    }

    /// <summary>
    /// Makes the first root key of a tenant and returns it <b>once</b>. With the database option it is stored (wrapped when a server key is
    /// set); with any other provider the application hands it to its provider. Never done silently by a save.
    /// </summary>
    /// <exception cref="SpoModelException">The tenant has a root or keys already (SPO1334).</exception>
    public async ValueTask<byte[]> CreateRootAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        var store = new KeyStore(keyTable, tenantId, clock, random);
        var exists = await store.AnyAsync(async, connection, cancellationToken);
        if (!exists)
        {
            if (provider is SpoTenantKeys.DatabaseTenantKeyProvider)
            {
                exists = await tenantKeys.ReadAsync(async, connection, tenantId, cancellationToken) is { Form: not TenantKeyTable.NoRoot };
            }
            else
            {
                var given = await ProviderRootAsync(async, tenantId, cancellationToken);
                exists = given is not null;
                if (given is not null)
                    CryptographicOperations.ZeroMemory(given);
            }
        }
        if (exists)
            throw new SpoModelException(SpoModelException.TenantKeysExist, CoreMessages.ModelTenantKeysExist(tenantId));

        var root = new byte[ValueCodec.KeyLength];
        random(root);
        if (provider is SpoTenantKeys.DatabaseTenantKeyProvider database)
        {
            var serverKey = database.ServerKey;
            var wrapped = serverKey is not null;
            var stored = serverKey is not null ? KeyWrap.Wrap(serverKey, root, KeyWrap.RootBoundData(tenantId), random) : (byte[])root.Clone();
            try
            {
                if (!await tenantKeys.StoreRootAsync(async, connection, transaction, savepoint(), tenantId,
                        wrapped ? TenantKeyTable.WrappedRoot : TenantKeyTable.PlainRoot, stored, cancellationToken))
                {
                    CryptographicOperations.ZeroMemory(root);
                    throw new SpoModelException(SpoModelException.TenantKeysExist, CoreMessages.ModelTenantKeysExist(tenantId));
                }
            }
            finally
            {
                if (!wrapped)
                    CryptographicOperations.ZeroMemory(stored);
            }
        }
        return root;
    }

    /// <summary>The key rows of a tenant (no bytes), or those of one kind, tombstones included.</summary>
    public async ValueTask<List<KeyRecord>> ListKeysAsync(bool async, ISpoConnection connection, Guid tenantId, KeyKind? kind, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        return await new KeyStore(keyTable, tenantId, clock, random).ListAsync(async, connection, kind, cancellationToken);
    }

    /// <summary>Every key row of one owner and kind in this tenant read directly on <paramref name="connection"/> (card P1.F17.3a, snapshot-safe).</summary>
    public async ValueTask<List<KeyRecord>> ListOwnerKeysAsync(bool async, ISpoConnection connection, Guid tenantId, KeyKind kind, string owner, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        return await new KeyStore(keyTable, tenantId, clock, random).ListOwnerAsync(async, connection, kind, owner, cancellationToken);
    }

    /// <summary>One key row by id read directly on <paramref name="connection"/> without consulting the cache (card P1.F17.3a, snapshot-safe).</summary>
    public async ValueTask<KeyRecord?> FindKeyRecordAsync(bool async, ISpoConnection connection, Guid tenantId, Guid keyId, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        return await new KeyStore(keyTable, tenantId, clock, random).FindAsync(async, connection, keyId, cancellationToken);
    }

    /// <summary>
    /// Unwraps <paramref name="record"/> using only the state visible on <paramref name="connection"/> (card P1.F17.3a): never trusts the
    /// key cache for the record or its parent company key, so a snapshot export never mixes pre- and post-erasure state.
    /// </summary>
    public async ValueTask<UnwrappedKey> UnwrapRecordAsync(bool async, ISpoConnection connection, Guid tenantId, KeyRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        RequireAsyncInBrowser(async);
        if (record.State == KeyState.Destroyed)
            return UnwrappedKey.Destroyed(record.Id, record.Kind);

        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            var key = new byte[ValueCodec.KeyLength];
            if (record.ParentId == Guid.Empty)
            {
                if (!store.TryUnwrap(record, root, key))
                {
                    CryptographicOperations.ZeroMemory(key);
                    throw new SpoTenantKeyMismatchException(tenantId);
                }
                return UnwrappedKey.Live(record.Id, record.Kind, key);
            }

            var parent = await store.FindAsync(async, connection, record.ParentId, cancellationToken);
            if (parent is { State: KeyState.Destroyed })
            {
                CryptographicOperations.ZeroMemory(key);
                return UnwrappedKey.Destroyed(record.Id, record.Kind);
            }
            var parentKey = new byte[ValueCodec.KeyLength];
            try
            {
                if (parent is null || parent.ParentId != Guid.Empty || !store.TryUnwrap(parent, root, parentKey) || !store.TryUnwrap(record, parentKey, key))
                {
                    CryptographicOperations.ZeroMemory(key);
                    throw new SpoTenantKeyMismatchException(tenantId);
                }
                return UnwrappedKey.Live(record.Id, record.Kind, key);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(parentKey);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
        }
    }

    /// <summary>
    /// Wraps the keys that hang directly under the tenant's root again under <paramref name="newRoot"/> (card P1.F16.3b), in the caller's transaction, and
    /// raises the tenant's <c>keys_version</c>. With the database option the stored root is replaced in the same transaction. Nothing is committed here.
    /// </summary>
    /// <exception cref="SpoModelException">The new root is the current one (SPO1420).</exception>
    /// <exception cref="SpoTenantKeyUnavailableException">The provider failed or has no root for the tenant.</exception>
    /// <exception cref="SpoTenantKeyMismatchException">The current root does not open the tenant's stored keys.</exception>
    public async ValueTask<int> RotateRootAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        ReadOnlyMemory<byte> newRoot, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        if (newRoot.Length != ValueCodec.KeyLength)
            throw new ArgumentException("The root key is 32 bytes.", nameof(newRoot));
        await EnsureFreshAsync(async, connection, tenantId, cancellationToken);
        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            if (CryptographicOperations.FixedTimeEquals(root, newRoot.Span))
                throw new SpoModelException(SpoModelException.KeyRotationRefused, CoreMessages.ModelKeyRotationRefused(tenantId));
            // Touches the tenant's row first: a writer that locks rows (PostgreSQL, SQL Server) makes a concurrent first save of the tenant wait, or the
            // rotation wait for it, before the keys under the root are listed.
            await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
            var store = new KeyStore(keyTable, tenantId, clock, random);
            var rewrapped = new List<(KeyRecord Record, byte[] Wrapped)>();
            foreach (var record in await store.ListAsync(async, connection, null, cancellationToken))
            {
                // Keys under a company key keep their wrap: the company key is the same, only its own wrap changes. A tombstone has no bytes.
                if (record.ParentId != Guid.Empty || record.State == KeyState.Destroyed)
                    continue;
                rewrapped.Add((record, store.Rewrap(record, root, newRoot.Span) ?? throw new SpoTenantKeyMismatchException(tenantId)));
            }
            foreach (var (record, wrapped) in rewrapped)
                if (!await store.RewrapAsync(async, connection, transaction, record, wrapped, cancellationToken))
                    throw new InvalidOperationException("A key disappeared during the rotation of the root.");

            if (provider is SpoTenantKeys.DatabaseTenantKeyProvider database)
            {
                var serverKey = database.ServerKey;
                var stored = serverKey is not null ? KeyWrap.Wrap(serverKey, newRoot.Span, KeyWrap.RootBoundData(tenantId), random) : newRoot.ToArray();
                try
                {
                    if (!await tenantKeys.ReplaceRootAsync(async, connection, transaction, tenantId,
                            serverKey is not null ? TenantKeyTable.WrappedRoot : TenantKeyTable.PlainRoot, stored, cancellationToken))
                        throw new SpoTenantKeyUnavailableException(tenantId);
                }
                finally
                {
                    if (serverKey is null)
                        CryptographicOperations.ZeroMemory(stored);
                }
            }
            else
            {
                await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
            }
            // The root is not the one in the cache any more; other instances follow with the version.
            Forget(tenantId);
            return rewrapped.Count;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
        }
    }

    /// <summary>
    /// Retires every active key of one kind of the tenant and makes a new active key of the same kind and owner for each (card P1.F16.3b), in the caller's
    /// transaction; raises <c>keys_version</c> when it replaced any. A key whose company key is destroyed is left as it is: its values are erased. Nothing is committed here.
    /// </summary>
    /// <returns>How many keys were replaced.</returns>
    public async ValueTask<int> ReplaceActiveKeysAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint,
        Guid tenantId, KeyKind kind, CancellationToken cancellationToken)
    {
        RequireAsyncInBrowser(async);
        await EnsureFreshAsync(async, connection, tenantId, cancellationToken);
        var root = await RootAsync(async, connection, tenantId, cancellationToken);
        var parents = new Dictionary<Guid, byte[]?>();
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            var replaced = 0;
            foreach (var record in await store.ListAsync(async, connection, kind, cancellationToken))
            {
                if (record.State != KeyState.Active)
                    continue;
                byte[]? parent = root;
                if (record.ParentId != Guid.Empty && !parents.TryGetValue(record.ParentId, out parent))
                {
                    parent = null;
                    var company = await store.FindAsync(async, connection, record.ParentId, cancellationToken);
                    if (company is { State: not KeyState.Destroyed, ParentId: var above } && above == Guid.Empty)
                    {
                        var bytes = new byte[ValueCodec.KeyLength];
                        if (store.TryUnwrap(company, root, bytes))
                            parent = bytes;
                        else
                        {
                            CryptographicOperations.ZeroMemory(bytes);
                            throw new SpoTenantKeyMismatchException(tenantId);
                        }
                    }
                    parents[record.ParentId] = parent;
                }
                if (parent is null)
                    continue;
                await store.ReplaceAsync(async, connection, transaction, record, parent, cancellationToken);
                replaced++;
            }
            if (replaced > 0)
            {
                await tenantKeys.BumpAsync(async, connection, transaction, savepoint, tenantId, cancellationToken);
                Forget(tenantId);
            }
            return replaced;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(root);
            foreach (var bytes in parents.Values)
                if (bytes is not null)
                    CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// The key of the active key row that has the kind and owner of <paramref name="retired"/> (the one that replaced it), unwrapped. Null when there is none
    /// (a destroyed owner: nothing replaced it).
    /// </summary>
    public async ValueTask<UnwrappedKey?> GetReplacementAsync(bool async, ISpoConnection connection, Guid tenantId, KeyRecord retired, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retired);
        var store = new KeyStore(keyTable, tenantId, clock, random);
        if (await store.FindActiveAsync(async, connection, KeyStore.Slot.Existing(retired.Kind, retired.Owner, Guid.Empty), cancellationToken) is not { } active)
            return null;
        var key = await GetKeyAsync(async, connection, tenantId, active.Id, cancellationToken);
        return key.IsDestroyed ? null : key;
    }

    /// <summary>Hands the keys a committed transaction made to the cache, so other transactions use them without reading the table.</summary>
    internal void Publish(KeyScope scope)
    {
        foreach (var (kind, owner, id, key) in scope.Made)
        {
            cache.Put(scope.TenantId, id, key, kind);
            cache.PutSlot(scope.TenantId, kind, owner, id);
        }
    }

    /// <summary>Zeroes and drops the cached keys of a tenant; the next call asks the provider again.</summary>
    public void Evict(Guid tenantId) => Forget(tenantId);

    private void Forget(Guid tenantId)
    {
        var all = shared ?? this;
        all.cache.Clear(tenantId);
        foreach (var (_, own) in all.isolated)
            own.Clear(tenantId);
    }

    public void Dispose() => cache.Dispose();

    private void RequireAsyncInBrowser(bool async)
    {
        if (!async && refuseSync)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser, CoreMessages.ObjectSpaceSyncCallInBrowser("GetRootKeyAsync"));
    }

    // Compares the tenant's keys_version with the cache's at most once per interval, and fills it on a tenant's first use.
    private async ValueTask EnsureFreshAsync(bool async, ISpoConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        if (cache.TryGetVersion(tenantId, out var version, out var checkedAt))
        {
            if (cache.Elapsed(checkedAt) < checkInterval)
                return;
            var current = await tenantKeys.ReadVersionAsync(async, connection, tenantId, cancellationToken);
            if (current == version)
            {
                cache.SetVersion(tenantId, version);
                return;
            }
            Forget(tenantId);
        }
        cache.SetVersion(tenantId, await tenantKeys.ReadVersionAsync(async, connection, tenantId, cancellationToken));
    }

    // The tenant's root: cached, or fetched and checked against a stored key. The caller zeroes the copy it gets.
    private async ValueTask<byte[]> RootAsync(bool async, ISpoConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        var root = new byte[ValueCodec.KeyLength];
        if (cache.TryCopy(tenantId, KeyCache.RootId, root))
            return root;
        CryptographicOperations.ZeroMemory(root);

        var fetched = await FetchRootAsync(async, connection, tenantId, cancellationToken);
        try
        {
            var store = new KeyStore(keyTable, tenantId, clock, random);
            if (await store.FindUnderRootAsync(async, connection, cancellationToken) is { } check)
            {
                var probe = new byte[ValueCodec.KeyLength];
                try
                {
                    if (!store.TryUnwrap(check, fetched, probe))
                        throw new SpoTenantKeyMismatchException(tenantId);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(probe);
                }
            }
            cache.Put(tenantId, KeyCache.RootId, fetched);
            return fetched;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(fetched);
            throw;
        }
    }

    private async ValueTask<byte[]> FetchRootAsync(bool async, ISpoConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        if (provider is SpoTenantKeys.DatabaseTenantKeyProvider database)
        {
            var row = await tenantKeys.ReadAsync(async, connection, tenantId, cancellationToken);
            if (row is not { Form: not TenantKeyTable.NoRoot, Root: { } stored })
                throw new SpoTenantKeyUnavailableException(tenantId);
            if (row.Form == TenantKeyTable.PlainRoot)
            {
                // A server key is configured and the row is plain: a root someone put there is not trusted.
                if (database.ServerKey is not null)
                    throw new SpoTenantKeyMismatchException(tenantId);
                return stored.Length == ValueCodec.KeyLength ? (byte[])stored.Clone() : throw new SpoTenantKeyUnavailableException(tenantId);
            }
            if (database.ServerKey is not { } serverKey)
                throw new SpoTenantKeyUnavailableException(tenantId);
            var root = new byte[ValueCodec.KeyLength];
            if (!KeyWrap.TryUnwrap(serverKey, stored, KeyWrap.RootBoundData(tenantId), root))
                throw new SpoTenantKeyMismatchException(tenantId);
            return root;
        }

        var given = await ProviderRootAsync(async, tenantId, cancellationToken);
        if (given is not { Length: ValueCodec.KeyLength })
        {
            if (given is not null)
                CryptographicOperations.ZeroMemory(given);
            throw new SpoTenantKeyUnavailableException(tenantId);
        }
        // The provider's array stays the provider's: only a copy is kept.
        return (byte[])given.Clone();
    }

    private async ValueTask<byte[]?> ProviderRootAsync(bool async, Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            return async ? await provider.GetRootKeyAsync(tenantId, cancellationToken) : provider.GetRootKey(tenantId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw new SpoTenantKeyUnavailableException(tenantId, failure);
        }
    }

    // Unwraps a key record under its parent: the root, or the company key it hangs under. False when it does not authenticate.
    private async ValueTask<bool> UnwrapAsync(bool async, ISpoConnection connection, KeyStore store, Guid tenantId, KeyRecord record, byte[] root, byte[] key,
        CancellationToken cancellationToken)
    {
        if (record.ParentId == Guid.Empty)
            return store.TryUnwrap(record, root, key);

        var parentKey = new byte[ValueCodec.KeyLength];
        try
        {
            if (!cache.TryCopy(tenantId, record.ParentId, parentKey))
            {
                var parent = await store.FindAsync(async, connection, record.ParentId, cancellationToken);
                // A parent that is not under the root is not a company key: the key table was changed.
                if (parent is null || parent.ParentId != Guid.Empty || !store.TryUnwrap(parent, root, parentKey))
                    return false;
                cache.Put(tenantId, parent.Id, parentKey, parent.Kind);
            }
            return store.TryUnwrap(record, parentKey, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parentKey);
        }
    }

    private static async ValueTask<bool> ParentDestroyedAsync(bool async, ISpoConnection connection, KeyStore store, KeyRecord record, CancellationToken cancellationToken) =>
        record.ParentId != Guid.Empty
        && await store.FindAsync(async, connection, record.ParentId, cancellationToken) is { State: KeyState.Destroyed };
}
