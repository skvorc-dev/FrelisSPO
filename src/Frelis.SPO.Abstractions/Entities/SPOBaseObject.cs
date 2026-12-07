namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The default entity base class: <see cref="SPOObject{TKey}"/> with a <see cref="Guid"/> key (D-35, D-110).</summary>
/// <remarks>
/// <see cref="SPOLiteObject{TKey}.Id"/> is filled with a UUIDv7 when it is empty at <c>CreateObject</c>. Audit times, soft delete and the row
/// version come from <see cref="SPOObject{TKey}"/>. Deriving from <c>SPOObject&lt;Guid&gt;</c> directly is the same.
/// </remarks>
public abstract class SPOBaseObject : SPOObject<Guid>
{
    /// <summary>Initializes the base part of a new entity.</summary>
    protected SPOBaseObject()
    {
    }
}
