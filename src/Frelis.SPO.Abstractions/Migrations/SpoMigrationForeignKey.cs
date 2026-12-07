namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>A foreign key of a table created by a migration, without an <c>ON DELETE</c> action (D-63).</summary>
/// <param name="Columns">The referring columns, in key order.</param>
/// <param name="ReferencedTable">The table that is referred to, as it was at that version.</param>
/// <param name="ReferencedColumns">The referred key columns, in the order of <paramref name="Columns"/>.</param>
public sealed record SpoMigrationForeignKey(IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns)
{
    /// <summary>The schema of the referred table as given to the builder, or null (D-135). Experimental (D-64).</summary>
    /// <remarks>The builder folds it into <see cref="ReferencedTable"/> (<c>schema.table</c>), so a step's foreign keys have it null.</remarks>
    public string? ReferencedSchema { get; init; }
}
