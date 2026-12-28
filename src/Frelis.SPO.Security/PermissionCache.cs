using System.Collections.Concurrent;

namespace Frelis.SPO.Security;

/// <summary>The immutable permission sets shared by one security runtime, keyed by tenant and security version.</summary>
internal sealed class PermissionCache(int capacity)
    : TenantClockCache<PermissionKey, EffectivePermissions>(capacity, static key => key.Tenant);

/// <summary>A bounded, tenant-keyed cache with second-chance eviction and lock-free reads.</summary>
/// <remarks>
/// A hit sets a use bit. When the cache is full the hand passes over the slots, clearing use bits, until it finds an unused
/// entry. New entries start unused. A tenant invalidation visits only that tenant's entries. Changes to the slots and tenant
/// index share a lock so the capacity holds under concurrent additions.
/// </remarks>
internal class TenantClockCache<TKey, TValue> where TKey : notnull where TValue : class
{
    private sealed class Entry(TKey key, TValue value, int slot)
    {
        internal TKey Key { get; } = key;

        internal TValue Value = value;

        internal int Slot { get; } = slot;

        // 1 when the entry was asked for since the hand last passed it.
        internal int Used;
    }

    private readonly ConcurrentDictionary<TKey, Entry> entries = new();
    private readonly Dictionary<Guid, HashSet<Entry>> byTenant = [];
    private readonly Func<TKey, Guid> tenantOf;
    private readonly Lock gate = new();
    // The clock: grows up to the capacity, so a large bound costs nothing until it is used. A null slot is free and listed in `free`.
    private readonly List<Entry?> slots = [];
    private readonly Stack<int> free = new();
    private int hand;
    private int count;

    /// <summary>Makes an empty cache.</summary>
    /// <param name="capacity">The most entries it keeps; at least 1.</param>
    internal TenantClockCache(int capacity, Func<TKey, Guid> tenantOf)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        this.tenantOf = tenantOf;
    }

    /// <summary>The most entries the cache keeps.</summary>
    internal int Capacity { get; }

    /// <summary>How many entries it holds now; never more than <see cref="Capacity"/>.</summary>
    internal int Count => Volatile.Read(ref count);

    /// <summary>The entry for a key, or false. Takes no lock and allocates nothing.</summary>
    internal bool TryGet(in TKey key, out TValue value)
    {
        if (entries.TryGetValue(key, out var entry))
        {
            // Written only when it changes, so the hits of many threads on one entry do not keep writing its cache line.
            if (Volatile.Read(ref entry.Used) == 0)
                Volatile.Write(ref entry.Used, 1);
            value = Volatile.Read(ref entry.Value);
            return true;
        }
        value = null!; // Safe: the caller reads it only when the call returns true.
        return false;
    }

    /// <summary>Adds an entry; keeps the existing value unless replacement is requested.</summary>
    /// <returns>The instance the cache holds for the key.</returns>
    internal TValue Add(in TKey key, TValue value, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (gate)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                Volatile.Write(ref existing.Used, 1);
                if (replace)
                    Volatile.Write(ref existing.Value, value);
                return existing.Value;
            }
            var slot = FreeSlot();
            var entry = new Entry(key, value, slot);
            var tenant = tenantOf(key);
            if (!byTenant.TryGetValue(tenant, out var owned))
                byTenant.Add(tenant, owned = []);
            owned.Add(entry);
            slots[slot] = entry;
            entries[key] = entry;
            Volatile.Write(ref count, count + 1);
            return value;
        }
    }

    internal void Remove(in TKey key)
    {
        lock (gate)
            if (entries.TryGetValue(key, out var entry))
                Remove(entry);
    }

    /// <summary>Drops every entry of one tenant (a change of security data in this instance).</summary>
    internal void EvictTenant(Guid tenant)
    {
        lock (gate)
            if (byTenant.Remove(tenant, out var owned))
                foreach (var entry in owned)
                    Free(entry);
    }

    // Under the lock: a free slot, a new one while below the bound, otherwise the slot of the entry the clock evicts.
    private int FreeSlot()
    {
        if (free.TryPop(out var slot))
            return slot;
        if (slots.Count < Capacity)
        {
            slots.Add(null);
            return slots.Count - 1;
        }
        // Full and no slot is free, so every slot holds an entry; at most one turn clears every bit, the next finds an unused entry.
        while (true)
        {
            var entry = slots[hand]!; // Safe: no free slot means every slot is taken (see above).
            hand = (hand + 1) % slots.Count;
            if (Volatile.Read(ref entry.Used) != 0)
            {
                Volatile.Write(ref entry.Used, 0);
                continue;
            }
            Remove(entry);
            return free.Pop();
        }
    }

    private void Remove(Entry entry)
    {
        var tenant = tenantOf(entry.Key);
        var owned = byTenant[tenant];
        owned.Remove(entry);
        if (owned.Count == 0)
            byTenant.Remove(tenant);
        Free(entry);
    }

    private void Free(Entry entry)
    {
        entries.TryRemove(entry.Key, out _);
        slots[entry.Slot] = null;
        free.Push(entry.Slot);
        Volatile.Write(ref count, count - 1);
    }
}
