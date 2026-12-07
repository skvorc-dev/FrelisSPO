using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The objects one load of an ObjectSpace returned together (D-83, card P1.F5c.4b): the list a lazy load batches over. The first
/// read of an unloaded reference or collection loads it for its owner only; the read of the same property of a second member loads
/// it for every member that still lacks it, in one keyed query.
/// </summary>
/// <remarks>
/// One small object shared by its members; a member knows its group and its place in it, so leaving costs one array write. A group
/// holds only objects that are tracked and not marked for delete: an object that leaves the ObjectSpace, is marked for delete, is
/// reloaded on its own or is returned by a newer load leaves the group. Not thread-safe, like the ObjectSpace it belongs to.
/// </remarks>
internal sealed class LoadGroup(int capacity)
{
    private const byte Untouched = 0;
    private const byte TouchedOnce = 1;
    private const byte Batched = 2;

    // Created with the first member, at the size the load expects. Null once nothing is left to batch, or when the load that built
    // the group failed.
    private SPOLiteObject?[]? members = [];
    private int count;
    // What happened to each association of the members' class, by its position in the metadata; created by the first lazy read.
    private byte[]? touched;
    private int batched;
    private bool closed;

    /// <summary>The places handed out so far; a member that left keeps its place empty.</summary>
    internal int Count => count;

    /// <summary>Whether the group still holds its member list.</summary>
    internal bool HoldsMembers => members is not null;

    /// <summary>Adds a member while the load runs and returns its place, for <see cref="Remove"/>.</summary>
    public int Add(SPOLiteObject member)
    {
        if (members is null)
            return 0;
        if (count == members.Length)
            Array.Resize(ref members, count == 0 ? Math.Max(capacity, 1) : count * 2);
        members[count] = member;
        // A member that arrives after a property was batched (a load hook read it between two statements of one load) lacks that
        // property: the next read of it batches again.
        if (batched != 0)
        {
            for (var i = 0; i < touched!.Length; i++) // Safe: batched is counted only where touched exists.
                if (touched[i] == Batched)
                    touched[i] = TouchedOnce;
            batched = 0;
        }
        return count++;
    }

    /// <summary>The load knows that <paramref name="more"/> members follow: the list gets exactly that room, once.</summary>
    public void Reserve(int more)
    {
        if (members is { } list && list.Length < count + more)
            Array.Resize(ref members, count + more);
    }

    /// <summary>The member at <paramref name="place"/> left the group.</summary>
    public void Remove(int place)
    {
        if (members is { } list && (uint)place < (uint)list.Length)
            list[place] = null;
    }

    /// <summary>The load ended: no member is added any more, and the list keeps no unused room worth freeing.</summary>
    public void Close()
    {
        closed = true;
        // A load hook may have batched every property while the load still ran.
        if (touched is not null && batched == touched.Length)
            members = null;
        else if (members is { } list && count <= list.Length - (list.Length >> 2) && count < list.Length)
            Array.Resize(ref members, count);
    }

    /// <summary>The load failed: its new objects are not tracked, so the group holds nobody and never batches.</summary>
    public void Drop() => members = null;

    /// <summary>
    /// A member's property number <paramref name="association"/> (of <paramref name="associations"/>) is read and not loaded. Returns
    /// nothing for "load it for that member alone": the first read of the property in this group, or nothing is left to batch. Returns
    /// the places of the group for "load it for every member that lacks it": the read of a second member.
    /// </summary>
    public ReadOnlySpan<SPOLiteObject?> Touch(int association, int associations)
    {
        if (members is not { } list)
            return default;
        touched ??= new byte[associations];
        // A group is the list of one class; a property it does not know is loaded for its owner alone.
        if ((uint)association >= (uint)touched.Length)
            return default;
        if (touched[association] != TouchedOnce)
        {
            if (touched[association] == Untouched)
                touched[association] = TouchedOnce;
            return default;
        }
        touched[association] = Batched;
        // Every property of the class is batched: the list has no further use, so the group lets go of it.
        if (++batched == touched.Length && closed)
            members = null;
        return list.AsSpan(0, count);
    }
}
