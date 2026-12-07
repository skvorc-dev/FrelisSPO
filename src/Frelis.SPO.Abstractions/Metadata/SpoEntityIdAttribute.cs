using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Publishes the ID of one entity or view of an assembly, so a later build can check for duplicate IDs.</summary>
/// <remarks>
/// Written by the source generator, one per <c>[SpoEntity]</c> or <c>[SpoView]</c> class; read only at build time by the generator of a
/// referencing project, never at runtime. Not meant for hand use. Experimental.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SpoEntityIdAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="typeName">The full CLR name of the entity: namespace and containing types, without <c>global::</c>.</param>
    /// <param name="entityId">The entity ID as a lower-case GUID string in the <c>D</c> format.</param>
    public SpoEntityIdAttribute(string typeName, string entityId)
    {
        TypeName = typeName;
        EntityId = entityId;
    }

    /// <summary>The full CLR name of the entity.</summary>
    public string TypeName { get; }

    /// <summary>The entity ID as a lower-case GUID string.</summary>
    public string EntityId { get; }
}
