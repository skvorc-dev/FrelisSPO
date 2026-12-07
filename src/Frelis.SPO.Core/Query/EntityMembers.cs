using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Frelis.SPO.Core.Query;

/// <summary>A public property of an entity class or of one of its complex value types, found by name (text filters and sorts, lookups).</summary>
/// <remarks>
/// The one place the query code finds a member by a name it was given, so the one place trimming has to be argued: an entity class
/// derives from <c>SPOLiteObject</c>, whose <c>DynamicallyAccessedMembers(PublicProperties)</c> keeps the public properties of every
/// derived class, and a complex value type's members are read by its generated metadata.
/// </remarks>
internal static class EntityMembers
{
    /// <summary>The public instance property <paramref name="name"/> (ordinal) of <paramref name="type"/> or a base; the most derived declaration wins, so a property hidden with <c>new</c> is not ambiguous.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Entity classes keep their public properties through the annotation on SPOLiteObject; see the remarks.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The base types of an entity class are SPOLiteObject and its descendants, covered by the same annotation.")]
    public static PropertyInfo? Find(Type type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is { } property)
                return property;
        }
        return null;
    }
}
