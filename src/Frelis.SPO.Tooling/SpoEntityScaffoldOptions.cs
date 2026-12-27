namespace Frelis.SPO.Tooling;

/// <summary>Controls the code and registry emitted for an inspected database.</summary>
public sealed class SpoEntityScaffoldOptions
{
    /// <summary>The namespace of the generated types.</summary>
    public string Namespace { get; init; } = "Scaffolded";

    /// <summary>The generated module's class name.</summary>
    public string ModuleName { get; init; } = "ScaffoldModule";

    /// <summary>The assembly name used to match and write identifier records. Defaults to the namespace.</summary>
    public string? AssemblyName { get; init; }

    /// <summary>The contents of an existing spo-ids.json, when identifier records should be reused.</summary>
    public string? ExistingRegistryJson { get; init; }

    /// <summary>Whether to emit inverse collections for mapped references.</summary>
    public bool IncludeInverseCollections { get; init; }

    /// <summary>Whether an unmappable column omits the entire table or leaves a comment in its class.</summary>
    public SpoScaffoldUnmappedColumnBehavior UnmappedColumns { get; init; }

    /// <summary>The schema name to omit from attributes. The default is SQLite's main schema. Null preserves every schema name.</summary>
    public string? DefaultSchema { get; init; } = "main";

    /// <summary>The physical names used to recognize full-object and legacy system columns.</summary>
    public SpoScaffoldSystemColumns SystemColumns { get; init; } = new();
}
