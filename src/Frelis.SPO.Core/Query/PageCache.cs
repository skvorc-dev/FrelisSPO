namespace Frelis.SPO.Core.Query;

/// <summary>A page the server-mode collection holds: its rows and the cursor of the page after it, when the page was read by keyset (card P1.F18.7b).</summary>
internal readonly record struct CachedPage<T>(T[] Rows, string? NextCursor);

/// <summary>A small least-recently-used cache of pages by page number (cards P1.F18.7a and P1.F18.7b).</summary>
internal sealed class PageCache<T>(int capacity)
{
    private readonly Dictionary<int, LinkedListNode<(int Page, CachedPage<T> Entry)>> index = [];
    private readonly LinkedList<(int Page, CachedPage<T> Entry)> order = new(); // most recently used first

    public bool TryGet(int page, out CachedPage<T> entry)
    {
        if (index.TryGetValue(page, out var node))
        {
            order.Remove(node);
            order.AddFirst(node);
            entry = node.Value.Entry;
            return true;
        }
        entry = default;
        return false;
    }

    public void Add(int page, CachedPage<T> entry)
    {
        if (index.TryGetValue(page, out var existing))
        {
            order.Remove(existing);
            index.Remove(page);
        }
        index[page] = order.AddFirst((page, entry));
        while (order.Count > capacity)
        {
            index.Remove(order.Last!.Value.Page); // Safe: Count > capacity >= 1, so there is a last node.
            order.RemoveLast();
        }
    }

    public void Clear()
    {
        index.Clear();
        order.Clear();
    }
}
