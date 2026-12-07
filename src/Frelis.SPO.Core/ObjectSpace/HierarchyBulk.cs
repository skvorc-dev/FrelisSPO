using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The set-based statements of <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> on a class of a hierarchy (card P1.F2b.10, D-84, D-137). Pure:
/// it builds the command from the class's tables and the statement's scoped filter, and runs nothing.
/// </summary>
/// <remarks>
/// <para>
/// When the class and every class below it live in the root's table, the command is the plain one with the class's type condition in its
/// filter. Otherwise each table that changes gets its own statement, which selects its rows by key from the class's joined read: an update
/// writes each level that has an assignment (the root carries the version and the stamps), a hard delete removes the own tables of the
/// classes below first, then those of the class's chain bottom-up, and the root's row last, as the foreign keys need.
/// </para>
/// <para>
/// Each statement sees the rows as the ones before it left them, so a shape whose earlier statement would change which rows a later one
/// selects is refused with <see cref="SpoObjectSpaceException.BulkOnHierarchy"/> (SPO1190): an assignment that reads a field of another
/// table, an update that changes fields its own filter reads in more than one table, and a hard delete whose filter reads a field of an own
/// table of the class's chain. Nothing has run then.
/// </para>
/// </remarks>
internal static class HierarchyBulk
{
    /// <summary>Builds the command.</summary>
    /// <param name="info">The class the statement names (it has levels).</param>
    /// <param name="scoped">The statement's filter over the class's read table: the row scope, the type condition, the query's filter and the restrictions.</param>
    /// <param name="sets">The assignments with the system columns, or null for a hard delete.</param>
    /// <param name="before">The deletes of link rows, which run first.</param>
    /// <param name="ownerOf">The class whose own table a table is, for the order of a hard delete.</param>
    /// <param name="scope">The row scope of a statement on one table of the class (a view): the tenant and the companies in front of the filter.</param>
    public static BulkCommand Build(EntityInfo info, SpoPredicate? scoped, IReadOnlyList<BulkAssignment>? sets,
        IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> before, Func<SchemaTable, EntityInfo?> ownerOf, Func<SchemaTable, SpoPredicate, SpoPredicate> scope)
    {
        var read = info.Table.ReadAs!; // Safe: every class with levels reads through its root's table or a read shape.
        if (read.Shape is not { } shape)
            return new BulkCommand(read.StoredTable ?? read, scoped, sets, before);
        // Card P1.F18.25: a subtype probe (a read filter may bring one) reads columns of tables an earlier statement may change.
        if (Probes(scoped))
            throw Refused(info, "subtype condition");

        // Card P1.F2b.10: in tenant or company mode the statements go to the stored tables, and the keys come from the stored joined read.
        var storedRead = read.StoredTable ?? read;
        var levels = info.Levels!; // Safe: the class has levels.
        var filtered = new HashSet<(int Level, string Column)>();
        foreach (var column in ColumnsOf(scoped))
            filtered.Add((LevelOf(storedRead, storedRead.Shape!, column), column)); // Safe: the stored read of a read shape is one too.
        var rootOnly = filtered.All(static c => c.Level == 0);
        var key = read.PrimaryKey.Single(); // Safe: the key of a hierarchy's views is the Id alone (D-84); the tenant leads only stored keys.
        SpoPredicate ByKey(SchemaTable table) => scope(table, new SpoSubqueryPredicate(table.PrimaryKey.Single(), storedRead, key, scoped));
        SpoPredicate? Where(int level) => level == 0 && rootOnly ? scoped : ByKey(levels[level].Table);
        static SchemaTable Stored(SchemaTable table) => table.StoredTable ?? table;

        if (sets is null)
        {
            // An own table of the chain loses its rows before the root's, and the root's key selection needs them while it is evaluated.
            if (!rootOnly)
                throw Refused(info, "filter on a field of an own table");
            var leading = new List<BulkStatement>();
            var below = shape.Levels.Skip(levels.Count).Select(static l => l.Table)
                .OrderByDescending(t => ownerOf(t)?.Levels?.Count ?? 0).ToList();
            foreach (var table in below)
                leading.Add(new BulkStatement(Stored(table), ByKey(table), null));
            for (var level = levels.Count - 1; level > 0; level--)
                leading.Add(new BulkStatement(Stored(levels[level].Table), ByKey(levels[level].Table), null));
            return new BulkCommand(Stored(levels[0].Table), scoped, null, before) { Leading = leading };
        }

        var columns = info.Table.Columns;
        var byLevel = new SortedDictionary<int, List<BulkAssignment>>();
        foreach (var assignment in sets)
        {
            var level = info.LevelOf(IndexOf(columns, assignment.Column));
            // A statement writes one table, and SET reads the row of that table only.
            foreach (var source in BulkTranslator.ColumnsRead(assignment.Value))
                if (info.LevelOf(IndexOf(columns, source)) != level)
                    throw Refused(info, "assignment from a field of another table");
            if (!byLevel.TryGetValue(level, out var list))
                byLevel[level] = list = [];
            list.Add(assignment);
        }
        // The table whose new values the filter reads goes last, so the statements before it still select the same rows.
        var changesFilter = byLevel.Where(p => p.Value.Exists(a => filtered.Contains((p.Key, a.Column)))).Select(static p => p.Key).ToList();
        if (changesFilter.Count > 1)
            throw Refused(info, "filter on fields it changes in more than one table");
        var order = byLevel.Keys.Where(l => !changesFilter.Contains(l)).OrderByDescending(static l => l).Concat(changesFilter).ToList();
        var main = order[^1];
        var statements = order.Take(order.Count - 1).Select(l => new BulkStatement(Stored(levels[l].Table), Where(l), byLevel[l])).ToList();
        return new BulkCommand(Stored(levels[main].Table), Where(main), byLevel[main], before) { Leading = statements };
    }

    private static bool Probes(SpoPredicate? predicate) => predicate switch
    {
        SpoSubqueryPredicate or SpoSubtypePredicate => true,
        SpoAndPredicate a => Probes(a.Left) || Probes(a.Right),
        SpoOrPredicate o => Probes(o.Left) || Probes(o.Right),
        SpoNotPredicate n => Probes(n.Operand),
        _ => false,
    };

    private static SpoObjectSpaceException Refused(EntityInfo info, string reason) =>
        new(SpoObjectSpaceException.BulkOnHierarchy, CoreMessages.ObjectSpaceBulkOnHierarchy(info.Metadata.ClrName, reason));

    private static int IndexOf(IReadOnlyList<SchemaColumn> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
            if (string.Equals(columns[i].Name, name, StringComparison.Ordinal))
                return i;
        throw new ArgumentException(name, nameof(name));
    }

    // The level of a column the filter names: a name repeated in descendants' tables means the class's own chain's, root first (as the renderer).
    private static int LevelOf(SchemaTable read, SchemaReadShape shape, string column) => shape.LevelOfColumn[IndexOf(read.Columns, column)];

    /// <summary>The columns of the filtered table a predicate reads, not those inside a sub-select of another table.</summary>
    internal static IEnumerable<string> ColumnsOf(SpoPredicate? predicate)
    {
        switch (predicate)
        {
            case null or SpoConstantPredicate:
                yield break;
            case SpoComparisonPredicate c:
                yield return c.Column;
                break;
            case SpoColumnComparisonPredicate c:
                yield return c.Column;
                yield return c.OtherColumn;
                break;
            case SpoStringMatchPredicate s:
                yield return s.Column;
                break;
            case SpoNullCheckPredicate n:
                yield return n.Column;
                break;
            case SpoTypePredicate t:
                yield return t.Column;
                break;
            case SpoSubqueryPredicate q:
                yield return q.Column;
                break;
            case SpoCollectionPredicate c:
                yield return c.OwnerColumn; // the children's own columns are those of another table
                break;
            case SpoScopePredicate s:
                yield return s.Column;
                break;
            case SpoCompanyScopePredicate s:
                yield return s.Column;
                break;
            case SpoKeyInPredicate k:
                foreach (var column in k.Columns)
                    yield return column;
                break;
            case SpoNotPredicate n:
                foreach (var column in ColumnsOf(n.Operand))
                    yield return column;
                break;
            case SpoAndPredicate a:
                foreach (var column in ColumnsOf(a.Left).Concat(ColumnsOf(a.Right)))
                    yield return column;
                break;
            case SpoOrPredicate o:
                foreach (var column in ColumnsOf(o.Left).Concat(ColumnsOf(o.Right)))
                    yield return column;
                break;
            default:
                throw new ArgumentException(predicate.GetType().Name, nameof(predicate));
        }
    }
}
