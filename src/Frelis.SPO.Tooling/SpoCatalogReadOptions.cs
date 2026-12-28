namespace Frelis.SPO.Tooling;

/// <summary>Limits the database objects included in a catalog.</summary>
public sealed class SpoCatalogReadOptions
{
    /// <summary>An exact database schema name. Defaults to null, which includes all user schemas supported by the reader.</summary>
    public string? Schema { get; init; }

    /// <summary>Exact physical table names to include. An empty list includes every table allowed by the schema filter.</summary>
    public IReadOnlyList<string> IncludeTables { get; init; } = [];

    /// <summary>Exact physical table names to exclude. Excluding a table takes precedence over including it.</summary>
    public IReadOnlyList<string> ExcludeTables { get; init; } = [];

    /// <summary>The prefix to trim from the names suggested for scaffolding. Catalog entries keep their physical names.</summary>
    public string? TablePrefix { get; init; }
}
