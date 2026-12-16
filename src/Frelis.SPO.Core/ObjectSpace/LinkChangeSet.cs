using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The links of many-to-many associations that an ObjectSpace added or removed and has not committed yet (D-83, card P1.F5c.6): one
/// entry per pair of objects and association. A link that is added and then removed, or removed and then added, is no change.
/// </summary>
/// <remarks>
/// The pair is held by its two objects, not by their keys: the <c>Id</c> of a new object may still change before the commit.
/// Entries keep the order in which they were first made. Not thread-safe, like the ObjectSpace it belongs to.
/// </remarks>
internal sealed class LinkChangeSet
{
    /// <summary>One pending change: the link table, the objects of its first and second column, and whether the link is added or removed.</summary>
    internal readonly record struct Change(SchemaLink Link, SPOLiteObject First, SPOLiteObject Second, bool Added);

    private readonly record struct Pair(SchemaLink Link, SPOLiteObject First, SPOLiteObject Second);

    private sealed class ByInstance : IEqualityComparer<Pair>
    {
        public bool Equals(Pair x, Pair y) => ReferenceEquals(x.Link, y.Link) && ReferenceEquals(x.First, y.First) && ReferenceEquals(x.Second, y.Second);

        public int GetHashCode(Pair pair) => HashCode.Combine(RuntimeHelpers.GetHashCode(pair.Link), RuntimeHelpers.GetHashCode(pair.First), RuntimeHelpers.GetHashCode(pair.Second));
    }

    private readonly Dictionary<Pair, bool> added = new(new ByInstance());
    private readonly List<Pair> order = [];

    public int Count => added.Count;

    /// <summary>Records that the link was added or removed; the opposite of a pending change cancels it.</summary>
    public void Record(SchemaLink link, SPOLiteObject first, SPOLiteObject second, bool add)
    {
        var pair = new Pair(link, first, second);
        if (added.TryGetValue(pair, out var was))
        {
            if (was != add)
            {
                added.Remove(pair);
                order.Remove(pair);
            }
            return;
        }
        added[pair] = add;
        order.Add(pair);
    }

    /// <summary>The pending direction of this pair, or null when the persisted link is unchanged.</summary>
    public bool? PendingChange(SchemaLink link, SPOLiteObject first, SPOLiteObject second) =>
        added.TryGetValue(new Pair(link, first, second), out var change) ? change : null;

    /// <summary>The pending changes, in the order they were made.</summary>
    public IEnumerable<Change> All()
    {
        foreach (var pair in order)
            yield return new Change(pair.Link, pair.First, pair.Second, added[pair]);
    }

    /// <summary>Drops the changes for which <paramref name="match"/> holds: written by a commit, or about an object that is gone.</summary>
    public void RemoveWhere(Func<Change, bool> match)
    {
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var pair = order[i];
            if (!match(new Change(pair.Link, pair.First, pair.Second, added[pair])))
                continue;
            added.Remove(pair);
            order.RemoveAt(i);
        }
    }

    public void Clear()
    {
        added.Clear();
        order.Clear();
    }
}
