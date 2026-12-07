namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a <c>partial</c> class as a persistent entity with a stable entity ID.</summary>
/// <remarks>
/// The ID is a GUID written once and never changed, so renaming the class does not change the entity's identity.
/// The source generator validates it; this attribute does not.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoEntityAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="id">The stable entity ID as a GUID string.</param>
    public SpoEntityAttribute(string id) => Id = id;

    /// <summary>The stable entity ID as written in the declaration.</summary>
    public string Id { get; }

    /// <summary>An explicit table name that overrides the model's naming convention (D-48); null for the convention.</summary>
    /// <remarks>Must be a valid identifier; an invalid name fails activation with SPO1003.</remarks>
    public string? Table { get; set; }

    /// <summary>An optional table prefix for this entity (D-56); null for no entity prefix.</summary>
    /// <remarks>The prefix is literal (not converted by the convention). The full table name is validated at activation (SPO1003).</remarks>
    public string? TablePrefix { get; set; }

    /// <summary>The database schema of the entity's table (D-135); null for the model's schema (<c>UseSchema</c>) or the provider's default.</summary>
    /// <remarks>Used as written. It must be an identifier (SPO1003), and a provider without schemas (SQLite) refuses the model (SPO1001). Experimental (D-64).</remarks>
    public string? Schema { get; set; }
}
