namespace Frelis.SPO.Tooling;

/// <summary>One ordered entry in a database index.</summary>
/// <param name="name">The column name, or null for an expression.</param>
/// <param name="isDescending">Whether the column sorts in descending order.</param>
/// <param name="isIncluded">Whether the column is included without participating in the key.</param>
public sealed class SpoCatalogIndexColumn(
    string? name,
    bool isDescending,
    bool isIncluded)
{
    /// <summary>The column name, or null for an expression.</summary>
    public string? Name { get; } = name;

    /// <summary>Whether the column sorts in descending order.</summary>
    public bool IsDescending { get; } = isDescending;

    /// <summary>Whether the column is included without participating in the key.</summary>
    public bool IsIncluded { get; } = isIncluded;
}
