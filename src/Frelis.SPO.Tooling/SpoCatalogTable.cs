namespace Frelis.SPO.Tooling;

/// <summary>A table and its constraints in an inspected database schema.</summary>
/// <param name="schema">The exact database schema name.</param>
/// <param name="name">The exact database table name.</param>
/// <param name="unprefixedName">The table name with the configured prefix removed when it matched.</param>
/// <param name="columns">The columns in catalog order.</param>
/// <param name="primaryKey">The primary key columns in key order.</param>
/// <param name="foreignKeys">The foreign keys declared on the table.</param>
/// <param name="indexes">The table indexes other than its primary key.</param>
public sealed class SpoCatalogTable(
    string schema,
    string name,
    string unprefixedName,
    IReadOnlyList<SpoCatalogColumn> columns,
    IReadOnlyList<string> primaryKey,
    IReadOnlyList<SpoCatalogForeignKey> foreignKeys,
    IReadOnlyList<SpoCatalogIndex> indexes)
{
    /// <summary>The exact database schema name.</summary>
    public string Schema { get; } = schema;

    /// <summary>The exact database table name.</summary>
    public string Name { get; } = name;

    /// <summary>The table name with the configured prefix removed when it matched.</summary>
    public string UnprefixedName { get; } = unprefixedName;

    /// <summary>The columns in catalog order.</summary>
    public IReadOnlyList<SpoCatalogColumn> Columns { get; } = columns;

    /// <summary>The primary key columns in key order.</summary>
    public IReadOnlyList<string> PrimaryKey { get; } = primaryKey;

    /// <summary>The foreign keys declared on the table.</summary>
    public IReadOnlyList<SpoCatalogForeignKey> ForeignKeys { get; } = foreignKeys;

    /// <summary>The table indexes other than its primary key.</summary>
    public IReadOnlyList<SpoCatalogIndex> Indexes { get; } = indexes;
}
