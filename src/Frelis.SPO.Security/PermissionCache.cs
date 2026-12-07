using System.Collections.Concurrent;

namespace Frelis.SPO.Security;

/// <summary>
/// The compiled permission sets of one security runtime (card P1.F14.5, D-89, D-149): at most <see cref="Capacity"/> entries, one shared immutable
/// <see cref="EffectivePermissions"/> per <see cref="PermissionKey"/>. Safe to use from any thread.
/// </summary>
/// <remarks>
/// <para><b>Eviction: a clock (second chance).</b> A hit only sets the entry's "used" bit, so a lookup takes no lock and allocates nothing; an LRU list
/// would have to be reordered under a lock on every hit. When the cache is full, an add moves the hand around the slots: a used entry loses its bit and
/// stays, the first unused one goes. New entries start unused, so a flood of one-off keys (random external role sets) evicts itself before it evicts
/// the sets that active contexts keep asking for. Adds and evictions take one lock, so the bound holds under any number of racing adds; an add follows
/// a compile, which costs far more than the lock.</para>
/// <para>There is no eviction by age: the key holds the tenant's version, so the sets of an older version are simply never asked for again and the clock
/// or <see cref="EvictTenant"/> frees them. Dropping an entry never changes it: an ObjectSpace that holds it keeps a valid, unchanged set.</para>
/// </remarks>
internal sealed class PermissionCache
{
    private sealed class Entry(PermissionKey key, EffectivePermissions permissions, int slot)
    {
        internal PermissionKey Key { get; } = key;

        internal EffectivePermissions Permissions { get; } = permissions;

        internal int Slot { get; } = slot;

        // 1 when the entry was asked for since the hand last passed it.
        internal int Used;
    }

    private readonly ConcurrentDictionary<PermissionKey, Entry> entries = new();
    private readonly Lock gate = new();
    // The clock: grows up to the capacity, so a large bound costs nothing until it is used. A null slot is free and listed in `free`.
    private readonly List<Entry?> slots = [];
    private readonly Stack<int> free = new();
    private int hand;
    private int count;

    /// <summary>Makes an empty cache.</summary>
    /// <param name="capacity">The most entries it keeps; at least 1.</param>
    internal PermissionCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    /// <summary>The most entries the cache keeps.</summary>
    internal int Capacity { get; }

    /// <summary>How many entries it holds now; never more than <see cref="Capacity"/>.</summary>
    internal int Count => Volatile.Read(ref count);

    /// <summary>The entry for a key, or false. Takes no lock and allocates nothing.</summary>
    internal bool TryGet(in PermissionKey key, out EffectivePermissions permissions)
    {
        if (entries.TryGetValue(key, out var entry))
        {
            // Written only when it changes, so the hits of many threads on one entry do not keep writing its cache line.
            if (Volatile.Read(ref entry.Used) == 0)
                Volatile.Write(ref entry.Used, 1);
            permissions = entry.Permissions;
            return true;
        }
        permissions = null!; // Safe: the caller reads it only when the call returns true.
        return false;
    }

    /// <summary>Adds an entry; when the key is there already the existing entry is kept and returned (one instance per key).</summary>
    /// <returns>The instance the cache holds for the key.</returns>
    internal EffectivePermissions Add(in PermissionKey key, EffectivePermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        lock (gate)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                Volatile.Write(ref existing.Used, 1);
                return existing.Permissions;
            }
            var slot = FreeSlot();
            var entry = new Entry(key, permissions, slot);
            slots[slot] = entry;
            entries[key] = entry;
            Volatile.Write(ref count, count + 1);
            return permissions;
        }
    }

    /// <summary>Drops every entry of one tenant (a change of security data in this instance).</summary>
    internal void EvictTenant(Guid tenant)
    {
        lock (gate)
        {
            for (var i = 0; i < slots.Count; i++)
                if (slots[i] is { } entry && entry.Key.Tenant == tenant)
                    Remove(entry);
        }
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
        entries.TryRemove(entry.Key, out _);
        slots[entry.Slot] = null;
        free.Push(entry.Slot);
        Volatile.Write(ref count, count - 1);
    }
}
