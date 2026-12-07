using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>One index of a <see cref="SchemaTable"/>: its name, its columns in order, whether it is unique, and the rows it covers.</summary>
/// <remarks>
/// Experimental (D-64). A created schema gets the index, a migration creates it, and <c>CheckOnly</c> requires one with this name
/// and this shape. The name is unique in the database schema, so it includes the table. It describes no expression, no descending
/// column and no included column. Immutable.
/// </remarks>
public sealed class SchemaIndex
{
    /// <summary>Creates the index description.</summary>
    /// <param name="name">The index name.</param>
    /// <param name="columns">The indexed columns, in order; at least one, each once.</param>
    /// <param name="isUnique">Whether two covered rows may not have the same values.</param>
    /// <param name="condition">The rows the index covers, or null for every row.</param>
    /// <exception cref="ArgumentException">The name is empty, there is no column, or a column is empty or listed twice.</exception>
    public SchemaIndex(string name, IEnumerable<string> columns, bool isUnique = false, SchemaIndexCondition? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(columns);
        var list = columns.ToArray();
        if (list.Length == 0)
            throw new ArgumentException("An index needs at least one column.", nameof(columns));
        foreach (var column in list)
            ArgumentException.ThrowIfNullOrWhiteSpace(column, nameof(columns));
        if (list.Distinct(StringComparer.Ordinal).Count() != list.Length)
            throw new ArgumentException("A column can be listed once.", nameof(columns));
        Name = name;
        Columns = new ReadOnlyCollection<string>(list);
        IsUnique = isUnique;
        Condition = condition;
    }

    /// <summary>The index name.</summary>
    public string Name { get; }

    /// <summary>The indexed columns, in order.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Whether two covered rows may not have the same values in <see cref="Columns"/>.</summary>
    public bool IsUnique { get; }

    /// <summary>The rows the index covers, or null for every row.</summary>
    public SchemaIndexCondition? Condition { get; }
}
