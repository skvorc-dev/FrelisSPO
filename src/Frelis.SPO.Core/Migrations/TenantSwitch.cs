using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// The provider-neutral rules of a tenant switch (D-88, card P1.F10.3b-1): how the key, foreign keys and indexes of a table read from
/// the catalog look after tenant mode is turned on or off.
/// </summary>
/// <remarks>
/// Nothing here talks to a database. Names are the database names, with the application prefix, as a catalog reports them; the
/// providers validate and quote every one before it reaches SQL. A foreign key is described by its shape (columns, referenced table,
/// referenced columns), never by its name: a database created before card P1.F10.2 has the database's own names.
/// </remarks>
internal static class TenantSwitch
{
    /// <summary>The columns of a key, a foreign key or an index with the tenant column in front.</summary>
    public static string[] Lead(string tenant, IReadOnlyList<string> columns) => [tenant, .. columns];

    /// <summary>The columns without the leading tenant column, or null when they do not start with it.</summary>
    public static string[]? Unlead(string tenant, IReadOnlyList<string> columns, IEqualityComparer<string> names) =>
        columns.Count > 1 && names.Equals(columns[0], tenant) ? [.. columns.Skip(1)] : null;

    /// <summary>
    /// The name of an index after the switch: an index named by the convention for its old columns (<see cref="SchemaNames.Index"/>) gets
    /// the convention's name for its new columns, so the result is what a created schema has; any other name is kept.
    /// </summary>
    public static string IndexName(string name, string table, IReadOnlyList<string> oldColumns, IReadOnlyList<string> newColumns, bool unique, int maxLength) =>
        string.Equals(name, SchemaNames.Index(table, oldColumns, maxLength, unique), StringComparison.Ordinal)
            ? SchemaNames.Index(table, newColumns, maxLength, unique)
            : name;

    /// <summary>The convention name of a re-created foreign key (P1.F10.2).</summary>
    public static string ForeignKeyName(string table, IReadOnlyList<string> columns, int maxLength) => SchemaNames.ForeignKey(table, columns, maxLength);
}
