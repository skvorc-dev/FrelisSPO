using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The storage of one reference property inside an entity: the target's key and, once it is known, the target object (D-83).</summary>
/// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
/// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
/// <remarks>
/// For generated code: the generator declares one field of this type per reference property and passes it by <c>ref</c> to the
/// reference methods of <see cref="SPOLiteObject"/>. A row gives only the key, so a loaded object knows which row it refers to
/// before the target object is loaded; assigning the property gives the object, and the key is then read from it. It is a mutable
/// struct that only the base class changes; do not copy it. Experimental (D-64).
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct SpoReference<TTarget, TKey>
    where TTarget : SPOLiteObject<TKey>
    where TKey : notnull
{
    internal const byte KeyFlag = 1;      // a key is stored in 'key' (no target object is known)
    internal const byte ResolvedFlag = 2; // 'target' is the answer, also when it is null (no key, or a key whose row was not found)

    internal TTarget? target;
    internal TKey key;
    internal byte flags;

    /// <summary>Whether the reference points to a row: it has a target object or a stored key.</summary>
    public readonly bool HasKey => target is not null || (flags & KeyFlag) != 0;

    /// <summary>The key of the row the reference points to: the target's <c>Id</c> when the target is known, else the stored key.</summary>
    /// <remarks>The default of <typeparamref name="TKey"/> (null for a <see cref="string"/>) when <see cref="HasKey"/> is false.</remarks>
    public readonly TKey Key => target is not null ? target.Id : key;

    /// <summary>The key boxed, or null when <see cref="HasKey"/> is false.</summary>
    public readonly object? KeyObject => HasKey ? Key : null;

    /// <summary>Whether reading the property needs no load: the target is known, or there is nothing to load.</summary>
    public readonly bool IsLoaded => target is not null || flags != KeyFlag;

    /// <summary>The target object when it is known, else null; never loads and never throws.</summary>
    public readonly TTarget? Target => target;
}
