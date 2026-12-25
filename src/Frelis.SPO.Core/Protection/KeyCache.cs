using System.Security.Cryptography;

namespace Frelis.SPO.Core.Protection;

/// <summary>The unwrapped keys of the tenants one application instance has used (D-93, card P1.F16.3c), each for a short time.</summary>
/// <remarks>
/// <para>An entry lives for the time to live and then is zeroed and dropped; so is every entry of a tenant when its keys change
/// (<see cref="Clear(Guid)"/>) and when the cache is disposed. Callers get a copy of the bytes, taken under the lock, so a use in
/// flight never sees zeros from an eviction on another thread. Zeroing covers the cache's own arrays only: a plain value in a tracked
/// object, and the copies the runtime made before we got the bytes, stay in memory until they are released.</para>
/// <para>The cache also remembers which key an owner's slot currently uses, the version of the tenant's keys it was filled under and when
/// that version was last compared with the database, so the chain reads it at most once per interval.</para>
/// </remarks>
internal sealed class KeyCache(TimeProvider clock, TimeSpan timeToLive) : IDisposable
{
    /// <summary>The key id under which a tenant's root key is cached.</summary>
    public static readonly Guid RootId = Guid.Empty;

    private readonly Lock gate = new();
    private readonly Dictionary<Guid, TenantEntries> tenants = [];
    private bool disposed;

    private sealed class Entry(byte[] key, KeyKind kind, long expires)
    {
        public byte[] Key { get; } = key;

        public KeyKind Kind { get; } = kind;

        public long Expires { get; } = expires;
    }

    private sealed class TenantEntries
    {
        public Dictionary<Guid, Entry> Keys { get; } = [];

        public Dictionary<(KeyKind Kind, string Owner), (Guid KeyId, long Expires)> Slots { get; } = [];

        public long? Version { get; set; }

        public long CheckedAt { get; set; }
    }

    /// <summary>How many keys are cached for a tenant; for the tests.</summary>
    public int Count(Guid tenantId)
    {
        lock (gate)
            return tenants.TryGetValue(tenantId, out var entries) ? entries.Keys.Count : 0;
    }

    /// <summary>Copies a cached key into <paramref name="destination"/>; false when it is not cached or has expired (and is then dropped).</summary>
    public bool TryCopy(Guid tenantId, Guid keyId, Span<byte> destination) => TryCopy(tenantId, keyId, destination, out _);

    /// <summary>Copies a cached key into <paramref name="destination"/> and says its kind.</summary>
    public bool TryCopy(Guid tenantId, Guid keyId, Span<byte> destination, out KeyKind kind)
    {
        kind = 0;
        lock (gate)
        {
            if (!tenants.TryGetValue(tenantId, out var entries) || !entries.Keys.TryGetValue(keyId, out var entry))
                return false;
            if (entry.Expires <= Now())
            {
                Drop(entries, keyId, entry);
                return false;
            }
            entry.Key.CopyTo(destination);
            kind = entry.Kind;
            return true;
        }
    }

    /// <summary>The array the cache holds for a key, or null; for the tests, which check that it is zero after eviction.</summary>
    internal byte[]? Peek(Guid tenantId, Guid keyId)
    {
        lock (gate)
            return tenants.TryGetValue(tenantId, out var entries) && entries.Keys.TryGetValue(keyId, out var entry) ? entry.Key : null;
    }

    /// <summary>Caches a copy of a key.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="keyId">The key id, or <see cref="RootId"/> for the root.</param>
    /// <param name="key">The 32 key bytes.</param>
    /// <param name="kind">What the key is for; 0 for the root.</param>
    public void Put(Guid tenantId, Guid keyId, ReadOnlySpan<byte> key, KeyKind kind = 0)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = Now();
            Sweep(now);
            var entries = Of(tenantId);
            if (entries.Keys.Remove(keyId, out var old))
                CryptographicOperations.ZeroMemory(old.Key);
            entries.Keys[keyId] = new Entry(key.ToArray(), kind, now + Ticks(timeToLive));
        }
    }

    /// <summary>The key id an owner's slot used last, when that is still cached.</summary>
    public bool TryGetSlot(Guid tenantId, KeyKind kind, string owner, out Guid keyId)
    {
        lock (gate)
        {
            keyId = Guid.Empty;
            if (!tenants.TryGetValue(tenantId, out var entries) || !entries.Slots.TryGetValue((kind, owner), out var slot))
                return false;
            if (slot.Expires <= Now())
            {
                entries.Slots.Remove((kind, owner));
                return false;
            }
            keyId = slot.KeyId;
            return true;
        }
    }

    /// <summary>Remembers which key an owner's slot uses.</summary>
    public void PutSlot(Guid tenantId, KeyKind kind, string owner, Guid keyId)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Of(tenantId).Slots[(kind, owner)] = (keyId, Now() + Ticks(timeToLive));
        }
    }

    /// <summary>The version the tenant's cached keys were filled under and when it was last compared with the database; false when nothing was filled.</summary>
    public bool TryGetVersion(Guid tenantId, out long version, out long checkedAt)
    {
        lock (gate)
        {
            version = 0;
            checkedAt = 0;
            if (!tenants.TryGetValue(tenantId, out var entries) || entries.Version is not { } known)
                return false;
            version = known;
            checkedAt = entries.CheckedAt;
            return true;
        }
    }

    /// <summary>Records the version the tenant's keys are under and the time it was read.</summary>
    public void SetVersion(Guid tenantId, long version)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var entries = Of(tenantId);
            entries.Version = version;
            entries.CheckedAt = Now();
        }
    }

    /// <summary>The time since a timestamp of this cache (<see cref="Now"/>).</summary>
    public TimeSpan Elapsed(long timestamp) => Now() - timestamp is var ticks and >= 0 ? TimeSpan.FromTicks(ticks) : TimeSpan.MaxValue; // set back: unknown, so stale

    /// <summary>Zeroes and drops every key of a tenant, and forgets its version.</summary>
    public void Clear(Guid tenantId)
    {
        lock (gate)
        {
            if (!tenants.Remove(tenantId, out var entries))
                return;
            foreach (var entry in entries.Keys.Values)
                CryptographicOperations.ZeroMemory(entry.Key);
        }
    }

    /// <summary>Zeroes and drops everything.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var entries in tenants.Values)
                foreach (var entry in entries.Keys.Values)
                    CryptographicOperations.ZeroMemory(entry.Key);
            tenants.Clear();
        }
    }

    private TenantEntries Of(Guid tenantId)
    {
        if (!tenants.TryGetValue(tenantId, out var entries))
            tenants[tenantId] = entries = new TenantEntries();
        return entries;
    }

    private static void Drop(TenantEntries entries, Guid keyId, Entry entry)
    {
        CryptographicOperations.ZeroMemory(entry.Key);
        entries.Keys.Remove(keyId);
    }

    // Expired keys that nobody asks for again are dropped when something is cached, so an idle tenant does not keep keys in memory.
    private void Sweep(long now)
    {
        foreach (var entries in tenants.Values)
        {
            foreach (var (id, entry) in entries.Keys.Where(pair => pair.Value.Expires <= now).ToArray())
                Drop(entries, id, entry);
            foreach (var slot in entries.Slots.Where(pair => pair.Value.Expires <= now).Select(static pair => pair.Key).ToArray())
                entries.Slots.Remove(slot);
        }
    }

    private static long Ticks(TimeSpan time) => time.Ticks;

    /// <summary>The cache clock: UTC ticks of the injected clock, so a test clock moves it.</summary>
    public long Now() => clock.GetUtcNow().UtcTicks;
}
