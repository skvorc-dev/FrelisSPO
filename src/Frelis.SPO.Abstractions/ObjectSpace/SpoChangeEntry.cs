using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One change of a commit as a write gate sees it: the object, the operation and the changed properties (D-88, card P1.F10.8; experimental, D-64).</summary>
/// <remarks>
/// The values are read through the object's change tracking; nothing is copied. One entry is reused for every object of a commit and is
/// valid only during the <see cref="ISpoWriteGate.Check"/> call that received it: any member read later throws
/// <see cref="InvalidOperationException"/>. Only the framework creates it.
/// </remarks>
public sealed class SpoChangeEntry
{
    private readonly SpoSavingContext values;
    private SPOLiteObject? entity;
    private EntityMetadata? type;
    private IReadOnlyList<PropertyMetadata> properties = [];
    private int[] slots = [];

    internal SpoChangeEntry(SpoSavingContext values)
    {
        ArgumentNullException.ThrowIfNull(values);
        this.values = values;
    }

    /// <summary>The object the commit is about to write, with its new values.</summary>
    public SPOLiteObject Object => entity ?? throw Expired();

    /// <summary>The metadata of the object's entity class.</summary>
    public EntityMetadata Type => type ?? throw Expired();

    /// <summary>What the commit does to the object.</summary>
    public SpoWriteOperation Operation { get; private set; }

    /// <summary>The names of the persistent properties that changed since the object was loaded or last committed, in field order.</summary>
    /// <remarks>Read from the change bits; enumerating allocates nothing. For an insert these are the properties set since the object was created.</remarks>
    public SpoChangedPropertyEnumerator ChangedProperties => new(Object, properties, slots);

    /// <summary>Whether a persistent property changed since the object was loaded or last committed.</summary>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <returns>True when its change bit is set.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    public bool IsChanged(string propertyName)
    {
        var index = IndexOf(propertyName);
        return slots[index] >= 0 && Object.SpoIsChanged(slots[index]);
    }

    /// <summary>The value a persistent property had when the object was loaded or last committed.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <returns>The value before the first change; the current value when the property did not change.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <exception cref="InvalidCastException"><typeparamref name="T"/> does not match the property type.</exception>
    /// <exception cref="SpoFieldNotGrantedException">The property was loaded without its value because a field access does not grant its read (SPO1169): its original value is unknown, also after the code set it, so a rule on it fails closed.</exception>
    public T Original<T>(string propertyName)
    {
        _ = Object;
        return values.Original<T>(propertyName);
    }

    /// <summary>The value a persistent property has now: the value the commit writes.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <returns>The current value.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <exception cref="InvalidCastException"><typeparamref name="T"/> does not match the property type.</exception>
    public T Current<T>(string propertyName)
    {
        var property = properties[IndexOf(propertyName)];
        var value = property.GetValue is { } get
            ? get(Object)
            // A framework bug, never an application error, so the message is not localised.
            : throw new InvalidOperationException($"Property '{propertyName}' has no getter in the metadata of '{Object.GetType().Name}'.");
        // default! is the property's own default (null for a reference type), the value a null stands for.
        return value is null ? default! : (T)value;
    }

    private int IndexOf(string propertyName)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        var current = Object;
        for (var i = 0; i < properties.Count; i++)
            if (string.Equals(properties[i].ClrName, propertyName, StringComparison.Ordinal))
                return i;
        throw new ArgumentException(AbstractionsMessages.PropertyNotPersistent(current.GetType().Name, propertyName), nameof(propertyName));
    }

    /// <summary>Points the entry at the next object of the commit.</summary>
    /// <param name="target">The object.</param>
    /// <param name="metadata">The metadata of its entity class.</param>
    /// <param name="operation">What the commit does to it.</param>
    /// <param name="persistentProperties">The persistent properties of the object's class.</param>
    /// <param name="propertySlots">The slot of each property, or -1 for a property without one.</param>
    /// <param name="changedBefore">What had changed when a transaction block last wrote the object and has not committed yet; null outside a block.</param>
    internal void Reset(SPOLiteObject target, EntityMetadata metadata, SpoWriteOperation operation, IReadOnlyList<PropertyMetadata> persistentProperties,
        int[] propertySlots, SpoChangeSnapshot? changedBefore = null)
    {
        values.Reset(target, operation == SpoWriteOperation.Insert, persistentProperties, propertySlots, changedBefore);
        entity = target;
        type = metadata;
        Operation = operation;
        properties = persistentProperties;
        slots = propertySlots;
    }

    /// <summary>Ends the validity of the entry: behind the last gate call of a commit.</summary>
    internal void Clear()
    {
        entity = null;
        type = null;
        properties = [];
        slots = [];
    }

    private static InvalidOperationException Expired() => new(AbstractionsMessages.ChangeEntryExpired);
}
