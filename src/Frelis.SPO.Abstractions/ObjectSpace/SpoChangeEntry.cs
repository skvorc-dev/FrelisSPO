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

    /// <summary>The company the row is written to: the target company, which is the new owner's company when an update moves a child to another owner.</summary>
    /// <remarks>
    /// Null outside company mode, for a class without a company, and for a system ObjectSpace. It is the value the security package's own write gate receives, so a public
    /// gate can decide on the same company without reading the row again. It never names a company the caller may not use: it is what the commit would write.
    /// </remarks>
    public Guid? CompanyId { get; private set; }

    /// <summary>The company the row belongs to before the commit, for an update, delete, restore or purge.</summary>
    /// <remarks>Null for an insert, outside company mode, for a class without a company and for a system ObjectSpace. It differs from <see cref="CompanyId"/> when an update moves the row to another company.</remarks>
    public Guid? OriginalCompanyId { get; private set; }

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
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>. A reference is named by its navigation property (<c>"User"</c>), not by a key property (<c>"UserId"</c>), which is not a persistent property.</param>
    /// <returns>The value before the first change; the current value when the property did not change. For a reference, the key of the previous target.</returns>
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
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>. A reference is named by its navigation property (<c>"User"</c>), not by a key property (<c>"UserId"</c>), which is not a persistent property.</param>
    /// <returns>The current value; for a reference, the key of the current target (use the key type as <typeparamref name="T"/>).</returns>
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
        CompanyId = null;
        OriginalCompanyId = null;
        properties = persistentProperties;
        slots = propertySlots;
    }

    /// <summary>Sets the company values of the object the entry points at; call after <see cref="Reset"/>.</summary>
    /// <param name="companyId">The target company, or null.</param>
    /// <param name="originalCompanyId">The company before the commit, or null.</param>
    internal void SetCompanies(Guid? companyId, Guid? originalCompanyId)
    {
        CompanyId = companyId;
        OriginalCompanyId = originalCompanyId;
    }

    /// <summary>Ends the validity of the entry: behind the last gate call of a commit.</summary>
    internal void Clear()
    {
        entity = null;
        type = null;
        CompanyId = null;
        OriginalCompanyId = null;
        properties = [];
        slots = [];
    }

    private static InvalidOperationException Expired() => new(AbstractionsMessages.ChangeEntryExpired);
}
