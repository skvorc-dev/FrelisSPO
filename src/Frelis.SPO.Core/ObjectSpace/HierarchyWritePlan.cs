using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// Which tables a save of one object of a hierarchy touches, in which order, and with which fields (D-84, card P1.F2b.4). Pure: it reads
/// metadata and the schema's table map, and runs no statement.
/// </summary>
/// <remarks>
/// A level is one table of the object's chain, from the root's down: the root's table, then the own table of each class that has one. The
/// parent-table classes in between add their fields to the level of the nearest ancestor that has a table. Insert writes the levels in order,
/// an update writes the root level first (it carries the version, the modified stamp and "by", also when only an own-table column changed)
/// and then each other level that has a changed field, a hard delete removes the levels in reverse order.
/// </remarks>
internal static class HierarchyWritePlan
{
    /// <summary>One table of the chain: its index in the schema's entity tables and the field numbers stored in it for this object's class.</summary>
    internal sealed record Level(int Table, IReadOnlyList<int> FieldNumbers, bool IsRoot);

    private const int IdFieldNumber = BaseFieldNumbers.Id;

    /// <summary>The levels of <paramref name="concrete"/> (an index into <paramref name="entities"/>), root first.</summary>
    public static IReadOnlyList<Level> Levels(IReadOnlyList<EntityMetadata> entities, int concrete, SchemaBuilder.TableMap map)
    {
        var chain = new List<int>();
        var byId = new Dictionary<EntityId, int>(entities.Count);
        for (var i = 0; i < entities.Count; i++)
            byId[entities[i].Id] = i;
        for (int at = concrete; ; at = byId[entities[at].Hierarchy!.ParentId])
        {
            chain.Add(at);
            if (entities[at].Hierarchy is null)
                break;
        }
        chain.Reverse();

        var levels = new List<(int Table, List<int> Numbers)>();
        foreach (var index in chain)
        {
            var entity = entities[index];
            var table = map.Own[index];
            // A root stores every field it has; a derived class stores its own (and, in an own table, its key).
            var numbers = entity.Properties
                .Where(p => entity.Hierarchy is null || SchemaBuilder.IsOwn(entity, p) || (p.Number == IdFieldNumber && entity.Hierarchy.Mode == SpoInheritance.OwnTable))
                // Card P1.F2b.12: the columns of a value type's members count by their packed numbers, the property's own number stays.
                .SelectMany(static p => p.ValueType is { } valueType ? valueType.Members.Select(m => ValueMemberNumbers.Of(p.Number, m.Number)).Prepend(p.Number) : [p.Number]);
            if (levels.Count > 0 && levels[^1].Table == table)
                levels[^1].Numbers.AddRange(numbers);
            else
                levels.Add((table, [.. numbers]));
        }
        return [.. levels.Select((l, i) => new Level(l.Table, l.Numbers, i == 0))];
    }

    /// <summary>The levels an update writes: the root's always, the others only when one of their fields changed.</summary>
    public static IReadOnlyList<Level> ForUpdate(IReadOnlyList<Level> levels, IReadOnlySet<int> changed) =>
        [.. levels.Where(l => l.IsRoot || l.FieldNumbers.Any(changed.Contains))];

    /// <summary>The levels a hard delete removes, own tables first and the root row last.</summary>
    public static IReadOnlyList<Level> ForDelete(IReadOnlyList<Level> levels) => [.. levels.Reverse()];

    /// <summary>
    /// The properties of <paramref name="concrete"/> that cannot be null in C# but are stored in a nullable column of a parent table: rows of other
    /// classes of that table have no value, so only the save checks them (null is a typed error naming entity and property, before any statement).
    /// </summary>
    public static IReadOnlyList<PropertyMetadata> RequiredInNullableColumns(IReadOnlyList<EntityMetadata> entities, int concrete)
    {
        var byId = new Dictionary<EntityId, EntityMetadata>(entities.Count);
        foreach (var e in entities)
            byId[e.Id] = e;
        var result = new List<PropertyMetadata>();
        for (var entity = entities[concrete]; entity.Hierarchy is { } hierarchy; entity = byId[hierarchy.ParentId])
        {
            if (hierarchy.Mode == SpoInheritance.ParentTable)
                result.AddRange(entity.Properties.Where(p => SchemaBuilder.IsOwn(entity, p) && !p.IsNullable));
        }
        return result;
    }
}
