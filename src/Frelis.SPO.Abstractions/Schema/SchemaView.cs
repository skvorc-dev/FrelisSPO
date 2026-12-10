namespace Frelis.SPO.Abstractions.Schema;

/// <summary>A database view of a model (card P1.F19.2): its name, its columns, and the one SELECT its definition was translated into.</summary>
/// <remarks>
/// Created at activation by the view compiler, after the provider's dialect rendered the definition; the text has no parameters, every
/// constant in it is a literal the dialect wrote from a typed value. Immutable. Internal until views are public (card P1.F19.6).
/// </remarks>
internal sealed class SchemaView
{
    /// <summary>Creates the view.</summary>
    /// <param name="clrName">The fully qualified class name of the view.</param>
    /// <param name="name">The view's name, validated at activation.</param>
    /// <param name="table">The columns the view returns, named as the view names them, with the storage type each reads as; the key is <c>Id</c>.</param>
    /// <param name="select">The rendered SELECT, without parameters.</param>
    /// <param name="dependsOn">The names of the views this view reads from; they are created first.</param>
    public SchemaView(string clrName, string name, SchemaTable table, string? select, IEnumerable<string> dependsOn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clrName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(table);
        if (select is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(select);
        ArgumentNullException.ThrowIfNull(dependsOn);
        ClrName = clrName;
        Name = name;
        Table = table;
        Select = select ?? string.Empty;
        IsExisting = select is null;
        DependsOn = dependsOn.ToArray();
    }

    /// <summary>The fully qualified class name of the view.</summary>
    public string ClrName { get; }

    /// <summary>The view's name in the database.</summary>
    public string Name { get; }

    /// <summary>The view's columns as a table, for reading rows and for the check (a view has no keys or constraints).</summary>
    public SchemaTable Table { get; }

    /// <summary>The rendered SELECT of the definition, with no parameters.</summary>
    public string Select { get; }

    /// <summary>Whether the application owns this view and the model checks it without managing its DDL.</summary>
    public bool IsExisting { get; }

    /// <summary>The stable view ID shared with the entity ID space (card P1.F19.5a).</summary>
    public Metadata.EntityId Id { get; init; }

    /// <summary>The canonical SHA-256 hash of the normalized view definition, independent of CLR names and SQL text (card P1.F19.5a).</summary>
    public string DefinitionHash { get; init; } = string.Empty;

    /// <summary>The unprefixed view name (for snapshots and migrations, card P1.F19.5a).</summary>
    public string UnprefixedName { get; init; } = string.Empty;

    /// <summary>The unprefixed source table names this view reads from directly (card P1.F19.5a).</summary>
    public IReadOnlyList<string> SourceTables { get; init; } = [];

    /// <summary>The unprefixed names of inner views this view depends on (card P1.F19.5a).</summary>
    public IReadOnlyList<string> UnprefixedDependsOn { get; init; } = [];

    /// <summary>The names of the views this view selects from.</summary>
    public IReadOnlyList<string> DependsOn { get; }

    internal void CollectColumnDifferences(IReadOnlyList<(string Name, string Type)> actual, StringComparer comparer,
        Func<string, SchemaColumn, bool> matches, List<SpoSchemaDifference> differences)
    {
        if (actual.Count != Table.Columns.Count)
        {
            differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.ViewDiffers, Name));
            return;
        }

        for (var i = 0; i < Table.Columns.Count; i++)
        {
            var expected = Table.Columns[i];
            var found = IsExisting ? actual.FirstOrDefault(c => comparer.Equals(c.Name, expected.Name)) : actual[i];
            if (comparer.Equals(found.Name, expected.Name) && matches(found.Type, expected))
                continue;
            differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.ViewDiffers, Name, expected.Name));
            return;
        }
    }
}
