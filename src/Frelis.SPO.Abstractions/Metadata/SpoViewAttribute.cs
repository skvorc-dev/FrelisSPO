namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a partial class as a view with a stable ID in the entity ID space.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoViewAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="id">The stable view ID as a GUID string.</param>
    public SpoViewAttribute(string id) => Id = id;

    /// <summary>The stable view ID as written in the declaration.</summary>
    public string Id { get; }

    /// <summary>The view name. Managed view names use the application prefix. Existing view names identify the physical view.</summary>
    public string? Name { get; set; }

    /// <summary>Whether the application owns an existing database view. The model checks its columns and does not render its DDL.</summary>
    public bool Existing { get; set; }

    /// <summary>The database schema of an existing view, or null for the provider's default schema.</summary>
    public string? Schema { get; set; }

    /// <summary>The required single ID column of an existing view. Its values must be unique and non-null.</summary>
    public string? IdColumn { get; set; }

    /// <summary>The literal prefix for this view's convention-based name, after the application prefix.</summary>
    public string? ViewPrefix { get; set; }
}
