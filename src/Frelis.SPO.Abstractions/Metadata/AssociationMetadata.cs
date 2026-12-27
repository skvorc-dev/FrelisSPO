using System.Collections.ObjectModel;
using System.ComponentModel;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one association end of an entity: a reference or a collection (D-83).</summary>
/// <remarks>Produced by the source generator. It describes the end only; nothing here loads or saves related rows.</remarks>
public sealed class AssociationMetadata
{
    /// <summary>Creates the description; the field number list is copied.</summary>
    /// <param name="name">The property name of this end.</param>
    /// <param name="associationName">The association name that pairs the two ends (<see cref="SpoAssociationAttribute.Name"/>).</param>
    /// <param name="kind">The kind of this end.</param>
    /// <param name="targetEntityId">The entity ID of the entity on the other side.</param>
    /// <param name="targetClrType">The CLR type of the entity on the other side.</param>
    /// <param name="foreignKeyFieldNumbers">The field number of the reference that stores the link: the reference's own number, or for a collection the number of the reference on the target. Empty for a collection whose other end is a collection (many-to-many).</param>
    /// <param name="getValue">Reads the end without the not-loaded check: the target of a reference when it is known, else null; the collection instance of a collection.</param>
    /// <param name="setValue">Stores loaded content and marks the end loaded, with no change tracking: the target of a reference (or null), the items of a collection. Null for a collection: its <c>SpoCollection&lt;T&gt;</c> instance is used.</param>
    /// <param name="getIsLoaded">Whether the end is loaded. Null for a collection.</param>
    /// <param name="setIsLoaded">Marks the end loaded or, with false, unloaded and drops the loaded content; the stored key of a reference stays. Null for a collection.</param>
    public AssociationMetadata(string name, string associationName, AssociationKind kind, EntityId targetEntityId, Type targetClrType,
        IEnumerable<int> foreignKeyFieldNumbers, Func<object, object?> getValue, Action<object, object?>? setValue = null,
        Func<object, bool>? getIsLoaded = null, Action<object, bool>? setIsLoaded = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(associationName);
        ArgumentNullException.ThrowIfNull(targetClrType);
        ArgumentNullException.ThrowIfNull(foreignKeyFieldNumbers);
        ArgumentNullException.ThrowIfNull(getValue);
        if (kind == AssociationKind.Reference)
        {
            ArgumentNullException.ThrowIfNull(setValue);
            ArgumentNullException.ThrowIfNull(getIsLoaded);
            ArgumentNullException.ThrowIfNull(setIsLoaded);
        }
        Name = name;
        AssociationName = associationName;
        Kind = kind;
        TargetEntityId = targetEntityId;
        TargetClrType = targetClrType;
        ForeignKeyFieldNumbers = new ReadOnlyCollection<int>(foreignKeyFieldNumbers.ToArray());
        GetValue = getValue;
        // A collection is reached through its instance, whose loading members only this assembly and Core see.
        SetValue = setValue ?? ((owner, items) => CollectionOf(owner).SpoSetLoaded((System.Collections.IEnumerable?)items));
        GetIsLoaded = getIsLoaded ?? (owner => CollectionOf(owner).IsLoaded);
        SetIsLoaded = setIsLoaded ?? ((owner, loaded) => CollectionOf(owner).SpoMarkLoaded(loaded));
    }

    /// <summary>The property name of this end.</summary>
    public string Name { get; }

    /// <summary>The association name that pairs this end with the other one; unique in the model.</summary>
    public string AssociationName { get; }

    /// <summary>The kind of this end.</summary>
    public AssociationKind Kind { get; }

    /// <summary>The entity ID of the entity on the other side.</summary>
    public EntityId TargetEntityId { get; }

    /// <summary>The CLR type of the entity on the other side (the element type for a collection).</summary>
    public Type TargetClrType { get; }

    /// <summary>The field number of the reference that stores the link: on the declaring entity for a reference, on the target for a collection.</summary>
    /// <remarks>One number today (every key is one column, D-110). Empty for a collection whose other end is a collection (many-to-many): its objects are joined by the rows of a generated link table.</remarks>
    public IReadOnlyList<int> ForeignKeyFieldNumbers { get; }

    /// <summary>Whether a reference is one-to-one (<see cref="SpoAssociationAttribute.Unique"/>); false for a collection.</summary>
    public bool IsUnique { get; init; }

    /// <summary>Whether a reference gets the default index on its key column; false after <see cref="SpoAssociationAttribute.Index"/> = false. Always true for a collection and for a unique reference.</summary>
    public bool HasIndex { get; init; } = true;

    /// <summary>Whether the schema declares a foreign-key constraint for this stored reference.</summary>
    public bool HasForeignKeyConstraint { get; init; } = true;

    /// <summary>Whether the other side belongs to this object (<see cref="SpoAggregatedAttribute"/>). The owned objects are deleted, purged and restored with it.</summary>
    public bool IsAggregated { get => aggregated; init => aggregated = value; }

    /// <summary>Whether the application excludes this association end when its owner is cloned.</summary>
    public bool IsNotCloned { get; init; }

    private bool aggregated;

    /// <summary>The store <see cref="SpoFileStorageAttribute"/> names on a file property, or null (D-90, card P1.F5d.3).</summary>
    /// <remarks>Set by the generator. Not part of the model's fingerprint: it changes where new content goes, not what is stored.</remarks>
    public object? FileStore { get; init; }

    /// <summary>The <see cref="SpoFileLimitAttribute"/> of a file property, or null (D-90, card P1.F5d.3).</summary>
    public SpoFileLimitMetadata? FileLimit { get; init; }

    /// <summary>
    /// The <see cref="SpoGdprAttribute"/> or <see cref="SpoPrivacyAttribute"/> of a file property, or null (D-93, card P1.F5d.11): the content of the
    /// file it refers to and the file's name are encrypted under the key of the owner's data subject or the privacy key.
    /// </summary>
    /// <remarks>
    /// Set by the generator on a reference to a file class only. The reference key, media type, size and hash are plain columns. Experimental (D-64).
    /// </remarks>
    public ProtectionMetadata? ContentProtection { get; init; }

    // A reference to a file is owned without [SpoAggregated] (D-90, card P1.F5d.1b).
    // One copy per end: the classes of a hierarchy list the same object for an inherited end, and walks over the model compare it by reference.
    internal AssociationMetadata AsAggregated()
    {
        if (Volatile.Read(ref aggregatedCopy) is { } known)
            return known;
        var copy = (AssociationMetadata)MemberwiseClone();
        copy.aggregated = true;
        return Interlocked.CompareExchange(ref aggregatedCopy, copy, null) ?? copy;
    }

    private AssociationMetadata? aggregatedCopy;

    /// <summary>Whether a reference keeps its target in a field of the entity class that the ObjectSpace fills when the owner is loaded (D-180, card P1.F5c.12).</summary>
    /// <remarks>True for a hand-written reference that passes a backing field to <c>SetPropertyValue</c>; false for every other end. Not part of the model's fingerprint: it changes how an object is loaded, not what is stored.</remarks>
    public bool FillsAtLoad { get; init; }

    /// <summary>The name of the <see cref="SpoKeyOfAttribute"/> property that shows a reference's stored key, or null when the class declares none.</summary>
    public string? KeyPropertyName { get; init; }

    /// <summary>Reads the end from an entity instance without reflection and without the not-loaded check: a reference's known target or null, a collection's instance.</summary>
    public Func<object, object?> GetValue { get; }

    /// <summary>Stores loaded content on an entity instance without reflection and marks the end loaded; nothing is tracked as a change and a reference's stored key is not touched.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Action<object, object?> SetValue { get; }

    /// <summary>Whether the end of an entity instance is loaded.</summary>
    public Func<object, bool> GetIsLoaded { get; }

    /// <summary>Marks the end of an entity instance loaded or, with false, unloaded and drops the loaded content.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Action<object, bool> SetIsLoaded { get; }

    private SpoCollection CollectionOf(object owner) =>
        GetValue(owner) as SpoCollection
        ?? throw new InvalidOperationException($"The association end '{Name}' has no loading delegates and its value is not a SpoCollection<T>.");
}
