using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Sets the key a reference property stores without having the target object, through the generated metadata.</summary>
/// <remarks>
/// For tests that need a key no loaded object stands for: a row that does not exist, or a key copied by hand. The change is tracked
/// like an assignment of the reference, and the reference is then unloaded. Application code assigns the reference.
/// </remarks>
internal static class ReferenceKey
{
    public static void Set(SPOLiteObject entity, string reference, object? key)
    {
        // Reflection only here, in test code: the tests reach the generated SpoMetadata of whatever entity they are given.
        var metadata = (EntityMetadata)entity.GetType().GetProperty("SpoMetadata", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        metadata.Properties.Single(p => p.ClrName == reference && p.ReferencedType is not null).SetValue!(entity, key);
    }
}
