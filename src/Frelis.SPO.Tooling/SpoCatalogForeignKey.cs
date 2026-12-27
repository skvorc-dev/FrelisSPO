namespace Frelis.SPO.Tooling;

/// <summary>An existing foreign key, including both sides of each column pair.</summary>
/// <param name="name">The database constraint name when the catalog reports it.</param>
/// <param name="columns">The referencing columns in key order.</param>
/// <param name="referencedSchema">The exact schema name of the referenced table.</param>
/// <param name="referencedTable">The exact referenced table name.</param>
/// <param name="referencedColumns">The referenced columns in key order. A null element is unresolved.</param>
/// <param name="onUpdate">The rule when a referenced key changes.</param>
/// <param name="onDelete">The rule when a referenced row is deleted.</param>
public sealed class SpoCatalogForeignKey(
    string? name,
    IReadOnlyList<string> columns,
    string referencedSchema,
    string referencedTable,
    IReadOnlyList<string?> referencedColumns,
    string onUpdate,
    string onDelete)
{
    /// <summary>The database constraint name when the catalog reports it.</summary>
    public string? Name { get; } = name;

    /// <summary>The referencing columns in key order.</summary>
    public IReadOnlyList<string> Columns { get; } = columns;

    /// <summary>The exact schema name of the referenced table.</summary>
    public string ReferencedSchema { get; } = referencedSchema;

    /// <summary>The exact referenced table name.</summary>
    public string ReferencedTable { get; } = referencedTable;

    /// <summary>The referenced columns in key order. A null element is unresolved.</summary>
    public IReadOnlyList<string?> ReferencedColumns { get; } = referencedColumns;

    /// <summary>The rule when a referenced key changes.</summary>
    public string OnUpdate { get; } = onUpdate;

    /// <summary>The rule when a referenced row is deleted.</summary>
    public string OnDelete { get; } = onDelete;
}
