namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Switches versioning on or off for one entity; the entity wins over the model setting (D-77).</summary>
/// <remarks>
/// Without the attribute the model setting applies (<c>UseVersioning</c> on the model builder, default on). The value is read at
/// compile time, never by reflection at runtime. The attribute is only valid on a class that derives from SPOObject&lt;TKey&gt; or
/// SPOBaseObject; on an SPOLiteObject&lt;TKey&gt; it is SPO0041.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoVersioningAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="enabled">Whether versioning is on for the entity. True by default; false removes its columns (D-52).</param>
    public SpoVersioningAttribute(bool enabled = true) => Enabled = enabled;

    /// <summary>Whether versioning is on for the entity.</summary>
    public bool Enabled { get; }
}
