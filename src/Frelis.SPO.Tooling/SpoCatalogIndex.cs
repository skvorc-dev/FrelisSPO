namespace Frelis.SPO.Tooling;

/// <summary>An index declared on an inspected table.</summary>
/// <param name="name">The exact index name.</param>
/// <param name="isUnique">Whether the index enforces uniqueness.</param>
/// <param name="columns">The index entries in their declared order.</param>
/// <param name="predicateSql">The native filter expression for a partial index, when available.</param>
public sealed class SpoCatalogIndex(
    string name,
    bool isUnique,
    IReadOnlyList<SpoCatalogIndexColumn> columns,
    string? predicateSql)
{
    /// <summary>The exact index name.</summary>
    public string Name { get; } = name;

    /// <summary>Whether the index enforces uniqueness.</summary>
    public bool IsUnique { get; } = isUnique;

    /// <summary>The index entries in their declared order.</summary>
    public IReadOnlyList<SpoCatalogIndexColumn> Columns { get; } = columns;

    /// <summary>The native filter expression for a partial index, when available.</summary>
    public string? PredicateSql { get; } = predicateSql;
}
