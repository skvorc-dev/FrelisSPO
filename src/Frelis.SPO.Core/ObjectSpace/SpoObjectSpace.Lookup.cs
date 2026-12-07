using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    /// <summary>The name of the default property of the queried class, or null when it declares none (card P1.F18.5c).</summary>
    internal string? DefaultPropertyOf(Type entityType) => InfoFor(entityType).Metadata.DefaultProperty;

    /// <summary>The entity's class name, for a message.</summary>
    internal string ClassNameOf(Type entityType) => InfoFor(entityType).Metadata.ClrName;

    /// <summary>
    /// Points a reference of a tracked object at the row with the given key without loading it (card P1.F18.5c): tracked like the property
    /// setter, and the reference reads as not loaded until it is first used.
    /// </summary>
    internal void SetReferenceByKey(SPOLiteObject entity, string property, object key)
    {
        _ = TrackedOf(entity); // the object must belong to this ObjectSpace
        var info = InfoFor(entity.GetType());
        var reference = info.Metadata.Properties.FirstOrDefault(p => p.ReferencedType is not null && p.SetValue is not null && string.Equals(p.ClrName, property, StringComparison.Ordinal))
            ?? throw SpoQueryNotSupportedException.ForOperator(property);
        reference.SetValue!(entity, key);
    }
}
