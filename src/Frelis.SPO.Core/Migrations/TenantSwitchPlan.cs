using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// The provider-neutral plan of a tenant switch that changes tables in place with <c>ALTER TABLE</c> (D-88, card P1.F10.3b-2): the
/// catalog shape of every table before the switch, and its key, unique constraints, indexes and foreign keys after it.
/// </summary>
/// <remarks>
/// <para>
/// A provider reads the shape from its own catalog, validates every name as an identifier and refuses what it cannot rebuild; this
/// class checks what is the same everywhere: the tenant column is there (or not), every foreign key stays inside the tables of the
/// switch (in both directions), and turning the mode off finds the tenant column in front of every key and index. Names stay as the
/// catalog reports them; the provider decides the names after the switch.
/// </para>
/// <para>A condition is the same database's own catalog text for that index and is carried as it is, never parsed or changed here.</para>
/// </remarks>
internal static class TenantSwitchPlan
{
    /// <summary>A primary key or unique constraint as the catalog reports it.</summary>
    internal sealed record Key(string Name, IReadOnlyList<string> Columns, bool Clustered = false);

    /// <summary>An index that belongs to no constraint, with the database's own text of its condition.</summary>
    internal sealed record Index(string Name, IReadOnlyList<string> Columns, bool Unique, string? Condition, bool Clustered = false);

    /// <summary>A foreign key: its name (to drop it) and its shape (to re-create it).</summary>
    internal sealed record ForeignKey(string Name, IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns);

    /// <summary>A table as the catalog reports it; <paramref name="ReferencedBy"/> holds the tables whose foreign keys refer to it.</summary>
    internal sealed record Table(string Name, IReadOnlyList<string> Columns, Key PrimaryKey, IReadOnlyList<Key> Uniques, IReadOnlyList<Index> Indexes,
        IReadOnlyList<ForeignKey> ForeignKeys, IReadOnlyList<string> ReferencedBy);

    /// <summary>A table after the switch: each part keeps the catalog name it had, with the columns it has after the switch.</summary>
    internal sealed record Target(Table Before, Key PrimaryKey, IReadOnlyList<(Key Before, Key After)> Uniques, IReadOnlyList<(Index Before, Index After)> Indexes,
        IReadOnlyList<ForeignKey> ForeignKeys);

    /// <summary>The tables of a switch with the counter table added when it exists and is not switched yet (as on SQLite, card P1.F10.3b-1).</summary>
    /// <param name="operation">The switch.</param>
    /// <param name="tablePrefix">The application prefix.</param>
    /// <param name="sequenceHasTenant">Whether the counter table exists with the tenant column; null when it does not exist.</param>
    public static List<string> TableNames(SpoMigrationOperation operation, string? tablePrefix, Func<string, bool?> sequenceHasTenant)
    {
        var prefix = tablePrefix ?? string.Empty;
        var names = new List<string>(operation.Tables.Select(t => prefix + t));
        var sequence = prefix + SequenceTable.Name;
        if (!names.Contains(sequence, StringComparer.OrdinalIgnoreCase) && sequenceHasTenant(sequence) is { } has
            && has != (operation.Kind == SpoMigrationOperationKind.EnableTenantMode))
            names.Add(sequence);
        return names;
    }

    /// <summary>The shape of every table after the switch; anything that cannot be switched fails closed (SPO1152), with nothing changed.</summary>
    public static List<Target> Targets(IReadOnlyList<Table> tables, string tenant, bool enable, IEqualityComparer<string> names, string provider, string kind)
    {
        var byName = tables.ToDictionary(static t => t.Name, names);
        return [.. tables.Select(table =>
        {
            if (table.Columns.Any(c => names.Equals(c, tenant)) == enable)
                throw NotConvertible(provider, kind, table.Name, tenant);
            // A key of another table that refers to this one, or a key of this one that refers outside, would no longer match.
            foreach (var referencing in table.ReferencedBy.Where(r => !byName.ContainsKey(r)))
                throw NotConvertible(provider, kind, table.Name, referencing);
            foreach (var key in table.ForeignKeys.Where(k => !byName.ContainsKey(k.ReferencedTable)))
                throw NotConvertible(provider, kind, table.Name, string.Join(", ", key.Columns));

            string[] Change(IReadOnlyList<string> columns, string part) => enable
                ? TenantSwitch.Lead(tenant, columns)
                : TenantSwitch.Unlead(tenant, columns, names) ?? throw NotConvertible(provider, kind, table.Name, part);
            return new Target(table,
                table.PrimaryKey with { Columns = Change(table.PrimaryKey.Columns, string.Join(", ", table.PrimaryKey.Columns)) },
                [.. table.Uniques.Select(u => (u, u with { Columns = Change(u.Columns, u.Name) }))],
                [.. table.Indexes.Select(i => (i, i with { Columns = Change(i.Columns, i.Name) }))],
                [.. table.ForeignKeys.Select(k =>
                {
                    var part = string.Join(", ", k.Columns);
                    return k with { Columns = Change(k.Columns, part), ReferencedColumns = Change(k.ReferencedColumns, part) };
                })]);
        })];
    }

    /// <summary>
    /// The counter table's create operation in the shape of the model's modes (D-88, D-157 (4)): the built-in migration writes the plain
    /// shape, so its checksum does not depend on the mode; in tenant mode the table is created with the tenant column first, in company
    /// mode with the company column behind it (card P1.F10.5b), each leading the key in that order, and with the series key length of
    /// those modes, as a created schema has it (<see cref="SequenceTable.Table"/>). Any other operation is returned as it is.
    /// </summary>
    public static SpoMigrationOperation TenantShaped(SpoMigrationOperation operation, string? tenantColumn, string? companyColumn = null)
    {
        if ((tenantColumn is null && companyColumn is null) || operation.Kind != SpoMigrationOperationKind.CreateTable
            || !string.Equals(operation.Table, SpoMigrationBuilder.SequenceTableName, StringComparison.Ordinal))
            return operation;
        var format = operation.Columns.FirstOrDefault(static c => c.Name == SpoMigrationBuilder.SequenceEntityIdColumn)?.Format;
        string[] hidden = [.. new[] { tenantColumn, companyColumn }.OfType<string>()];
        var length = SeriesKey.MaxLengthFor(tenantColumn is not null, companyColumn is not null);
        return new SpoMigrationOperation(operation.Kind, operation.Table)
        {
            Columns =
            [
                .. hidden.Select(name => new SpoMigrationColumn(name, SpoStorageType.Guid, false) { Format = format }),
                .. operation.Columns.Select(c => c.Name == SequenceTable.Key ? c with { MaxLength = length } : c),
            ],
            KeyColumns = [.. hidden, .. operation.KeyColumns],
        };
    }

    /// <summary>The series key length of the counter table after the switch: the tenant limit on, the plain limit off.</summary>
    public static int SeriesKeyLength(bool enable) => SeriesKey.MaxLengthFor(enable);

    /// <summary>A part of a table the switch does not rebuild, or a table it cannot switch: SPO1152, named by table and part, never by data.</summary>
    public static SpoMigrationOperationException NotConvertible(string provider, string kind, string table, string? part, Exception? inner = null) =>
        new(SpoMigrationOperationFailureKind.TableNotConvertible, provider, kind, table, part, inner);
}
