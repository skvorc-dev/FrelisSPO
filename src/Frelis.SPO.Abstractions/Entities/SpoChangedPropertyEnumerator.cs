using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>Enumerates the names of the changed persistent properties of the object a <see cref="SpoSavingContext"/> describes.</summary>
/// <remarks>
/// A struct enumerator over the change bits: <c>foreach</c> allocates nothing. Use it only during the hook call that received the
/// context; the context is reused for the next object. Experimental (D-64).
/// </remarks>
public struct SpoChangedPropertyEnumerator
{
    private readonly SPOLiteObject? entity;
    private readonly IReadOnlyList<PropertyMetadata>? properties;
    private readonly int[]? slots;
    private int index;

    internal SpoChangedPropertyEnumerator(SPOLiteObject entity, IReadOnlyList<PropertyMetadata> properties, int[] slots)
    {
        this.entity = entity;
        this.properties = properties;
        this.slots = slots;
        index = -1;
    }

    /// <summary>The name of the current changed property.</summary>
    public readonly string Current => OwnerName(properties![index].ClrName); // MoveNext returned true, so the fields are set and index is valid.

    /// <summary>Returns this enumerator, so the value can be used in <c>foreach</c> directly.</summary>
    /// <returns>This enumerator.</returns>
    public readonly SpoChangedPropertyEnumerator GetEnumerator() => this;

    /// <summary>Moves to the next changed property.</summary>
    /// <returns>True when there is one; false at the end.</returns>
    public bool MoveNext()
    {
        if (entity is null || slots is null)
            return false;
        while (++index < slots.Length)
            if (slots[index] >= 0 && entity.SpoIsChanged(slots[index]) && !ListedBefore(index))
                return true;
        return false;
    }

    // A member of a complex value type is listed as its property ("ShipTo.City" is "ShipTo"), once however many of its members changed.
    private static string OwnerName(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? name : name[..dot];
    }

    private readonly bool ListedBefore(int at)
    {
        var name = properties![at].ClrName;
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
            return false;
        for (var i = at - 1; i >= 0; i--)
        {
            var other = properties[i].ClrName;
            if (other.Length <= dot || other[dot] != '.' || !other.AsSpan(0, dot).SequenceEqual(name.AsSpan(0, dot)))
                break;
            if (slots![i] >= 0 && entity!.SpoIsChanged(slots[i]))
                return true;
        }
        return false;
    }
}
