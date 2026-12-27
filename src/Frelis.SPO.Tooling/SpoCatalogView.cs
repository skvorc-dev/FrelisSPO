namespace Frelis.SPO.Tooling;

/// <summary>A read-only view discovered in a database schema.</summary>
/// <param name="schema">The exact database schema name.</param>
/// <param name="name">The exact database view name.</param>
/// <param name="columns">The view columns in catalog order.</param>
public sealed class SpoCatalogView(
    string schema,
    string name,
    IReadOnlyList<SpoCatalogColumn> columns)
{
    /// <summary>The exact database schema name.</summary>
    public string Schema { get; } = schema;

    /// <summary>The exact database view name.</summary>
    public string Name { get; } = name;

    /// <summary>The view columns in catalog order.</summary>
    public IReadOnlyList<SpoCatalogColumn> Columns { get; } = columns;
}
