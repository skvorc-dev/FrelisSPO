namespace Frelis.SPO.Abstractions.Query;

/// <summary>The integer ids one database gives the classes of a hierarchy with a legacy type column (card P1.F20.7).</summary>
/// <remarks>
/// Internal: one instance per hierarchy of a bound model, so per data layer, filled when the database is activated. A name can have several
/// rows (the table need not forbid it): every id reads as the class and the lowest is written.
/// </remarks>
/// <param name="root">The entity id of the root class.</param>
internal sealed class SpoLegacyTypeIds(Guid root)
{
    private sealed record Map(Dictionary<Guid, int[]> Ids, Dictionary<int, Guid> Types);

    private Map? map;

    public Guid Root { get; } = root;

    /// <summary>Takes the ids of a database; false when other ids were taken before (another database).</summary>
    public bool Take(Dictionary<Guid, int[]> ids)
    {
        var types = new Dictionary<int, Guid>();
        foreach (var (type, numbers) in ids)
            foreach (var number in numbers)
                if (!types.TryAdd(number, type))
                    return false;
        var next = new Map(ids, types);
        var kept = Interlocked.CompareExchange(ref map, next, null);
        return kept is null || (kept.Types.Count == next.Types.Count && kept.Types.All(p => next.Types.TryGetValue(p.Key, out var type) && type == p.Value));
    }

    private Map Loaded => Volatile.Read(ref map) ?? throw new InvalidOperationException("The type ids of the database are not read yet.");

    public IReadOnlyList<int> IdsOf(Guid type) => Loaded.Ids[type];

    public int WriteId(Guid type) => Loaded.Ids[type][0];

    public bool TryTypeOf(int id, out Guid type) => Loaded.Types.TryGetValue(id, out type);
}
