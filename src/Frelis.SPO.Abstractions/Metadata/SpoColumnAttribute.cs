namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Sets the column name of one persistent property of an entity, instead of the naming convention (D-48, D-52).</summary>
/// <remarks>
/// The name is validated as an identifier when the model is activated (SPO1003); a name that collides with another column of
/// the table is an activation error (SPO1016). It applies to the entity's own properties only.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoColumnAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="name">The column name.</param>
    public SpoColumnAttribute(string name) => Name = name;

    /// <summary>The column name, as written.</summary>
    public string Name { get; }
}
