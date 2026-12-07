using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// The provider-neutral plan of a company switch that changes tables in place with <c>ALTER TABLE</c> (D-159, card P1.F10.5c-2): the
/// catalog shape of every switched table and every referring table before the switch, and the keys, unique constraints, indexes and
/// foreign keys to drop and re-create.
/// </summary>
/// <remarks>
/// <para>
/// A provider reads the shape from its own catalog, validates every name as an identifier and refuses what it cannot rebuild; this
/// class checks what is the same everywhere: a marked table does not already have the company column, an unmarked table has it, every
/// table outside the lists that refers to a listed entity table is company-owned, and an unmarked table does not keep a reference to a
/// table that stays company-owned. Anything else fails closed (SPO1152), named by table and part.
/// </para>
/// <para>
/// Marking keeps an entity table's primary key (<c>([tenant,] id)</c>) and adds the unique key <c>([tenant,] company, id)</c> (D-156);
/// a link table's primary key leads with <c>([tenant,] company)</c>. References to a company-owned table target its unique key;
/// references to a shared table and their plain indexes stay untouched. Unmarking reverses every change and drops the company column.
/// </para>
/// </remarks>
internal static class CompanySwitchPlan
{
    /// <summary>The changes to one table during a company switch; parts that do not change are omitted.</summary>
    internal sealed record Target(
        TenantSwitchPlan.Table Before,
        bool Switched,
        bool IsLink,
        TenantSwitchPlan.Key? PrimaryKey,
        IReadOnlyList<TenantSwitchPlan.Key> DropUniques,
        IReadOnlyList<(TenantSwitchPlan.Key? Before, TenantSwitchPlan.Key After)> AddUniques,
        IReadOnlyList<TenantSwitchPlan.Index> DropIndexes,
        IReadOnlyList<(TenantSwitchPlan.Index Before, TenantSwitchPlan.Index After)> AddIndexes,
        IReadOnlyList<TenantSwitchPlan.ForeignKey> DropForeignKeys,
        IReadOnlyList<TenantSwitchPlan.ForeignKey> AddForeignKeys);

    /// <summary>The changes to the counter table during <c>EnableCompanyMode</c> or <c>DisableCompanyMode</c>.</summary>
    internal sealed record CounterTarget(
        TenantSwitchPlan.Table Before,
        TenantSwitchPlan.Key PrimaryKey,
        int SeriesKeyLength);

    /// <summary>
    /// Computes the per-table plan for <c>MarkCompanyOwned</c> or <c>UnmarkCompanyOwned</c>.
    /// </summary>
    /// <param name="switched">The catalog tables listed in <see cref="SpoMigrationOperation.Tables"/> and <see cref="SpoMigrationOperation.Links"/>, in order.</param>
    /// <param name="others">The catalog tables outside <paramref name="switched"/> that have a foreign key referring to a listed entity table.</param>
    /// <param name="entityTables">The prefixed entity table names (from <see cref="SpoMigrationOperation.Tables"/>).</param>
    /// <param name="linkTables">The prefixed link table names (from <see cref="SpoMigrationOperation.Links"/>).</param>
    /// <param name="company">The company column name.</param>
    /// <param name="tenantColumn">The tenant column name of a model in tenant mode, or null.</param>
    /// <param name="mark">True for <c>MarkCompanyOwned</c>, false for <c>UnmarkCompanyOwned</c>.</param>
    /// <param name="externalIsOwned">Whether a table outside <paramref name="switched"/> currently has the company column.</param>
    /// <param name="names">The provider's identifier comparer.</param>
    /// <param name="provider">The provider name for error messages.</param>
    /// <param name="kind">The operation kind name for error messages.</param>
    public static List<Target> Targets(
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        IReadOnlySet<string> entityTables,
        IReadOnlySet<string> linkTables,
        string company,
        string? tenantColumn,
        bool mark,
        Func<string, bool> externalIsOwned,
        IEqualityComparer<string> names,
        string provider,
        string kind)
    {
        var seen = new HashSet<string>(names);
        foreach (var table in switched)
        {
            if (!seen.Add(table.Name))
                throw TenantSwitchPlan.NotConvertible(provider, kind, table.Name, company);
            if (HasColumn(table, company, names) == mark)
                throw TenantSwitchPlan.NotConvertible(provider, kind, table.Name, company);
        }

        // Every table outside the lists that refers to a listed entity table must be company-owned; a shared table referring to a marked
        // class would leave a forbidden cross-boundary reference (D-157).
        foreach (var table in others)
        {
            if (!HasColumn(table, company, names))
            {
                var offending = table.ForeignKeys.FirstOrDefault(fk => entityTables.Contains(fk.ReferencedTable));
                throw TenantSwitchPlan.NotConvertible(provider, kind, table.Name, offending is null ? company : offending.Columns[0]);
            }
        }

        bool OwnedAfter(string referencedTable) =>
            entityTables.Contains(referencedTable) || linkTables.Contains(referencedTable)
                ? mark
                : externalIsOwned(referencedTable);

        var targets = new List<Target>(switched.Count + others.Count);
        foreach (var table in switched)
        {
            targets.Add(mark
                ? Mark(table, linkTables.Contains(table.Name), company, tenantColumn, OwnedAfter, names)
                : Unmark(table, company, OwnedAfter, names, provider, kind));
        }
        foreach (var table in others)
            targets.Add(Referring(table, entityTables, company, tenantColumn, mark, names));

        return targets;
    }

    /// <summary>Computes the plan for <c>EnableCompanyMode</c> or <c>DisableCompanyMode</c> on the counter table.</summary>
    public static CounterTarget Counter(
        TenantSwitchPlan.Table table,
        string company,
        string? tenantColumn,
        bool enable,
        IEqualityComparer<string> names,
        string provider,
        string kind)
    {
        var hasTenant = tenantColumn is not null && HasColumn(table, tenantColumn, names);
        if (!enable && !table.PrimaryKey.Columns.Any(c => names.Equals(c, company)))
            throw TenantSwitchPlan.NotConvertible(provider, kind, table.Name, company);
        var keyColumns = enable
            ? Insert(table, table.PrimaryKey.Columns, company, tenantColumn, names)
            : Remove(table.PrimaryKey.Columns, company, names);
        return new CounterTarget(table, table.PrimaryKey with { Columns = keyColumns }, SeriesKey.MaxLengthFor(hasTenant, enable));
    }

    private static Target Mark(
        TenantSwitchPlan.Table table,
        bool isLink,
        string company,
        string? tenantColumn,
        Func<string, bool> ownedAfter,
        IEqualityComparer<string> names)
    {
        var primaryKey = isLink
            ? table.PrimaryKey with { Columns = Insert(table, table.PrimaryKey.Columns, company, tenantColumn, names) }
            : null;

        var dropUniques = new List<TenantSwitchPlan.Key>(table.Uniques.Count);
        var addUniques = new List<(TenantSwitchPlan.Key? Before, TenantSwitchPlan.Key After)>(table.Uniques.Count + (isLink ? 0 : 1));
        foreach (var unique in table.Uniques)
        {
            dropUniques.Add(unique);
            addUniques.Add((unique, unique with { Columns = Insert(table, unique.Columns, company, tenantColumn, names) }));
        }
        if (!isLink)
            addUniques.Add((null, new TenantSwitchPlan.Key(string.Empty, Insert(table, table.PrimaryKey.Columns, company, tenantColumn, names))));

        var dropForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        var addForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        var references = new List<(TenantSwitchPlan.ForeignKey Original, IReadOnlyList<string> NewColumns)>(table.ForeignKeys.Count);
        foreach (var fk in table.ForeignKeys)
        {
            if (ownedAfter(fk.ReferencedTable))
            {
                var newColumns = Insert(table, fk.Columns, company, tenantColumn, names);
                var newReferenced = Insert(table, fk.ReferencedColumns, company, tenantColumn, names);
                dropForeignKeys.Add(fk);
                addForeignKeys.Add(fk with { Columns = newColumns, ReferencedColumns = newReferenced });
                references.Add((fk, newColumns));
            }
            else
            {
                references.Add((fk, fk.Columns));
            }
        }

        var dropIndexes = new List<TenantSwitchPlan.Index>();
        var addIndexes = new List<(TenantSwitchPlan.Index Before, TenantSwitchPlan.Index After)>();
        foreach (var index in table.Indexes)
        {
            var newColumns = ReferenceOf(index, references, names) ?? Insert(table, index.Columns, company, tenantColumn, names);
            if (!newColumns.SequenceEqual(index.Columns, names))
            {
                dropIndexes.Add(index);
                addIndexes.Add((index, index with { Columns = newColumns }));
            }
        }

        return new Target(table, true, isLink, primaryKey, dropUniques, addUniques, dropIndexes, addIndexes, dropForeignKeys, addForeignKeys);
    }

    private static Target Unmark(
        TenantSwitchPlan.Table table,
        string company,
        Func<string, bool> ownedAfter,
        IEqualityComparer<string> names,
        string provider,
        string kind)
    {
        var pkHasCompany = table.PrimaryKey.Columns.Any(c => names.Equals(c, company));
        var newPkColumns = pkHasCompany ? Remove(table.PrimaryKey.Columns, company, names) : table.PrimaryKey.Columns;
        var primaryKey = pkHasCompany ? table.PrimaryKey with { Columns = newPkColumns } : null;

        var dropUniques = new List<TenantSwitchPlan.Key>();
        var addUniques = new List<(TenantSwitchPlan.Key? Before, TenantSwitchPlan.Key After)>();
        foreach (var unique in table.Uniques)
        {
            if (!unique.Columns.Any(c => names.Equals(c, company)))
                continue;
            dropUniques.Add(unique);
            var remaining = Remove(unique.Columns, company, names);
            // The company unique key ([tenant,] company, id) goes away completely when unmarked.
            if (!remaining.SequenceEqual(newPkColumns, names))
                addUniques.Add((unique, unique with { Columns = remaining }));
        }

        var dropForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        var addForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        foreach (var fk in table.ForeignKeys)
        {
            if (ownedAfter(fk.ReferencedTable))
                throw TenantSwitchPlan.NotConvertible(provider, kind, table.Name, string.Join(", ", fk.Columns));
            if (fk.Columns.Any(c => names.Equals(c, company)) || fk.ReferencedColumns.Any(c => names.Equals(c, company)))
            {
                dropForeignKeys.Add(fk);
                addForeignKeys.Add(fk with
                {
                    Columns = Remove(fk.Columns, company, names),
                    ReferencedColumns = Remove(fk.ReferencedColumns, company, names),
                });
            }
        }

        var dropIndexes = new List<TenantSwitchPlan.Index>();
        var addIndexes = new List<(TenantSwitchPlan.Index Before, TenantSwitchPlan.Index After)>();
        foreach (var index in table.Indexes)
        {
            if (!index.Columns.Any(c => names.Equals(c, company)))
                continue;
            dropIndexes.Add(index);
            addIndexes.Add((index, index with { Columns = Remove(index.Columns, company, names) }));
        }

        return new Target(table, true, pkHasCompany, primaryKey, dropUniques, addUniques, dropIndexes, addIndexes, dropForeignKeys, addForeignKeys);
    }

    private static Target Referring(
        TenantSwitchPlan.Table table,
        IReadOnlySet<string> entityTables,
        string company,
        string? tenantColumn,
        bool mark,
        IEqualityComparer<string> names)
    {
        var dropForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        var addForeignKeys = new List<TenantSwitchPlan.ForeignKey>();
        var references = new List<(TenantSwitchPlan.ForeignKey Original, IReadOnlyList<string> NewColumns)>(table.ForeignKeys.Count);
        foreach (var fk in table.ForeignKeys)
        {
            if (entityTables.Contains(fk.ReferencedTable))
            {
                var newColumns = mark
                    ? Insert(table, fk.Columns, company, tenantColumn, names)
                    : Remove(fk.Columns, company, names);
                var newReferenced = mark
                    ? Insert(table, fk.ReferencedColumns, company, tenantColumn, names)
                    : Remove(fk.ReferencedColumns, company, names);
                dropForeignKeys.Add(fk);
                addForeignKeys.Add(fk with { Columns = newColumns, ReferencedColumns = newReferenced });
                references.Add((fk, newColumns));
            }
            else
            {
                references.Add((fk, fk.Columns));
            }
        }

        var dropIndexes = new List<TenantSwitchPlan.Index>();
        var addIndexes = new List<(TenantSwitchPlan.Index Before, TenantSwitchPlan.Index After)>();
        foreach (var index in table.Indexes)
        {
            if (ReferenceOf(index, references, names) is { } newColumns && !newColumns.SequenceEqual(index.Columns, names))
            {
                dropIndexes.Add(index);
                addIndexes.Add((index, index with { Columns = newColumns }));
            }
        }

        return new Target(table, false, false, null, [], [], dropIndexes, addIndexes, dropForeignKeys, addForeignKeys);
    }

    private static IReadOnlyList<string>? ReferenceOf(
        TenantSwitchPlan.Index index,
        List<(TenantSwitchPlan.ForeignKey Original, IReadOnlyList<string> NewColumns)> references,
        IEqualityComparer<string> names)
    {
        if (index.Unique || index.Condition is not null)
            return null;
        foreach (var (original, newColumns) in references)
        {
            if (original.Columns.SequenceEqual(index.Columns, names))
                return newColumns;
        }
        return null;
    }

    private static bool HasColumn(TenantSwitchPlan.Table table, string column, IEqualityComparer<string> names) =>
        table.Columns.Any(c => names.Equals(c, column));

    private static string[] Insert(TenantSwitchPlan.Table table, IReadOnlyList<string> columns, string company, string? tenantColumn, IEqualityComparer<string> names)
    {
        var tenant = tenantColumn is null ? null : table.Columns.FirstOrDefault(c => names.Equals(c, tenantColumn));
        return tenant is not null && columns.Count > 0 && names.Equals(columns[0], tenant)
            ? [columns[0], company, .. columns.Skip(1)]
            : [company, .. columns];
    }

    private static string[] Remove(IReadOnlyList<string> columns, string company, IEqualityComparer<string> names) =>
        [.. columns.Where(c => !names.Equals(c, company))];
}
