using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>The integer ids one database gives the classes of a hierarchy with a legacy type column (card P1.F20.7).</summary>
/// <remarks>
/// Internal: one instance per hierarchy of a bound model, so per data layer, filled when the database is activated. A name can have several
/// rows (the table need not forbid it): every id reads as the class and the lowest is written.
/// </remarks>
/// <param name="root">The entity id of the root class.</param>
/// <param name="table">The type table and its columns.</param>
internal sealed class SpoLegacyTypeIds(Guid root, SpoLegacyTypeColumn table)
{
    // Provisional: read in an application's transaction that added rows, which its rollback can take away again (card P1.CR.6).
    private sealed record Map(Dictionary<Guid, int[]> Ids, Dictionary<int, Guid> Types, bool Provisional);

    private Map? map;

    public Guid Root { get; } = root;

    /// <summary>The type table and its columns, for a statement that is stored and finds the ids by name (a view, card P1.CR.6).</summary>
    public SpoLegacyTypeColumn Table { get; } = table;

    /// <summary>The type name of each class of the hierarchy, as its row in the type table has it; set once when the model is bound.</summary>
    public IReadOnlyDictionary<Guid, string> Names { get; set; } = new Dictionary<Guid, string>();

    /// <summary>
    /// Takes the ids of a database; false when other ids were taken before (another database). Ids taken as provisional are replaced by the
    /// next read instead of compared with it, since the rows they came from may be gone.
    /// </summary>
    /// <param name="ids">The ids of each class.</param>
    /// <param name="added">Whether this read added rows inside an application's transaction: the ids are provisional.</param>
    /// <param name="inTransaction">Whether this read ran inside an application's transaction: provisional ids it sees stay provisional.</param>
    public bool Take(Dictionary<Guid, int[]> ids, bool added = false, bool inTransaction = false)
    {
        var types = new Dictionary<int, Guid>();
        foreach (var (type, numbers) in ids)
            foreach (var number in numbers)
                if (!types.TryAdd(number, type))
                    return false;
        while (true)
        {
            var kept = Volatile.Read(ref map);
            var next = new Map(ids, types, added || (inTransaction && kept is { Provisional: true }));
            if (kept is { Provisional: false })
                return kept.Types.Count == next.Types.Count && kept.Types.All(p => next.Types.TryGetValue(p.Key, out var type) && type == p.Value);
            if (ReferenceEquals(Interlocked.CompareExchange(ref map, next, kept), kept))
                return true;
        }
    }

    private Map Loaded => Volatile.Read(ref map) ?? throw new InvalidOperationException("The type ids of the database are not read yet.");

    public IReadOnlyList<int> IdsOf(Guid type) => Loaded.Ids[type];

    public int WriteId(Guid type) => Loaded.Ids[type][0];

    public bool TryTypeOf(int id, out Guid type) => Loaded.Types.TryGetValue(id, out type);
}
