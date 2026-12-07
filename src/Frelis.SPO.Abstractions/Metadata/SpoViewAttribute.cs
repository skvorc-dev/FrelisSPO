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

    /// <summary>An explicit database name for the view, inside the application prefix.</summary>
    public string? Name { get; set; }

    /// <summary>The literal prefix for this view's convention-based name, after the application prefix.</summary>
    public string? ViewPrefix { get; set; }
}
