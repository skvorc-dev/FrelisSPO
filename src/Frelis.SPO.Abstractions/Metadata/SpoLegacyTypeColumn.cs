namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The existing type column and type table of a hierarchy, from <see cref="SpoLegacyTypeColumnAttribute"/> (card P1.F20.7).</summary>
/// <remarks>Set by the generator; the names are checked as identifiers when the model is built. Experimental (D-64).</remarks>
/// <param name="column">The type column of the root's table.</param>
/// <param name="typeTable">The type table.</param>
/// <param name="idColumn">The id column of the type table.</param>
/// <param name="nameColumn">The type-name column of the type table.</param>
public sealed class SpoLegacyTypeColumn(string column, string typeTable, string idColumn, string nameColumn)
{
    /// <summary>The type column of the root's table.</summary>
    public string Column { get; } = column;

    /// <summary>The type table.</summary>
    public string TypeTable { get; } = typeTable;

    /// <summary>The id column of the type table.</summary>
    public string IdColumn { get; } = idColumn;

    /// <summary>The type-name column of the type table.</summary>
    public string NameColumn { get; } = nameColumn;
}
