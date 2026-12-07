using System.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

// D-96, card P1.F6.A11: the identity map holds each tracked record once. The record carries its own key, so the map is a set of records that
// is looked up by key, and an entry costs one reference (a dictionary keyed by MapKey stored the 32-byte key next to the record again).
internal sealed partial class SpoObjectSpace
{
    // Equality of two records is that of their keys; a lookup by key needs no record (the alternate lookup of HashSet).
    private sealed class MapComparer : IEqualityComparer<Tracked>, IAlternateEqualityComparer<MapKey, Tracked>
    {
        public static readonly MapComparer Instance = new();

        public bool Equals(Tracked? x, Tracked? y) => ReferenceEquals(x, y) || (x is not null && y is not null && x.MapKey.Equals(y.MapKey));

        public int GetHashCode(Tracked obj) => obj.MapKey.GetHashCode();

        public bool Equals(MapKey alternate, Tracked other) => alternate.Equals(other.MapKey);

        public int GetHashCode(MapKey alternate) => alternate.GetHashCode();

        // The map never creates a record from a key.
        public Tracked Create(MapKey alternate) => throw new NotSupportedException();
    }

    // The tracked objects by (entity identity, key). A record's key must not change while it is in the map: remove it first, as a re-key does.
    private sealed class IdentityMap
    {
        private readonly HashSet<Tracked> set = new(MapComparer.Instance);
        private const int LastOrder = (1 << 24) - 1; // the order is kept in 24 bits of the record
        private int lastOrder;
        private bool keepsVersions; // the ObjectSpace has had a child (D-82, card P1.F5b.2a)

        /// <summary>From now on every tracked object, and every one tracked later, counts the writes of its slots.</summary>
        public void KeepVersions()
        {
            if (keepsVersions)
                return;
            keepsVersions = true;
            foreach (var tracked in set)
                tracked.Entity.SpoStartVersions();
        }

        public int Count => set.Count;

        /// <summary>Every tracked record, in no order.</summary>
        public IEnumerable<Tracked> Values => set;

        public bool TryGetValue(MapKey key, out Tracked tracked) => set.GetAlternateLookup<MapKey>().TryGetValue(key, out tracked!);

        public bool ContainsKey(MapKey key) => set.GetAlternateLookup<MapKey>().Contains(key);

        public Tracked this[MapKey key]
        {
            get => TryGetValue(key, out var tracked) ? tracked : throw new KeyNotFoundException();
            set
            {
                Debug.Assert(key.Equals(value.MapKey), "A record is stored under its own key.");
                set.Remove(value); // the record that held the key before
                set.Add(value);
                if (value.Order == 0) // a re-key keeps the place of the record
                    value.Order = NextOrder();
                // After the object has taken its row's values (or a copy's): only what is written from here on is counted.
                if (keepsVersions)
                    value.Entity.SpoStartVersions();
            }
        }

        // Numbers the records as the map lists them. The counter only counts up, so after 16 million records (and the many that came and
        // went) the records that are left are numbered again from 1, in the order they are listed in: the order stays consistent.
        private int NextOrder()
        {
            if (lastOrder == LastOrder)
            {
                lastOrder = 0;
                foreach (var tracked in set)
                    tracked.Order = ++lastOrder;
            }
            return ++lastOrder;
        }

        public bool Remove(MapKey key) => set.GetAlternateLookup<MapKey>().Remove(key);

        public bool Remove(MapKey key, out Tracked tracked) =>
            set.GetAlternateLookup<MapKey>() is var lookup && lookup.TryGetValue(key, out tracked!) && lookup.Remove(key);

        public void Clear() => set.Clear();

        public void EnsureCapacity(int capacity) => set.EnsureCapacity(capacity);
    }
}
