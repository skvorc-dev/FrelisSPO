using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>A foreign-key constraint of a <see cref="SchemaTable"/>: columns of the table that refer to the key of another table.</summary>
/// <remarks>Immutable; the lists are copied. It declares no <c>ON DELETE</c> or <c>ON UPDATE</c> action, so the database rejects a delete that leaves children behind (D-63).</remarks>
public sealed class SchemaForeignKey
{
    /// <summary>Creates the constraint description.</summary>
    /// <param name="columns">The referring columns of the table, in key order.</param>
    /// <param name="referencedTable">The table that is referred to.</param>
    /// <param name="referencedColumns">The key columns of <paramref name="referencedTable"/>, in the same order as <paramref name="columns"/>.</param>
    public SchemaForeignKey(IEnumerable<string> columns, string referencedTable, IEnumerable<string> referencedColumns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentException.ThrowIfNullOrWhiteSpace(referencedTable);
        ArgumentNullException.ThrowIfNull(referencedColumns);
        Columns = new ReadOnlyCollection<string>(columns.ToArray());
        ReferencedTable = referencedTable;
        ReferencedColumns = new ReadOnlyCollection<string>(referencedColumns.ToArray());
        if (Columns.Count == 0 || Columns.Count != ReferencedColumns.Count)
            throw new ArgumentException("A foreign key needs as many referenced columns as referring columns, and at least one.", nameof(referencedColumns));
    }

    /// <summary>
    /// The constraint's name, <c>fk_&lt;table&gt;_&lt;columns&gt;</c> shortened at the provider's identifier limit (P1.F10.2); the schema
    /// builder always sets it. When it is null, a provider renders the same convention name.
    /// </summary>
    /// <remarks>The schema check compares a foreign key by shape (columns and referenced table and columns), never by this name.</remarks>
    public string? Name { get; init; }

    /// <summary>The referring columns, in key order.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The table that is referred to.</summary>
    public string ReferencedTable { get; }

    /// <summary>The referred key columns, in the order of <see cref="Columns"/>.</summary>
    public IReadOnlyList<string> ReferencedColumns { get; }
}
