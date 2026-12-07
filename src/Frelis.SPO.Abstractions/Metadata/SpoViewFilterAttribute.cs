namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks a static <see cref="Query.SpoFilter"/> property of a view class as a row filter applied to every query of the view (card P1.F19.4, D-100).
/// </summary>
/// <remarks>
/// Parallel to <see cref="SpoGlobalFilterAttribute"/> on entities, but cannot be ignored by a query. The filter is built once at activation
/// over the view's own columns and applied through the one filter pipeline on every read. Experimental (D-64).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoViewFilterAttribute : Attribute
{
    /// <summary>Marks the property as a view filter named after the property.</summary>
    public SpoViewFilterAttribute() { }

    /// <summary>Marks the property as a view filter with an explicit name.</summary>
    /// <param name="name">The non-empty filter name.</param>
    public SpoViewFilterAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>The optional explicit filter name, or null to use the property name.</summary>
    public string? Name { get; }
}
