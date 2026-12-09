using System.ComponentModel;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The lightest entity base class: only the key <see cref="Id"/> and change tracking (D-110).</summary>
/// <typeparam name="TKey">The key type: <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/> (SPO0017).</typeparam>
/// <remarks>
/// <see cref="Id"/> has the reserved field number 1000001 and slot 0, and is always the primary key. An empty <see cref="Guid"/> key is
/// filled with a UUIDv7 when the object is added; every other key is assigned by the application, a <see cref="string"/> key must not
/// be null or empty (SPO1065) and is compared ordinally, and <c>0</c> is a valid <see cref="int"/> or <see cref="long"/> key.
/// It has no audit times, soft delete or version, and a delete is a real <c>DELETE</c>. <see cref="Id"/> has a public setter on this
/// level, where the application defines its own key; <see cref="SPOObject{TKey}"/> narrows it to the entity's own code (D-125).
/// </remarks>
public abstract class SPOLiteObject<TKey> : SPOLiteObject, ISpoObject<TKey>
    where TKey : notnull
{
    private const int IdSlot = 0;

    private TKey id = default!; // default! is safe: CreateObject refuses a null string key (SPO1065); value types have a real default
    private bool keyPreloaded;

    /// <summary>Initializes the base part of a new entity.</summary>
#pragma warning disable RS0022 // By design (D-110): entities derive from the generic levels; the root's constructor stays internal so nothing derives from it directly.
    protected SPOLiteObject()
    {
    }
#pragma warning restore RS0022

    /// <summary>The primary key.</summary>
    /// <remarks>
    /// A <see cref="string"/> key starts as null and must be assigned before the object is added (SPO1065). The <c>Id</c> may change
    /// until the first successful commit; setting it after the object was loaded or committed is SPO1072, and after another object
    /// was linked to it SPO1073 (D-110). Once the object belongs to an ObjectSpace, setting an empty key (a null or empty
    /// <see cref="string"/>, <see cref="Guid.Empty"/>) is SPO1078 and changes nothing; an object not yet added may still hold one.
    /// </remarks>
    /// <exception cref="Exceptions.SpoObjectStateException">The <c>Id</c> can no longer change (SPO1072, SPO1073), or the object belongs to an ObjectSpace and the new key is empty (SPO1078).</exception>
    [SpoField(1000001)]
    public TKey Id
    {
        get => id;
        set => SetPropertyValue(IdSlot, nameof(Id), ref id, value);
    }

    /// <inheritdoc/>
    protected override int SlotOf(string propertyName) => propertyName == nameof(Id) ? IdSlot : base.SlotOf(propertyName);

    internal sealed override bool TrySetGeneratedValueTypeProperty<T>(int slot, ref T field, T value, out bool changed) =>
        SpoTrySetValueTypeProperty(slot, ref field, value, out changed);

    /// <summary>Sets a complex value property and tracks its members. For generated code only.</summary>
    /// <typeparam name="T">The type of the property.</typeparam>
    /// <param name="slot">The slot of the property's first member.</param>
    /// <param name="field">The backing field of the property.</param>
    /// <param name="value">The new value.</param>
    /// <param name="changed">True when a member changed. False for an equal value or a load.</param>
    /// <returns>True when the generated setter handled the slot. False lets the ordinary setter handle the entire value.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool SpoTrySetValueTypeProperty<T>(int slot, ref T field, T value, out bool changed)
    {
        changed = false;
        return false;
    }

    /// <summary>The system path for a key Core generates (D-106): no change bit, no event, no <c>Id</c> check.</summary>
    internal void SystemSetId(TKey value)
    {
        id = value;
        SpoAnnounceSystemWrite(); // no change bit, but the commit's key rules must still see an Id that moved
    }

    /// <inheritdoc/>
    internal override object? SpoKeyObject => id;

    /// <inheritdoc/>
    internal override void SystemSetIdValue(object value)
    {
        id = (TKey)value;
        keyPreloaded = true;
    }

    /// <inheritdoc/>
    internal override void SystemSetIdValue<T>(T value)
    {
        if (typeof(T) == typeof(TKey))
            id = Unsafe.As<T, TKey>(ref value);
        else
            id = (TKey)(object)value; // the same failure as the boxed overload for a key of another type
        keyPreloaded = true;
    }

    /// <inheritdoc/>
    // Safe cast: Core checks that the key value has the type of the entity's Id before it calls this.
    internal override void SystemAssignId(object value) => id = (TKey)value;

    /// <inheritdoc/>
    internal override bool SpoHasValidKey(SpoKeyValue expected)
    {
        if (typeof(TKey) == typeof(Guid))
            return expected.Count == 1 && expected.ValueAt(0) is Guid g && g == Unsafe.As<TKey, Guid>(ref id);
        if (typeof(TKey) == typeof(string))
        {
            var s = Unsafe.As<TKey, string>(ref id);
            // Only the comparison: a loaded row may have an empty text key, and its object is tracked with it (a null never matches).
            return s is not null && expected.Count == 1 && expected.ValueAt(0) is string es && string.Equals(es, s, StringComparison.Ordinal);
        }
        if (typeof(TKey) == typeof(int))
            return expected.Count == 1 && expected.ValueAt(0) is int n && n == Unsafe.As<TKey, int>(ref id);
        if (typeof(TKey) == typeof(long))
            return expected.Count == 1 && expected.ValueAt(0) is long l && l == Unsafe.As<TKey, long>(ref id);
        return false;
    }

    /// <inheritdoc/>
    internal override bool SpoHasValidKey<T>(T expected)
    {
        if (typeof(T) != typeof(TKey))
            return false;
        if (typeof(TKey) == typeof(string))
        {
            var s = Unsafe.As<TKey, string>(ref id);
            return s is not null && string.Equals(Unsafe.As<T, string>(ref expected), s, StringComparison.Ordinal);
        }
        if (typeof(TKey) == typeof(Guid))
            return Unsafe.As<T, Guid>(ref expected) == Unsafe.As<TKey, Guid>(ref id);
        if (typeof(TKey) == typeof(int))
            return Unsafe.As<T, int>(ref expected) == Unsafe.As<TKey, int>(ref id);
        if (typeof(TKey) == typeof(long))
            return Unsafe.As<T, long>(ref expected) == Unsafe.As<TKey, long>(ref id);
        return false;
    }

    /// <inheritdoc/>
    internal override void SpoPrepareLink(ISpoObjectOwner? reachable)
    {
        if (typeof(TKey) == typeof(Guid))
        {
            // The system path, as CreateObject fills it: no change bit and no event (D-106, D-110).
            ref var key = ref Unsafe.As<TKey, Guid>(ref id);
            if (key == Guid.Empty)
            {
                key = reachable is not null
                    ? reachable.NewGuidKey(this)
                    : SpoGuid.NewVersion7();
            }
        }
        else if (typeof(TKey) == typeof(string) && string.IsNullOrEmpty(Unsafe.As<TKey, string>(ref id)))
            throw new SpoObjectStateException(SpoObjectStateException.LinkWithoutId, GetType().Name);
    }

    /// <inheritdoc/>
    protected override void ReadBase(ISpoRowReader reader)
    {
        base.ReadBase(reader);
        if (keyPreloaded)
        {
            keyPreloaded = false;
            return;
        }
        if (!reader.IsPresent(IdSlot))
            return;
        // Unsafe.As on a ref: TKey is exactly the type in each branch, so there is no boxing and no cast (D-107).
        // The JIT removes the untaken branches for a value-type TKey.
        if (typeof(TKey) == typeof(Guid))
            Unsafe.As<TKey, Guid>(ref id) = reader.GetGuid(IdSlot);
        else if (typeof(TKey) == typeof(string))
            Unsafe.As<TKey, string>(ref id) = reader.GetString(IdSlot);
        else if (typeof(TKey) == typeof(int))
            Unsafe.As<TKey, int>(ref id) = reader.GetInt32(IdSlot);
        else if (typeof(TKey) == typeof(long))
            Unsafe.As<TKey, long>(ref id) = reader.GetInt64(IdSlot);
        else
            throw new InvalidOperationException($"'{GetType().Name}' has the unsupported key type '{typeof(TKey).Name}'.");
    }

    /// <inheritdoc/>
    protected override void WriteBase(ISpoRowWriter writer, bool changedOnly)
    {
        base.WriteBase(writer, changedOnly);
        if (!IsSlotWritten(IdSlot, changedOnly))
            return;
        if (typeof(TKey) == typeof(Guid))
            writer.WriteGuid(IdSlot, Unsafe.As<TKey, Guid>(ref id));
        else if (typeof(TKey) == typeof(string))
        {
            var key = Unsafe.As<TKey, string>(ref id);
            if (key is null)
                writer.WriteNull(IdSlot);
            else
                writer.WriteString(IdSlot, key);
        }
        else if (typeof(TKey) == typeof(int))
            writer.WriteInt32(IdSlot, Unsafe.As<TKey, int>(ref id));
        else if (typeof(TKey) == typeof(long))
            writer.WriteInt64(IdSlot, Unsafe.As<TKey, long>(ref id));
        else
            throw new InvalidOperationException($"'{GetType().Name}' has the unsupported key type '{typeof(TKey).Name}'.");
    }
}
