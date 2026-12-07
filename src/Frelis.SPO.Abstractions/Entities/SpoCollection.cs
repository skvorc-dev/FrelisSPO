using System.Collections;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The non-generic base of <see cref="SpoCollection{T}"/>: what the framework needs without knowing the element type (D-83).</summary>
/// <remarks>It cannot be derived from outside FrankenSPO. Experimental (D-64).</remarks>
public abstract class SpoCollection
{
    private protected SpoCollection(SPOLiteObject owner, string propertyName, string associationName, bool loaded)
    {
        Owner = owner;
        PropertyName = propertyName;
        AssociationName = associationName;
        IsLoaded = loaded;
    }

    /// <summary>Whether the collection is loaded, so reading it runs no load.</summary>
    /// <remarks>The collection of an object that was never saved is loaded and empty from the start: no row can refer to it yet.</remarks>
    public bool IsLoaded { get; private protected set; }

    /// <summary>The object the collection belongs to.</summary>
    internal SPOLiteObject Owner { get; }

    /// <summary>The name of the collection property on <see cref="Owner"/>.</summary>
    internal string PropertyName { get; }

    /// <summary>The association name that pairs the collection with the reference on its elements.</summary>
    internal string AssociationName { get; }

    /// <summary>Replaces the content with <paramref name="items"/> (none for null) and marks the collection loaded; a system write.</summary>
    internal abstract void SpoSetLoaded(IEnumerable? items);

    /// <summary>Marks the collection loaded, keeping its content, or with false unloaded and empty.</summary>
    internal abstract void SpoMarkLoaded(bool loaded);

    /// <summary>The reference of <paramref name="item"/> now points to the owner: a loaded collection gains the item, once.</summary>
    internal abstract void SpoItemJoined(SPOLiteObject item);

    /// <summary>The reference of <paramref name="item"/> no longer points to the owner: a loaded collection loses the item.</summary>
    internal abstract void SpoItemLeft(SPOLiteObject item);
}
