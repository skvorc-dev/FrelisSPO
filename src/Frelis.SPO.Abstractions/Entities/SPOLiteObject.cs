using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The non-generic root of every Frelis SPO entity: change tracking in the setter (D-76, D-106, D-110).</summary>
/// <remarks>
/// <para>
/// It cannot be derived from directly: an entity derives from <see cref="SPOLiteObject{TKey}"/>, <see cref="SPOObject{TKey}"/> or
/// <see cref="SPOBaseObject"/>. Every persistent field has a fixed slot: slot 0 is <c>Id</c>, slots 1–11 belong to
/// <see cref="SPOObject{TKey}"/>, and a class's own fields follow.
/// </para>
/// <para>
/// A persistent setter calls <c>SetPropertyValue</c>. It returns true only for a real change (the D-30 comparers); on a real change it
/// first raises <see cref="OnChanging"/> and <see cref="PropertyChanging"/> (D-119), then keeps the old value on the first change of that
/// slot since the object was loaded or committed, stores the value, sets the slot's change bit and raises <see cref="OnChanged"/> and
/// <see cref="PropertyChanged"/>. Setting a value back to its original keeps the bit.
/// While <see cref="IsLoading"/> it only stores. A <c>byte[]</c> edited in place is not noticed; assign a new array.
/// </para>
/// <para>An unchanged loaded object allocates nothing beyond itself. An object belongs to one ObjectSpace and is not thread-safe (D-29).</para>
/// </remarks>
// Text filters, text sorts and lookups find an entity's members by name (card P1.F26.16): trimming keeps every derived class's public properties.
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties)]
public abstract class SPOLiteObject : INotifyPropertyChanged, INotifyPropertyChanging
{
    private const int InlineSlots = 64;
    private const int SystemSlotEnd = 12;

    [Flags]
    private enum State : ushort
    {
        None = 0,
        Loading = 1,
        Committed = 2, // loaded, or committed once with success; in memory only, never a column (D-110)
        Linked = 4,
        Touched = 8, // a setter changed a value since the object's own saving hook last ran (D-121)
        ReadOnly = 16, // read by a read-only query: belongs to no ObjectSpace and refuses every write (D-118, P1.F5.1d)
        Restoring = 32, // with Loading: old values are put back (Rollback); a reference then takes its object back into the collections (D-83)
        ServerCapture = 128, // writes are recorded in the mask kept beside the object (D-80, P1.F11.2a)
        NotGranted = 64, // some slots were loaded without their value: the context may not read them (card P1.F10.9)
        Versioned = 256, // its ObjectSpace has had a child: every slot write is counted beside the object (D-82, card P1.F5b.2a)
        DelayedUnloaded = 512, // some [SpoDelayed] slots were read without their value: the first read loads them (card P1.F5e.1)
    }

    // Shared per property name, so raising PropertyChanged allocates nothing after the first time.
    private static readonly ConcurrentDictionary<string, PropertyChangedEventArgs> ChangedArgs = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, PropertyChangingEventArgs> ChangingArgs = new(StringComparer.Ordinal);

    // The slots of an object loaded without their value because the context may not read them (card P1.F10.9): kept beside the object,
    // so an object without one allocates nothing for it and has no field more.
    private static readonly ConditionalWeakTable<SPOLiteObject, ulong[]> NotGrantedSlots = new();

    // The [SpoDelayed] slots of an object that were not read with its row (card P1.F5e.1), kept beside the object like the mask above. The bits are the
    // ones every object of the class shares until the first slot of one object is loaded: then that object copies them first.
    private static readonly ConditionalWeakTable<SPOLiteObject, DelayedBits> DelayedSlots = new();

    private sealed class DelayedBits(ulong[] bits, bool shared)
    {
        public ulong[] Bits = bits;
        public bool Shared = shared;
    }

    // The third mask, "written on the server side of a commit" (D-80, card P1.F11.2a): kept beside the object like the one above, so an
    // object has no field more; the State.ServerCapture bit keeps the lookup off every other write.
    private static readonly ConditionalWeakTable<SPOLiteObject, ServerMask> ServerMasks = new();

    private sealed class ServerMask
    {
        public ulong[] Bits = new ulong[1];
    }

    // The change versions a child ObjectSpace compares its copies with (D-82, card P1.F5b.2a): kept beside the object like the masks above, so
    // an object has no field more, and made by the first write after its ObjectSpace got a child; an object never written to has none.
    private static readonly ConditionalWeakTable<SPOLiteObject, ChangeVersions> Versions = new();

    private sealed class ChangeVersions
    {
        public uint Current; // the version of the last write of any slot
        public uint[] Slots = []; // by slot, the version of its last write; 0 when it was not written
    }

    private ulong changed;          // change bits of slots 0–63
    private ulong[]? changedAbove;  // change bits of slots 64 and up, allocated on the first change there
    private object?[]? oldValues;   // by slot from oldBase; allocated on the first change after load or commit
    private object?[]? values;      // by slot; only for properties without a backing field
    private object? owner;
    private int slotCount;          // total slots of this entity when known (P1.F6a.6)
    private byte oldBase;           // first slot stored in oldValues (P1.F6a.6)
    private State state;

    // Internal so only the framework levels in this assembly derive from the root.
    internal SPOLiteObject()
    {
    }

    /// <summary>Raised after a persistent property changed for real; never while <see cref="IsLoading"/>.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised before a real change of a persistent property is stored, after <see cref="OnChanging"/>; never while <see cref="IsLoading"/>.</summary>
    /// <remarks>
    /// The property still holds its old value. It is a notification, not a veto (D-119): if a listener throws, nothing is stored and
    /// the exception passes to the setter's caller. Experimental (D-64).
    /// </remarks>
    public event PropertyChangingEventHandler? PropertyChanging;

    /// <summary>Whether the object is being loaded: setters then only store, with no change bit and no event.</summary>
    public bool IsLoading => (state & State.Loading) != 0;

    /// <summary>Prepares <paramref name="target"/> to be referenced by this object by its <c>Id</c>, fixing its key (D-110).</summary>
    /// <param name="target">The referenced object whose <c>Id</c> will be copied.</param>
    /// <remarks>
    /// Called by generated reference setters before they copy the target's <c>Id</c>; application code does not need it.
    /// An empty <see cref="Guid"/> <c>Id</c> is filled with a UUIDv7 using the reachable ObjectSpace's model clock (target's owner,
    /// else this object's owner), or the system clock when neither belongs to an ObjectSpace, without a change bit or an event,
    /// so a copied key is never empty. An <see cref="int"/> or <see cref="long"/> <c>Id</c> of <c>0</c> is a valid key and is fixed from here on.
    /// </remarks>
    /// <exception cref="SpoObjectStateException">The target's <c>Id</c> is a null or empty <see cref="string"/>, so it identifies no row (SPO1076); the object stays unlinked.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void SpoLinkTarget(SPOLiteObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        // A read-only object refuses the link before the target is touched (the foreign-key setter would refuse it only afterwards).
        if ((state & State.ReadOnly) != 0)
            throw new SpoObjectStateException(SpoObjectStateException.ReadOnly, GetType().Name);
        var reachable = (target.owner as ISpoObjectOwner) ?? (owner as ISpoObjectOwner);
        // Card P1.F5b.4: a reference of a non-persistent class stores nothing, so it holds no key fixed for the target: the key only
        // has to exist, and the target's Id rules stay as they are.
        if (!SpoLinksTargets)
        {
            if ((target.state & State.ReadOnly) == 0)
                target.SpoPrepareLink(reachable);
            return;
        }
        target.SpoMarkLinkedCore(reachable);
    }

    /// <summary>Whether a reference of this object marks its target as linked, which fixes the target's <c>Id</c> (D-110); false for a <c>[SpoNonPersistent]</c> class (card P1.F5b.4).</summary>
    /// <remarks>Generated code overrides it for a non-persistent class. The default is true. Experimental (D-64).</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool SpoLinksTargets => true;

    /// <summary>Marks the object as linked: another object refers to it by its <c>Id</c>, which may no longer change (D-110).</summary>
    internal void SpoMarkLinkedCore(ISpoObjectOwner? reachable)
    {
        // A read-only object is never changed, not even by this mark: its Id is a loaded one, so it is set and fixed already.
        if ((state & State.ReadOnly) != 0)
            return;
        SpoPrepareLink(reachable);
        state |= State.Linked;
    }

    /// <summary>Stores <paramref name="value"/> in <paramref name="field"/> and tracks a real change of the named property.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <param name="field">The backing field.</param>
    /// <param name="value">The new value.</param>
    /// <returns>True for a real change; false when the value is equal or the object is loading.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of this class.</exception>
    /// <exception cref="SpoObjectStateException">The property is <c>Id</c> and the <c>Id</c> can no longer change (SPO1072, SPO1073), or the object belongs to an ObjectSpace and the new <c>Id</c> is empty (SPO1078).</exception>
    protected bool SetPropertyValue<T>(string propertyName, ref T field, T value) =>
        SetUserField(RequireSlot(propertyName), propertyName, ref field, value);

    /// <summary>Stores <paramref name="value"/> in <paramref name="field"/> and tracks a real change of the calling property.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="field">The backing field.</param>
    /// <param name="value">The new value.</param>
    /// <param name="propertyName">The persistent property; filled in by the compiler.</param>
    /// <returns>True for a real change; false when the value is equal or the object is loading.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of this class.</exception>
    /// <exception cref="SpoObjectStateException">The property is <c>Id</c> and the <c>Id</c> can no longer change (SPO1072, SPO1073), or the object belongs to an ObjectSpace and the new <c>Id</c> is empty (SPO1078).</exception>
    protected bool SetPropertyValue<T>(ref T field, T value, [CallerMemberName] string propertyName = "") =>
        SetUserField(RequireSlot(propertyName), propertyName, ref field, value);

    // D-180, card P1.F5c.12: a reference that keeps its target in a field of the class is set through the storage the generator keeps (change bit,
    // key, inverse sync, notifications as for a generated reference), and then the field. Only an entity or null can be a reference, so any other
    // value takes the plain path with no virtual call.
    private bool SetUserField<T>(int slot, string propertyName, ref T field, T value)
    {
        if (!typeof(T).IsValueType && (value is null || value is SPOLiteObject) && SpoSetReferenceProperty(slot, value) is var changed and >= 0)
        {
            field = value;
            return changed != 0;
        }
        return TrySetGeneratedValueTypeProperty(slot, ref field, value, out var valueChanged)
            ? valueChanged
            : SetPropertyValue(slot, propertyName, ref field, value);
    }

    /// <summary>Reads a persistent property that has no backing field; its default until set.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <returns>The stored value.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of this class.</exception>
    /// <exception cref="SpoNavigationNotLoadedException">The property is a reference that holds a key whose target is not loaded and cannot be loaded here (SPO1033).</exception>
    /// <exception cref="SpoFieldNotGrantedException">The property was loaded without its value because the execution context may not read it (SPO1169).</exception>
    /// <remarks>
    /// The value is kept boxed in the object; a backing field avoids that. A reference (a <c>[SpoField]</c> property with
    /// <c>[SpoAssociation]</c>, card P1.F5c.9) is read from the storage the generator keeps for it, exactly as a generated <c>partial</c>
    /// reference is: a reference that holds only a key is loaded on this read (a lazy load), and nothing is boxed.
    /// </remarks>
    protected T GetPropertyValue<T>(string propertyName)
    {
        var slot = RequireSlot(propertyName);
        // Card P1.F5c.9: a reference is never a value type, so for a value type T the check is compiled away; otherwise it is one virtual call.
        if (!typeof(T).IsValueType && SpoGetReferenceProperty(slot, out var target))
            return (T)(object)target!; // Safe: an empty reference reads as null for any reference T, as a generated getter declared without '?' does
        SpoCheckGranted(slot, propertyName);
        return ValueAt<T>(slot);
    }

    /// <summary>Reads a persistent value from its backing field after checking the field's read grant.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <param name="field">The property's backing field, including the C# <c>field</c> keyword in an accessor.</param>
    /// <returns>The value held in <paramref name="field"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of this class.</exception>
    /// <exception cref="SpoFieldNotGrantedException">The property was loaded without its value because the execution context may not read it (SPO1169).</exception>
    protected T GetPropertyValue<T>(string propertyName, ref T field)
    {
        SpoCheckGranted(RequireSlot(propertyName), propertyName);
        return field;
    }

    /// <summary>Reads a hand-written reference property from its generated storage, for <see cref="GetPropertyValue{T}(string)"/>.</summary>
    /// <param name="slot">The property's slot.</param>
    /// <param name="target">The target, or null when the reference is empty.</param>
    /// <returns>True when the slot is a hand-written reference of this class; false otherwise (<paramref name="target"/> is then null).</returns>
    /// <remarks>Generated code overrides it for a class's own hand-written references (card P1.F5c.9) and calls the base for the rest. Experimental (D-64).</remarks>
    /// <exception cref="SpoNavigationNotLoadedException">The reference holds a key whose target is not loaded and cannot be loaded here (SPO1033).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool SpoGetReferenceProperty(int slot, out SPOLiteObject? target)
    {
        target = null;
        return false;
    }

    /// <summary>Sets a hand-written reference property through its generated storage, for <see cref="SetPropertyValue{T}(string, T)"/>.</summary>
    /// <param name="slot">The property's slot.</param>
    /// <param name="value">The new target, or null.</param>
    /// <returns>1 for a real change, 0 for none, -1 when the slot is not a hand-written reference of this class.</returns>
    /// <remarks>Generated code overrides it for a class's own hand-written references (card P1.F5c.9) and calls the base for the rest. Experimental (D-64).</remarks>
    /// <exception cref="ArgumentNullException">The reference is declared without '?' and <paramref name="value"/> is null.</exception>
    /// <exception cref="InvalidCastException"><paramref name="value"/> is not an object of the reference's target class.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual int SpoSetReferenceProperty(int slot, object? value) => -1;

    /// <summary>Returns the collection of a hand-written collection property: <c>[SpoAssociation]</c> on a get-only <see cref="SpoCollection{T}"/>.</summary>
    /// <typeparam name="T">The entity class on the other end of the association.</typeparam>
    /// <param name="propertyName">The collection property, usually <c>nameof(Property)</c>.</param>
    /// <returns>The collection, created on the first read; the same instance on every later read.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a hand-written collection property of this class with element type <typeparamref name="T"/>.</exception>
    /// <remarks>
    /// <para>
    /// The getter of a collection written by hand instead of as a <c>partial</c> property (card P1.F5c.9):
    /// <c>[SpoAssociation("Order-Customer")] public SpoCollection&lt;Order&gt; Orders =&gt; GetCollection&lt;Order&gt;(nameof(Orders));</c>.
    /// The generator keeps the storage, so the collection behaves exactly like a generated one: it loads on the first enumeration, keeps
    /// both ends of the association in step, and a collection of an object that was never loaded or saved starts loaded and empty.
    /// </para>
    /// <para>
    /// It works only for a <c>[SpoAssociation]</c> collection property that this class (or a persistent parent) declares by hand; the build
    /// reports a hand-written navigation that does not call it for its own name (SPO0096). It does not reach a <c>partial</c> collection.
    /// </para>
    /// </remarks>
    protected SpoCollection<T> GetCollection<T>(string propertyName)
        where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        return SpoGetCollection(propertyName) as SpoCollection<T>
            ?? throw new ArgumentException(AbstractionsMessages.CollectionNotHandWritten(GetType().Name, propertyName, typeof(T).Name), nameof(propertyName));
    }

    /// <summary>The collection of a hand-written collection property, created on the first read, for <see cref="GetCollection{T}(string)"/>.</summary>
    /// <param name="propertyName">The collection property.</param>
    /// <returns>The collection, or null when this class has no hand-written collection property with that name.</returns>
    /// <remarks>Generated code overrides it for a class's own hand-written collections (card P1.F5c.9) and calls the base for the rest. Experimental (D-64).</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual SpoCollection? SpoGetCollection(string propertyName) => null;

    /// <summary>The ObjectSpace this object belongs to, for a business method that creates or reads other objects; null when it belongs to none.</summary>
    /// <value>The ObjectSpace that created or loaded the object (a nested ObjectSpace for an object of its own, a remote client's ObjectSpace on a remote client), or null.</value>
    /// <remarks>
    /// <para>
    /// A business method creates a child with <c>ObjectSpace!.CreateObject&lt;ProductTax&gt;()</c>, or checks for null first. It is null for an
    /// object made with <c>new</c> that no ObjectSpace tracks, and for a read-only object (one a <c>ReadOnly()</c> query returned), which belongs
    /// to no ObjectSpace; a collection's <c>AddNew</c> is the form that refuses such an owner with an exception (SPO1193).
    /// </para>
    /// <para>
    /// Not thread-safe, like the ObjectSpace itself (D-29). Do not keep the returned ObjectSpace beyond its own life: a disposed ObjectSpace
    /// refuses every call. On a remote client the ObjectSpace is the client's, so a created object is local and goes with the next commit.
    /// It reads the owner the object already holds: no field is added per object. Experimental (D-64).
    /// </para>
    /// </remarks>
    protected ISpoObjectSpace? ObjectSpace => owner as ISpoObjectSpace;

    /// <summary>Throws when the slot was loaded without its value because the execution context may not read it (card P1.F10.9).</summary>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The property, for the message.</param>
    /// <exception cref="SpoFieldNotGrantedException">The slot is not granted and was not set since (SPO1169).</exception>
    /// <remarks>Called by generated getters; a slot the code set since the load holds the code's own value and reads normally.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void SpoCheckGranted(int slot, string propertyName)
    {
        if ((state & (State.NotGranted | State.DelayedUnloaded)) != 0)
            CheckReadable(slot, propertyName);
    }

    // A slot not granted is an error; a delayed slot that was not read is loaded now (card P1.F5e.1), by the ObjectSpace the object belongs to.
    private void CheckReadable(int slot, string propertyName)
    {
        if (SpoIsNotGranted(slot))
            throw new SpoFieldNotGrantedException(SpoEntityName, propertyName);
        if (SpoIsDelayedUnloaded(slot))
            LoadDelayedSlot(slot, propertyName);
    }

    private void LoadDelayedSlot(int slot, string propertyName)
    {
        if (owner is ISpoObjectOwner space && (state & State.ReadOnly) == 0 && (state & State.Loading) == 0)
            space.LoadDelayed(this, slot, propertyName);
        else if ((state & State.Loading) == 0)
            throw SpoNavigationNotLoadedException.ForDelayed(SpoEntityName, propertyName);
    }

    /// <summary>Whether some slot was loaded without its value (card P1.F10.9): one flag test, for the paths that must not allocate.</summary>
    internal bool SpoHasNotGranted => (state & State.NotGranted) != 0;

    /// <summary>Whether the slot was loaded without its value (card P1.F10.9) and was not set since.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="original">True to ask about the value of load or the last commit, which stays unknown also after the code set the slot.</param>
    internal bool SpoIsNotGranted(int slot, bool original = false) =>
        (state & State.NotGranted) != 0 && (original || !SpoIsChanged(slot)) && NotGrantedSlots.TryGetValue(this, out var bits)
        && (slot >> 6) < bits.Length && (bits[slot >> 6] & (1UL << (slot & 63))) != 0;

    /// <summary>Marks the slots loaded without their value (card P1.F10.9); null or empty clears the mark. Replaces any earlier mark.</summary>
    internal void SpoSetNotGranted(ulong[]? bits)
    {
        if (bits is null || Array.TrueForAll(bits, b => b == 0))
        {
            if ((state & State.NotGranted) != 0)
                NotGrantedSlots.Remove(this);
            state &= ~State.NotGranted;
            return;
        }
        NotGrantedSlots.AddOrUpdate(this, bits);
        state |= State.NotGranted;
    }

    /// <summary>Whether some delayed slot was not read with the row (card P1.F5e.1): one flag test, for the paths that must not allocate.</summary>
    internal bool SpoHasDelayedUnloaded => (state & State.DelayedUnloaded) != 0;

    /// <summary>Whether the delayed slot was not read with the row and was not set since, so reading it loads it.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="original">True to ask about the value of load or the last commit, which stays unknown also after the code set the slot.</param>
    internal bool SpoIsDelayedUnloaded(int slot, bool original = false) =>
        (state & State.DelayedUnloaded) != 0 && (original || !SpoIsChanged(slot)) && DelayedSlots.TryGetValue(this, out var delayed)
        && (slot >> 6) < delayed.Bits.Length && (delayed.Bits[slot >> 6] & (1UL << (slot & 63))) != 0;

    /// <summary>Whether the value the slot had at load or at the last commit is unknown: not granted, or a delayed value that was never read.</summary>
    internal bool SpoIsOriginalUnknown(int slot) => SpoIsNotGranted(slot, original: true) || SpoIsDelayedUnloaded(slot, original: true);

    /// <summary>Marks the delayed slots that were not read with the row; null or empty clears the mark. The bits are shared by every object of the class and never changed in place.</summary>
    internal void SpoSetDelayedUnloaded(ulong[]? shared)
    {
        if (shared is null || Array.TrueForAll(shared, b => b == 0))
        {
            if ((state & State.DelayedUnloaded) != 0)
                DelayedSlots.Remove(this);
            state &= ~State.DelayedUnloaded;
            return;
        }
        DelayedSlots.AddOrUpdate(this, new DelayedBits(shared, shared: true));
        state |= State.DelayedUnloaded;
    }

    /// <summary>Marks one delayed slot as read: its value is loaded, or the code's own value is the baseline now.</summary>
    internal void SpoClearDelayedUnloaded(int slot)
    {
        if ((state & State.DelayedUnloaded) == 0 || !DelayedSlots.TryGetValue(this, out var delayed) || (slot >> 6) >= delayed.Bits.Length)
            return;
        if (delayed.Shared)
        {
            delayed.Bits = (ulong[])delayed.Bits.Clone();
            delayed.Shared = false;
        }
        delayed.Bits[slot >> 6] &= ~(1UL << (slot & 63));
        if (Array.TrueForAll(delayed.Bits, b => b == 0))
        {
            DelayedSlots.Remove(this);
            state &= ~State.DelayedUnloaded;
        }
    }

    /// <summary>Starts a system write of values: setters only store, with no change bit and no event, and the object's changes stay as they are (a delayed value that was loaded).</summary>
    internal void SpoBeginSystemWrite() => state |= State.Loading;

    /// <summary>Ends <see cref="SpoBeginSystemWrite"/>.</summary>
    internal void SpoEndSystemWrite() => state &= ~State.Loading;

    /// <summary>Stores and tracks a persistent property that has no backing field.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <param name="value">The new value.</param>
    /// <returns>True for a real change; false when the value is equal or the object is loading.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of this class.</exception>
    /// <exception cref="SpoObjectStateException">The property is <c>Id</c> and the <c>Id</c> can no longer change (SPO1072, SPO1073), or the object belongs to an ObjectSpace and the new <c>Id</c> is empty (SPO1078); or the object is read-only (SPO1089).</exception>
    /// <exception cref="ArgumentNullException">The property is a reference declared without '?' and <paramref name="value"/> is null.</exception>
    /// <remarks>
    /// The value is kept boxed in the object; a backing field avoids that. A reference (a <c>[SpoField]</c> property with
    /// <c>[SpoAssociation]</c>, card P1.F5c.9) is stored in the storage the generator keeps for it, exactly as a generated <c>partial</c>
    /// reference is: the change is a change of the key, and the object moves between the collections of the old and the new target.
    /// </remarks>
    protected bool SetPropertyValue<T>(string propertyName, T value)
    {
        var slot = RequireSlot(propertyName);
        // Card P1.F5c.9: a reference is never a value type, so for a value type T the check is compiled away; otherwise it is one virtual call
        // and the conversion to object boxes nothing.
        if (!typeof(T).IsValueType && SpoSetReferenceProperty(slot, value) is var changed and >= 0)
            return changed != 0;
        if (IsLoading)
        {
            StoreValue(slot, value);
            return false;
        }
        if (!AcceptsChange(slot, propertyName, ValueAt<T>(slot), value))
            return false;
        // Read behind the changing notifications: a hook may have set this property itself.
        var old = ValueAt<T>(slot);
        // Stored before the notifications, as in the field styles: OnChanged and PropertyChanged listeners read the new value.
        if (!SpoIsChanged(slot))
            KeepOldValue(slot, old);
        StoreValue(slot, value);
        MarkChanged(slot);
        NotifyChanged(propertyName, old, value);
        return true;
    }

    /// <summary>The tracking setter for generated code: the slot is known, so there is no name lookup.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The property name, for the events.</param>
    /// <param name="field">The backing field.</param>
    /// <param name="value">The new value.</param>
    /// <returns>True for a real change; false when the value is equal or the object is loading.</returns>
    /// <exception cref="SpoObjectStateException">The slot is <c>Id</c>'s and the <c>Id</c> can no longer change (SPO1072, SPO1073), or the object belongs to an ObjectSpace and the new <c>Id</c> is empty (SPO1078).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool SetPropertyValue<T>(int slot, string propertyName, ref T field, T value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        if (IsLoading)
        {
            field = value;
            return false;
        }
        if (!AcceptsChange(slot, propertyName, field, value))
            return false;
        var old = field;
        if (!SpoIsChanged(slot))
            KeepOldValue(slot, old);
        field = value;
        MarkChanged(slot);
        NotifyChanged(propertyName, old, value);
        return true;
    }

    /// <summary>Stores the value of a column the database fills (D-135), for generated code: a system write, with no change bit.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The property name, for the event.</param>
    /// <param name="field">The backing field.</param>
    /// <param name="value">What the database gave.</param>
    /// <remarks><c>PropertyChanged</c> is raised for a real change, then for each alias that reads the property, except while the object is loading.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void SpoStoreDatabaseValue<T>(int slot, string propertyName, ref T field, T value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        if (IsLoading)
        {
            field = value;
            return;
        }
        if (SpoValueComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        SpoNoteSystemWrite(slot);
        // The ObjectSpace stores read-back values during a commit and raises the events once the commit stands (card P1.CR.2).
        if (readBackSink is { } sink)
        {
            sink.Add((this, propertyName));
            return;
        }
        SpoRaiseReadBack(propertyName);
    }

    // Set by the ObjectSpace around the metadata setters of read-back values, on the calling thread only (the stores do not await).
    [ThreadStatic]
    private static List<(SPOLiteObject Entity, string Property)>? readBackSink;

    /// <summary>While set, <see cref="SpoStoreDatabaseValue{T}"/> stores silently and lists the property here; the caller raises the events later. Returns the previous sink.</summary>
    internal static List<(SPOLiteObject Entity, string Property)>? SpoSwapReadBackSink(List<(SPOLiteObject Entity, string Property)>? sink)
    {
        var previous = readBackSink;
        readBackSink = sink;
        return previous;
    }

    /// <summary>
    /// As <see cref="SpoRaiseReadBack(string)"/>, but every subscriber is called for the property and for each alias, whatever the others
    /// throw; the exceptions are added to <paramref name="failures"/>.
    /// </summary>
    internal void SpoRaiseReadBack(string propertyName, List<Exception> failures)
    {
        if (PropertyChanged is not { } handler)
            return;
        Notify(handler, ChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name)), failures);
        if (SpoAliasesOf(propertyName) is { } aliases)
            foreach (var alias in aliases)
                Notify(handler, ChangedArgs.GetOrAdd(alias, static name => new PropertyChangedEventArgs(name)), failures);
    }

    private void Notify(PropertyChangedEventHandler handler, PropertyChangedEventArgs args, List<Exception> failures)
    {
        foreach (var subscriber in handler.GetInvocationList())
            try
            {
                ((PropertyChangedEventHandler)subscriber)(this, args);
            }
#pragma warning disable CA1031 // a subscriber's failure must not skip the others; the caller reports it
            catch (Exception ex)
#pragma warning restore CA1031
            {
                failures.Add(ex);
            }
    }

    /// <summary>Raises <c>PropertyChanged</c> for a stored read-back value, then for each alias that reads it.</summary>
    internal void SpoRaiseReadBack(string propertyName)
    {
        if (PropertyChanged is not { } handler)
            return;
        handler(this, ChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name)));
        // As NotifyChanged does: an alias calculated from this value is read again by a bound view (card P1.F5e.2a).
        if (SpoAliasesOf(propertyName) is { } aliases)
            foreach (var alias in aliases)
                handler(this, ChangedArgs.GetOrAdd(alias, static name => new PropertyChangedEventArgs(name)));
    }

    /// <summary>The not-granted marks of the object, to put back with <see cref="SpoSetNotGranted"/>; null for none.</summary>
    internal ulong[]? SpoNotGrantedBits() => (state & State.NotGranted) != 0 && NotGrantedSlots.TryGetValue(this, out var bits) ? bits : null;

    // ---- Complex value types (D-131, card P1.F2b.12): one slot per member, so only the members that differ are tracked and written ----

    internal virtual bool TrySetGeneratedValueTypeProperty<T>(int slot, ref T field, T value, out bool changed)
    {
        changed = false;
        return false;
    }

    /// <summary>Starts the assignment of a complex value type property for generated code; false when nothing is to be stored by the caller's tracking.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="slot">The slot of the property's first member.</param>
    /// <param name="propertyName">The property name, for the events.</param>
    /// <param name="current">The value now held.</param>
    /// <param name="value">The new value.</param>
    /// <param name="differs">Whether any member differs (the generated member-by-member comparison).</param>
    /// <returns>True for a real change, after the read-only check and the changing hooks; false for an equal value. The caller stores the value itself while <see cref="IsLoading"/>, before it calls this.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool SpoValueChanging<T>(int slot, string propertyName, T current, T value, bool differs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        if (!differs)
        {
            if ((state & State.ReadOnly) != 0)
                throw new SpoObjectStateException(SpoObjectStateException.ReadOnly, GetType().Name);
            return false;
        }
        return AcceptsChange(slot, propertyName, current, value);
    }

    /// <summary>Marks one member of a complex value type changed and keeps its old value the first time, for generated code.</summary>
    /// <typeparam name="TMember">The member's type.</typeparam>
    /// <param name="slot">The member's slot.</param>
    /// <param name="old">The member's value before the change.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void SpoValueMemberChanged<TMember>(int slot, TMember old)
    {
        if (!SpoIsChanged(slot))
            KeepOldValue(slot, old);
        MarkChanged(slot);
    }

    /// <summary>Raises the change events of a complex value type property after its changed members were marked, for generated code.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="propertyName">The property name.</param>
    /// <param name="old">The old value as a whole.</param>
    /// <param name="value">The new value as a whole.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void SpoValueChanged<T>(string propertyName, T old, T value) => NotifyChanged(propertyName, old, value);

    /// <summary>Compares two member values with the comparer of their type (D-30), for generated code.</summary>
    /// <typeparam name="TMember">The member's type.</typeparam>
    /// <param name="left">One value.</param>
    /// <param name="right">The other value.</param>
    /// <returns>True when they are the same value.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static bool SpoValueEquals<TMember>(TMember left, TMember right) => SpoValueComparer<TMember>.Default.Equals(left, right);

    // ---- References and collections (D-83): the storage is a field of the generated class, the rules live here ----

    /// <summary>Reads a reference property for generated code: the target, or null when the reference is empty.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="propertyName">The reference property, for the error.</param>
    /// <returns>The target object, or null.</returns>
    /// <remarks>
    /// A reference that holds only a key is loaded by the object's ObjectSpace when it is read (a lazy load, D-83): one keyed query,
    /// a sync database call. Nothing is loaded for an object that belongs to no ObjectSpace (one made with <c>new</c>, or read by a
    /// read-only query), for a model built with <c>UseExplicitLoading()</c>, or after the ObjectSpace was disposed.
    /// </remarks>
    /// <exception cref="SpoNavigationNotLoadedException">The reference holds a key whose target is not loaded and cannot be loaded here (SPO1033).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected TTarget? SpoGetReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, string propertyName)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        if (owner is ISpoObjectOwner space)
            space.CheckReadAudit();
        if (!reference.IsLoaded)
        {
            SpoLoadNavigation(propertyName);
            if (!reference.IsLoaded)
                throw new SpoNavigationNotLoadedException(SpoEntityName, propertyName);
        }
        return reference.target;
    }

    /// <summary>Asks the ObjectSpace the object belongs to for a lazy load of a reference or collection; SPO1033 when it belongs to none.</summary>
    internal void SpoLoadNavigation(string propertyName)
    {
        if (owner is ISpoObjectOwner space && (state & State.ReadOnly) == 0)
            space.LoadNavigation(this, propertyName);
        else
            throw new SpoNavigationNotLoadedException(SpoEntityName, propertyName);
    }

    /// <summary>The async form of <see cref="SpoLoadNavigation"/>, for <c>SpoCollection&lt;T&gt;.LoadAsync</c>.</summary>
    internal Task SpoLoadNavigationAsync(string propertyName, CancellationToken cancellationToken) =>
        owner is ISpoObjectOwner space && (state & State.ReadOnly) == 0
            ? space.LoadNavigationAsync(this, propertyName, cancellationToken)
            : Task.FromException(new SpoNavigationNotLoadedException(SpoEntityName, propertyName));

    /// <summary>The tracking setter of a reference property for generated code: stores the target and tracks a real change of the stored key.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The property name, for the events.</param>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="value">The new target, or null for no target.</param>
    /// <param name="associationName">The association used to keep the inverse collection in sync, or null for a reference without an inverse collection.</param>
    /// <returns>True for a real change; false when the reference already points to that row or the object is loading.</returns>
    /// <remarks>
    /// A change is a change of the key: assigning the object the reference already points to by key only makes the target known.
    /// The target's <c>Id</c> is fixed first (an empty <see cref="Guid"/> is filled, D-110). The old value kept for the slot and
    /// passed to <see cref="OnChanging"/> and <see cref="OnChanged"/> is the old target object when it was known.
    /// </remarks>
    /// <exception cref="SpoObjectStateException">The object is read-only (SPO1089), or the target's <c>Id</c> is a null or empty <see cref="string"/> (SPO1076).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool SpoSetReference<TTarget, TKey>(int slot, string propertyName, ref SpoReference<TTarget, TKey> reference, TTarget? value, string? associationName = null)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        if (IsLoading)
        {
            StoreReference(ref reference, value, false, default!, associationName);
            return false;
        }
        if (value is not null)
            SpoLinkTarget(value);
        return ChangeReference(slot, propertyName, ref reference, value, value is not null, value is null ? default! : value.Id, associationName);
    }

    /// <summary>The boxed setter of a reference property for generated metadata: takes the target object, a key of the target's key type, or null.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The property name, for the events.</param>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="value">A <typeparamref name="TTarget"/>, a <typeparamref name="TKey"/>, or null.</param>
    /// <param name="associationName">The association used to keep the inverse collection in sync, or null for a reference without an inverse collection.</param>
    /// <remarks>
    /// Tracked like the property setter, except while <see cref="IsLoading"/>, when it only stores. A key leaves the target unknown,
    /// unless the reference already knows the target with that key.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> is neither a target, a key nor null.</exception>
    /// <exception cref="SpoObjectStateException">The object is read-only (SPO1089), or a target's <c>Id</c> is a null or empty <see cref="string"/> (SPO1076).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void SpoStoreReference<TTarget, TKey>(int slot, string propertyName, ref SpoReference<TTarget, TKey> reference, object? value, string? associationName = null)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        switch (value)
        {
            case TTarget target:
                SpoSetReference(slot, propertyName, ref reference, target, associationName);
                break;
            case TKey key when IsLoading:
                StoreReference(ref reference, null, true, key, associationName);
                break;
            case TKey key:
                ChangeReference(slot, propertyName, ref reference, null, true, key, associationName);
                break;
            case null when IsLoading:
                StoreReference<TTarget, TKey>(ref reference, null, false, default!, associationName);
                break;
            case null:
                ChangeReference(slot, propertyName, ref reference, null, false, default!, associationName);
                break;
            default:
                // The type name only, never the value.
                throw new ArgumentException(AbstractionsMessages.ReferenceValueInvalid(GetType().Name, propertyName, typeof(TKey).Name), nameof(value));
        }
    }

    /// <summary>Stores the key a row holds for a reference, for generated <c>ReadOwn</c>: a system write that leaves the target unknown.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="key">The key read from the row.</param>
    /// <remarks>A target that is already known and has this key is kept, so reading the row again does not unload the reference.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static void SpoReadReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, TKey key)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        if (reference.target is not null && EqualityComparer<TKey>.Default.Equals(reference.target.Id, key))
            return;
        reference.target = null;
        reference.key = key;
        reference.flags = SpoReference<TTarget, TKey>.KeyFlag;
    }

    /// <summary>Stores that a row holds NULL for a reference, for generated <c>ReadOwn</c>: a system write.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static void SpoReadReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull =>
        reference = default;

    /// <summary>Makes a loaded target known to a reference and marks it loaded, for generated metadata: a system write that never changes the key.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="target">The loaded target, or null when no row has the stored key; the property then reads as null and the key stays.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static void SpoResolveReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, TTarget? target)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        if (target is null)
        {
            // Keep the key the row had: a target that is known is dropped, its key stays as the stored one.
            if (reference.target is { } known)
            {
                reference.key = known.Id;
                reference.flags = SpoReference<TTarget, TKey>.KeyFlag;
                reference.target = null;
            }
            reference.flags |= SpoReference<TTarget, TKey>.ResolvedFlag;
            return;
        }
        reference.target = target;
        reference.key = default!; // read from the target while there is one
        reference.flags = SpoReference<TTarget, TKey>.KeyFlag | SpoReference<TTarget, TKey>.ResolvedFlag;
    }

    /// <summary>Marks a reference loaded as it is or, with false, forgets its target and keeps only the key, for generated metadata.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="loaded">True to mark loaded; false to unload.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static void SpoMarkReferenceLoaded<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, bool loaded)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        if (loaded)
        {
            reference.flags |= SpoReference<TTarget, TKey>.ResolvedFlag;
            return;
        }
        if (reference.target is { } known)
        {
            reference.key = known.Id;
            reference.target = null;
            reference.flags = SpoReference<TTarget, TKey>.KeyFlag;
        }
        reference.flags &= SpoReference<TTarget, TKey>.KeyFlag;
    }

    /// <summary>Creates the collection of a collection property, for generated code: one instance per owner and property.</summary>
    /// <typeparam name="T">The entity class on the other end.</typeparam>
    /// <param name="propertyName">The collection property.</param>
    /// <param name="associationName">The name that pairs the collection with the other end of the association.</param>
    /// <returns>A new collection that belongs to this object.</returns>
    /// <remarks>The collection of an object that was never loaded or saved starts loaded and empty: no row can refer to it yet.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected SpoCollection<T> SpoCreateCollection<T>(string propertyName, string associationName)
        where T : SPOLiteObject
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentException.ThrowIfNullOrEmpty(associationName);
        return new SpoCollection<T>(this, propertyName, associationName, loaded: (state & State.Committed) == 0);
    }

    /// <summary>The collection of this object for an association, for generated code: the other end of a reference with that name.</summary>
    /// <param name="associationName">The association name.</param>
    /// <param name="create">True to create the collection when the property was not read yet; false to return null then.</param>
    /// <returns>The collection, or null when this class has none with that name or it was not created.</returns>
    /// <remarks>Generated code overrides it for a class's own collections and calls the base for the rest. Experimental (D-64).</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual SpoCollection? SpoFindCollection(string associationName, bool create) => null;

    /// <summary>Assigns the reference of this object for an association through its property setter, for generated code: <c>Add</c> and <c>Remove</c> of the collection on the other end call it.</summary>
    /// <param name="associationName">The association name.</param>
    /// <param name="target">The new target, or null to clear the reference.</param>
    /// <returns>True when this class has a reference with that name; false otherwise.</returns>
    /// <remarks>Generated code overrides it for a class's own references and calls the base for the rest. Experimental (D-64).</remarks>
    /// <exception cref="SpoObjectStateException">The reference is required and <paramref name="target"/> is null (SPO1108), or the object is read-only (SPO1089).</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool SpoAssignReference(string associationName, SPOLiteObject? target) => false;

    /// <summary>Whether the reference of this object for an association points to <paramref name="target"/>, by key, for generated code.</summary>
    /// <param name="associationName">The association name.</param>
    /// <param name="target">The object to compare with.</param>
    /// <returns>True when this class has a reference with that name and it holds the key of <paramref name="target"/>.</returns>
    /// <remarks>
    /// It never loads: the stored key is compared. Generated code overrides it for a class's own references and calls the base for
    /// the rest. A collection that is not loaded asks it to tell whether an object is one of its own. Experimental (D-64).
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool SpoReferencePointsTo(string associationName, SPOLiteObject target) => false;

    /// <summary>Whether a reference holds the key of <paramref name="target"/>, for generated <see cref="SpoReferencePointsTo"/>.</summary>
    /// <typeparam name="TTarget">The entity class the reference points to.</typeparam>
    /// <typeparam name="TKey">The key type of <typeparamref name="TTarget"/>.</typeparam>
    /// <param name="reference">The reference's storage field.</param>
    /// <param name="target">The object to compare with.</param>
    /// <returns>True when <paramref name="target"/> is a <typeparamref name="TTarget"/> and the reference holds its <c>Id</c>.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static bool SpoReferenceIs<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, SPOLiteObject target)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull =>
        target is TTarget typed && reference.HasKey && EqualityComparer<TKey>.Default.Equals(reference.Key, typed.Id);

    /// <summary><see cref="SpoReferencePointsTo"/> for the collection on the other end.</summary>
    internal bool SpoReferencePointsToCore(string associationName, SPOLiteObject target) => SpoReferencePointsTo(associationName, target);

    /// <summary>
    /// Puts <paramref name="item"/> into this object's collection for an association, for Core's merge of a nested ObjectSpace's new object:
    /// a loaded collection takes it; the collection of an object that was never saved is made for it, as a reference setter does (D-83).
    /// </summary>
    internal void SpoJoinCollection(string associationName, SPOLiteObject item) =>
        SpoFindCollection(associationName, create: (state & State.Committed) == 0)?.SpoItemJoined(item);

    /// <summary>The collection of this object for an association when it was created, else null; for Core.</summary>
    internal SpoCollection? SpoFindCollectionCore(string associationName) => SpoFindCollection(associationName, create: false);

    /// <summary>The error of clearing a required reference, for generated code (SPO1108).</summary>
    /// <returns>The exception to throw.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected SpoObjectStateException SpoReferenceRequired() => new(SpoObjectStateException.ReferenceRequired, GetType().Name);

    /// <summary><see cref="SpoAssignReference"/> for the collection on the other end.</summary>
    internal bool SpoAssignReferenceCore(string associationName, SPOLiteObject? target) => SpoAssignReference(associationName, target);

    // The system path of a reference (a row read through the boxed delegates, or old values put back): the target, a key or nothing is
    // stored with no change bit and no event. When old values are put back (Rollback), the object also goes back into the collection
    // of the target it refers to again and leaves the one it referred to meanwhile.
    private void StoreReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> reference, TTarget? target, bool hasKey, TKey key, string? associationName)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        var old = reference.target;
        if (target is not null)
        {
            reference.target = target;
            reference.key = default!; // read from the target while there is one
            reference.flags = SpoReference<TTarget, TKey>.KeyFlag | SpoReference<TTarget, TKey>.ResolvedFlag;
        }
        else if (hasKey)
            SpoReadReference(ref reference, key);
        else
            reference = default;

        var now = reference.target;
        if ((state & State.Restoring) == 0 || associationName is null || ReferenceEquals(old, now))
            return;
        old?.SpoFindCollection(associationName, create: false)?.SpoItemLeft(this);
        now?.SpoFindCollection(associationName, create: (now.state & State.Committed) == 0)?.SpoItemJoined(this);
    }

    // The change of a reference: by target (hasKey with a target) or by key alone (target null). Equal keys are no change.
    private bool ChangeReference<TTarget, TKey>(
        int slot, string propertyName, ref SpoReference<TTarget, TKey> reference, TTarget? target, bool hasKey, TKey key, string? associationName)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        // First of all, also for an equal value: a read-only object refuses every write (as AcceptsChange does).
        if ((state & State.ReadOnly) != 0)
            throw new SpoObjectStateException(SpoObjectStateException.ReadOnly, GetType().Name);
        if (hasKey ? reference.HasKey && EqualityComparer<TKey>.Default.Equals(reference.Key, key) && !IsOtherUnsaved(target, reference.target, key) : !reference.HasKey)
        {
            // The same row: nothing changes, but an object for a key that was only known as a key makes the reference loaded.
            if (target is not null && reference.target is null)
                SpoResolveReference(ref reference, target);
            return false;
        }
        if ((SpoSetterHooks & SpoHookMask.OnChanging) != 0 && RunsSetterHook(SpoHookMask.OnChanging))
            OnChanging(propertyName, reference.target, target);
        if (PropertyChanging is { } handler)
            handler(this, ChangingArgs.GetOrAdd(propertyName, static name => new PropertyChangingEventArgs(name)));
        // Read behind the changing notifications: a hook may have set this property itself.
        var old = reference.target;
        if (!SpoIsChanged(slot))
            KeepOldValue<object?>(slot, (object?)old ?? reference.KeyObject); // the target when known, else the key: either restores the reference
        reference.target = target;
        reference.key = target is null && hasKey ? key : default!;
        reference.flags = !hasKey ? (byte)0
            : target is null ? SpoReference<TTarget, TKey>.KeyFlag
            : (byte)(SpoReference<TTarget, TKey>.KeyFlag | SpoReference<TTarget, TKey>.ResolvedFlag);
        MarkChanged(slot);
        // Both ends agree in memory (D-83): the object leaves the old target's collection and joins the new target's. A loaded
        // collection changes now; an unloaded one is asked again when it is loaded. A target that was never saved has nothing to
        // load, so its collection is created here if need be: otherwise it would start empty and miss this object.
        if (associationName is not null && !ReferenceEquals(old, target)
            && (owner as ISpoObjectOwner)?.DeferReferenceCollectionMove(this, old, target, associationName) != true)
        {
            old?.SpoFindCollection(associationName, create: false)?.SpoItemLeft(this);
            target?.SpoFindCollection(associationName, create: (target.state & State.Committed) == 0)?.SpoItemJoined(this);
        }
        (owner as ISpoObjectOwner)?.OnReferenceChanged(this);
        NotifyChanged<object?>(propertyName, old, target);
        return true;
    }

    // D-135: new objects whose key the database generates all read 0, so equal keys do not say "the same row": a target that was never
    // saved and still holds 0 is another row than any object but itself, also than a stored key 0.
    private static bool IsOtherUnsaved<TTarget, TKey>(TTarget? target, TTarget? current, TKey key)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull =>
        target is not null && !ReferenceEquals(target, current) && (target.state & State.Committed) == 0
        && (typeof(TKey) == typeof(int) || typeof(TKey) == typeof(long)) && EqualityComparer<TKey>.Default.Equals(key, default!);

    /// <summary>The class name for an error text: namespace-qualified, nested classes dot-separated.</summary>
    internal string SpoEntityName => (GetType().FullName ?? GetType().Name).Replace('+', '.');

    /// <summary>The <c>Id</c> boxed, or null when it is a null <see cref="string"/>; Core turns a kept old target into its key with it.</summary>
    internal abstract object? SpoKeyObject { get; }

    /// <summary>Which of the setter's own hooks (<see cref="OnChanging"/>, <see cref="OnChanged"/>) this object's class overrides, so the setter can skip the others.</summary>
    /// <remarks>
    /// Generated code overrides it with the exact bits of the class. The default names every setter hook, so a class without generated
    /// code always gets its hooks called. A hook whose bit is missing is not called, and its arguments are not boxed. Experimental (D-64).
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual SpoHookMask SpoSetterHooks => SpoHookMask.OnChanging | SpoHookMask.OnChanged;

    /// <summary>The alias properties that read the persistent property <paramref name="propertyName"/> (card P1.F5e.2a), or null when none does.</summary>
    /// <remarks>Generated code overrides it for a class with <c>[SpoAlias]</c> properties; <c>PropertyChanged</c> is raised for each of them after the input's own. Experimental (D-64).</remarks>
    /// <param name="propertyName">The name of the persistent input property.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual string[]? SpoAliasesOf(string propertyName) => null;

    // D-78: a tracked object's owner says whether the hook runs on its side; an untracked object runs every hook.
    private bool RunsSetterHook(SpoHookMask hook) => owner is not ISpoObjectOwner tracking || tracking.RunsHook(this, hook);

    // The rules and the changing notifications before a value is stored; false for an equal value. Throws when the Id may not change.
    private bool AcceptsChange<T>(int slot, string propertyName, T current, T value)
    {
        // First of all, also for an equal value: a read-only object refuses every write before anything is compared, stored or notified.
        if ((state & State.ReadOnly) != 0)
            throw new SpoObjectStateException(SpoObjectStateException.ReadOnly, GetType().Name);
        if (slot == 0 && (state & (State.Committed | State.Linked)) != 0)
            throw new SpoObjectStateException(
                (state & State.Linked) != 0 ? SpoObjectStateException.IdLinked : SpoObjectStateException.IdCommitted, GetType().Name);
        // A tracked object's Id is never empty: the identity map is keyed by it (D-110). An object made with new is never tracked and may hold one.
        if (slot == 0 && owner is not null && IsEmptyKey(value))
            throw new SpoObjectStateException(SpoObjectStateException.IdEmpty, GetType().Name);
        // An unread delayed or withheld slot has no loaded value to compare with: an explicit assignment is a change.
        if (SpoValueComparer<T>.Default.Equals(current, value) && !SpoIsDelayedUnloaded(slot) && !SpoIsNotGranted(slot))
            return false;
        // The old and new value are boxed only for a class that overrides OnChanging (D-119).
        if ((SpoSetterHooks & SpoHookMask.OnChanging) != 0 && RunsSetterHook(SpoHookMask.OnChanging))
            OnChanging(propertyName, current, value);
        if (PropertyChanging is { } handler)
            handler(this, ChangingArgs.GetOrAdd(propertyName, static name => new PropertyChangingEventArgs(name)));
        // Asked last, so a notification that throws leaves the identity map as it was.
        // A new object's Id re-keys its ObjectSpace's identity map at once; the owner may refuse it, and then nothing is stored (D-110).
        if (slot == 0 && owner is ISpoObjectOwner keyOwner)
            keyOwner.OnIdChanging(this, value);
        return true;
    }

    // The old and new value are boxed only for a class that overrides OnChanged.
    private void NotifyChanged<T>(string propertyName, T old, T value)
    {
        if ((SpoSetterHooks & SpoHookMask.OnChanged) != 0 && RunsSetterHook(SpoHookMask.OnChanged))
            OnChanged(propertyName, old, value);
        if (PropertyChanged is { } handler)
            handler(this, ChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name)));
        // Card P1.F5e.2a: an alias is calculated from its inputs, so a bound view must read it again when one of them changes.
        if (PropertyChanged is { } aliasHandler && SpoAliasesOf(propertyName) is { } aliases)
            foreach (var alias in aliases)
                aliasHandler(this, ChangedArgs.GetOrAdd(alias, static name => new PropertyChangedEventArgs(name)));
        // The ObjectSpace last (D-79): it learns of the change, and the values are boxed only when its ObjectChanged has a subscriber.
        if (owner is ISpoObjectOwner tracking && tracking.OnObjectChanged(this, propertyName))
            tracking.OnObjectChanged(this, propertyName, old, value);
    }

    private static bool IsEmptyKey<T>(T value) =>
        (typeof(T) == typeof(string) && string.IsNullOrEmpty(Unsafe.As<T, string?>(ref value)))
        || (typeof(T) == typeof(Guid) && Unsafe.As<T, Guid>(ref value) == Guid.Empty);

    /// <summary>The slot of a persistent property, or -1 when the name is not one.</summary>
    /// <param name="propertyName">The property name, compared ordinally.</param>
    /// <returns>The slot, or -1.</returns>
    /// <remarks>Each level adds its own fields; generated code overrides it for a class's own fields and calls the base for the rest.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual int SlotOf(string propertyName) => -1;

    /// <summary>Called before a real change of a persistent property is stored, before <see cref="PropertyChanging"/>.</summary>
    /// <param name="propertyName">The property name.</param>
    /// <param name="oldValue">The current value, which the property still returns.</param>
    /// <param name="newValue">The value about to be stored.</param>
    /// <remarks>
    /// Not called while <see cref="IsLoading"/> or for a value equal to the current one. It is a notification, not a veto (D-119):
    /// rules belong in <see cref="OnSaving"/> with <c>Reject</c>. If it throws, nothing is stored, no change is tracked and the
    /// exception passes to the setter's caller. Do not set the same property from it. Experimental (D-64).
    /// </remarks>
    protected virtual void OnChanging(string propertyName, object? oldValue, object? newValue)
    {
    }

    /// <summary>Called after a persistent property changed for real, before <see cref="PropertyChanged"/>.</summary>
    /// <param name="propertyName">The property name.</param>
    /// <param name="oldValue">The value before the change.</param>
    /// <param name="newValue">The value after the change.</param>
    /// <remarks>Not called while <see cref="IsLoading"/> or for a value equal to the current one.</remarks>
    protected virtual void OnChanged(string propertyName, object? oldValue, object? newValue)
    {
    }

    // ---- Lifecycle hooks (D-78): declared here so every level has them; the generator records overrides in SpoHookMask ----

    /// <summary>Called once for a new object created by <c>CreateObject</c> of its ObjectSpace; never for a loaded object.</summary>
    /// <remarks>
    /// Runs after the <c>Id</c> is set and the object is tracked as new, just before <c>CreateObject</c> returns; values set here go
    /// through the normal setters. If it throws, the object is not tracked and the exception passes to the caller.
    /// Sync only: no I/O is expected here. Experimental (D-64).
    /// </remarks>
    protected virtual void AfterConstruction()
    {
    }

    /// <summary>Called before the object is inserted or updated; may change this or other objects, or reject the save through <paramref name="save"/>.</summary>
    /// <param name="save">The saving context; do not keep it beyond the call.</param>
    /// <remarks>
    /// <para>
    /// Called by a sync commit for every tracked object it will insert or update, before the transaction starts. An async commit calls
    /// <see cref="OnSavingAsync"/>, whose default calls this method. An object pending delete does not get it: it gets
    /// <see cref="OnDeleting"/> (D-123).
    /// </para>
    /// <para>
    /// The hooks run in passes, and the order of the objects inside a pass is not guaranteed. A hook may run again in the same commit
    /// (see <see cref="SpoSavingContext"/> for when), so it must be safe to repeat. The hook may call its ObjectSpace to read (<c>GetObjectByKey</c>,
    /// queries, <c>Load</c>) and to change (<c>CreateObject</c>, <c>Delete</c>): an object it creates joins the commit and
    /// gets its own <c>OnSaving</c> in the next pass, an object it deletes its <c>OnDeleting</c>. <c>CommitChanges</c> and <c>Dispose</c>
    /// are refused (SPO1085). A failed commit undoes nothing the hook did: the values it set stay as tracked changes, the objects it
    /// created stay tracked as new and the deletes it asked for stay pending. Experimental (D-64).
    /// </para>
    /// </remarks>
    protected virtual void OnSaving(SpoSavingContext save)
    {
    }

    /// <summary>The async form of <see cref="OnSaving"/>, called by an async commit.</summary>
    /// <param name="save">The saving context; do not keep it beyond the call.</param>
    /// <returns>A task that completes when the hook is done; the default calls <see cref="OnSaving"/> and completes at once.</returns>
    /// <remarks>Override <see cref="OnSaving"/> too: a sync commit never calls this method (SPO0044) and fails with SPO1082 when only this form is overridden. Experimental (D-64).</remarks>
    protected virtual ValueTask OnSavingAsync(SpoSavingContext save)
    {
        OnSaving(save);
        return default;
    }

    /// <summary>Called on the server side of a save, after every <see cref="OnSaving"/>; may reject the save through <paramref name="save"/>.</summary>
    /// <param name="save">The saving context; do not keep it beyond the call.</param>
    /// <remarks>
    /// <para>
    /// Called once per commit attempt for every object the commit inserts or updates, after the saving passes have settled, inside the
    /// transaction and before the first statement (D-123). With a direct connection the server is the same process, so every commit
    /// calls it. A sync commit calls this method, an async commit <see cref="OnSavingServerAsync"/>. An object pending delete does not
    /// get it.
    /// </para>
    /// <para>
    /// The hook may change its own object and may read through its ObjectSpace (the reads run inside the transaction). It must not
    /// change another object, create or delete one: the saving hooks would not see that change, so the commit fails closed (SPO1086 for
    /// a changed object, SPO1085 for the refused call) and the transaction is rolled back. A rejection also rolls back, after every
    /// server hook ran. Keep it short: the transaction is open while it runs. Experimental (D-64).
    /// </para>
    /// </remarks>
    protected virtual void OnSavingServer(SpoSavingContext save)
    {
    }

    /// <summary>The async form of <see cref="OnSavingServer"/>, called by an async commit.</summary>
    /// <param name="save">The saving context; do not keep it beyond the call.</param>
    /// <returns>A task that completes when the hook is done; the default calls <see cref="OnSavingServer"/> and completes at once.</returns>
    /// <remarks>Override <see cref="OnSavingServer"/> too: a sync commit never calls this method (SPO0044) and fails with SPO1082 when only this form is overridden. Experimental (D-64).</remarks>
    protected virtual ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        OnSavingServer(save);
        return default;
    }

    /// <summary>Called after the object was inserted or updated and the commit succeeded.</summary>
    /// <remarks>
    /// <para>
    /// Called once per commit, after the transaction committed and the object is in its committed state: no longer new, without
    /// changes, with its new version. A sync commit calls this method, an async commit <see cref="OnSavedAsync"/>. It is never called
    /// after a commit that failed, was rejected or cancelled, or whose outcome is unknown. Inside a transaction the application owns,
    /// "committed" means the save went into that transaction; a later rollback by the application does not take the call back.
    /// </para>
    /// <para>
    /// The data is already committed; a failure here cannot undo it. If the hook throws, the other <c>OnSaved</c> and
    /// <c>OnDeleted</c> hooks of the commit still run, and then the commit throws one <c>SpoAfterCommitException</c> (SPO1087) that
    /// holds every hook's exception (D-124). The hook may call its ObjectSpace as <see cref="OnSaving"/> may; what it changes is a
    /// tracked change for the next commit, and nothing is written for it now. Experimental (D-64).
    /// </para>
    /// </remarks>
    protected virtual void OnSaved()
    {
    }

    /// <summary>The async form of <see cref="OnSaved"/>, called by an async commit.</summary>
    /// <returns>A task that completes when the hook is done; the default calls <see cref="OnSaved"/> and completes at once.</returns>
    /// <remarks>Override <see cref="OnSaved"/> too: a sync commit never calls this method (SPO0044) and fails with SPO1082, before anything is written, when only this form is overridden. Experimental (D-64).</remarks>
    protected virtual ValueTask OnSavedAsync()
    {
        OnSaved();
        return default;
    }

    /// <summary>Called before the object is deleted; may reject the delete through <paramref name="delete"/>.</summary>
    /// <param name="delete">The deleting context; do not keep it beyond the call.</param>
    /// <remarks>
    /// <para>
    /// Called by the commit, not by <c>Delete</c>: once per commit attempt for every saved object that is pending delete, soft or
    /// hard, in the passes that also run <see cref="OnSaving"/>, before the transaction starts (D-123). A sync commit calls this method,
    /// an async commit <see cref="OnDeletingAsync"/>. A deleted object gets this hook only, never <see cref="OnSaving"/> or
    /// <see cref="OnSavingServer"/>. A new object that is deleted before its first commit was never written and gets no hook.
    /// </para>
    /// <para>
    /// A rejection joins those of the saving hooks (SPO1081); the delete then stays pending. What the hook changes on its own object
    /// is written with a soft delete and dropped with a hard one; what it changes on another object runs that object's
    /// <c>OnSaving</c>. It may call its ObjectSpace as <see cref="OnSaving"/> may. Experimental (D-64).
    /// </para>
    /// </remarks>
    protected virtual void OnDeleting(SpoDeletingContext delete)
    {
    }

    /// <summary>The async form of <see cref="OnDeleting"/>, called by an async commit.</summary>
    /// <param name="delete">The deleting context; do not keep it beyond the call.</param>
    /// <returns>A task that completes when the hook is done; the default calls <see cref="OnDeleting"/> and completes at once.</returns>
    /// <remarks>Override <see cref="OnDeleting"/> too: a sync commit never calls this method (SPO0044) and fails with SPO1082 when only this form is overridden. Experimental (D-64).</remarks>
    protected virtual ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        OnDeleting(delete);
        return default;
    }

    /// <summary>Called after the object was deleted, softly or for real, and the commit succeeded.</summary>
    /// <remarks>
    /// Called once per commit, under the rules of <see cref="OnSaved"/> (D-124). The object has already left its ObjectSpace: it is no
    /// longer tracked, and a read of its key finds no row or a hidden one. The delete is already committed; a failure here cannot undo
    /// it, and it is reported with the other after-commit failures (SPO1087). Experimental (D-64).
    /// </remarks>
    protected virtual void OnDeleted()
    {
    }

    /// <summary>The async form of <see cref="OnDeleted"/>, called by an async commit.</summary>
    /// <returns>A task that completes when the hook is done; the default calls <see cref="OnDeleted"/> and completes at once.</returns>
    /// <remarks>Override <see cref="OnDeleted"/> too: a sync commit never calls this method (SPO0044) and fails with SPO1082, before anything is written, when only this form is overridden. Experimental (D-64).</remarks>
    protected virtual ValueTask OnDeletedAsync()
    {
        OnDeleted();
        return default;
    }

    /// <summary>Called before a row is read into the object; not for an object found in the identity map.</summary>
    /// <remarks>
    /// <see cref="IsLoading"/> is true and the persistent properties still hold their defaults; the row overwrites whatever is set here.
    /// If it throws, the load fails and the object is not tracked. Sync only: no I/O is expected here, and the ObjectSpace cannot be
    /// called from it (SPO1085): a row is being read on its connection. Experimental (D-64).
    /// </remarks>
    protected virtual void OnLoading()
    {
    }

    /// <summary>Called after a row was read into the object; not for an object found in the identity map.</summary>
    /// <remarks>
    /// Loading has ended: <see cref="IsLoading"/> is false and the loaded values are the baseline. A persistent property assigned here
    /// is therefore a tracked change, and the next commit writes it. It is not the place for derived display values; keep those in a
    /// property that is not persistent. If it throws, the load fails and the object is not tracked. Sync only: no I/O is expected here,
    /// and it may read through its ObjectSpace (<c>GetObjectByKey</c>, queries, <c>Load</c>, a lazy read of a reference or a
    /// collection): it runs once the rows of the statement are read, in row order. It may not change or commit through the
    /// ObjectSpace (SPO1085). Experimental (D-64).
    /// </remarks>
    protected virtual void OnLoaded()
    {
    }

    // ---- Internal access for Core (D-106) ----

    /// <summary>The ObjectSpace this object belongs to, or null.</summary>
    internal object? SpoOwner => owner;

    /// <summary>Runs <see cref="AfterConstruction"/> for Core; the caller has checked the hook mask.</summary>
    internal void SpoAfterConstruction() => AfterConstruction();

    /// <summary>Runs <see cref="OnSaving"/> for a sync commit; the caller has checked the hook mask.</summary>
    internal void SpoOnSaving(SpoSavingContext save) => OnSaving(save);

    /// <summary>Runs <see cref="OnSavingAsync"/> for an async commit; the caller has checked the hook mask.</summary>
    internal ValueTask SpoOnSavingAsync(SpoSavingContext save) => OnSavingAsync(save);

    /// <summary>Runs <see cref="OnSavingServer"/> for a sync commit; the caller has checked the hook mask.</summary>
    internal void SpoOnSavingServer(SpoSavingContext save) => OnSavingServer(save);

    /// <summary>Runs <see cref="OnSavingServerAsync"/> for an async commit; the caller has checked the hook mask.</summary>
    internal ValueTask SpoOnSavingServerAsync(SpoSavingContext save) => OnSavingServerAsync(save);

    /// <summary>Runs <see cref="OnSaved"/> for a sync commit; the caller has checked the hook mask.</summary>
    internal void SpoOnSaved() => OnSaved();

    /// <summary>Runs <see cref="OnSavedAsync"/> for an async commit; the caller has checked the hook mask.</summary>
    internal ValueTask SpoOnSavedAsync() => OnSavedAsync();

    /// <summary>Runs <see cref="OnDeleted"/> for a sync commit; the caller has checked the hook mask.</summary>
    internal void SpoOnDeleted() => OnDeleted();

    /// <summary>Runs <see cref="OnDeletedAsync"/> for an async commit; the caller has checked the hook mask.</summary>
    internal ValueTask SpoOnDeletedAsync() => OnDeletedAsync();

    /// <summary>Runs <see cref="OnDeleting"/> for a sync commit; the caller has checked the hook mask.</summary>
    internal void SpoOnDeleting(SpoDeletingContext delete) => OnDeleting(delete);

    /// <summary>Runs <see cref="OnDeletingAsync"/> for an async commit; the caller has checked the hook mask.</summary>
    internal ValueTask SpoOnDeletingAsync(SpoDeletingContext delete) => OnDeletingAsync(delete);

    /// <summary>Whether a setter changed a value since <see cref="SpoClearTouched"/>; the commit's saving passes (D-121) and its server phase (D-123) read it.</summary>
    internal bool SpoTouched => (state & State.Touched) != 0;

    /// <summary>Called after the object's own saving hook ran: what it changed on itself asks for no further run.</summary>
    internal void SpoClearTouched() => state &= ~State.Touched;

    /// <summary>Runs <see cref="OnLoading"/> for Core; the caller has checked the hook mask.</summary>
    internal void SpoOnLoading() => OnLoading();

    /// <summary>Runs <see cref="OnLoaded"/> for Core; the caller has checked the hook mask.</summary>
    internal void SpoOnLoaded() => OnLoaded();

    /// <summary>The slot of a persistent property of this class, or -1; Core maps its columns to slots with it.</summary>
    internal int SpoSlotOf(string propertyName) => SlotOf(propertyName);

    /// <summary>Whether the object was loaded or committed once with success, so its <c>Id</c> is fixed.</summary>
    internal bool SpoIsCommitted => (state & State.Committed) != 0;

    /// <summary>Whether another object refers to this one by its <c>Id</c>.</summary>
    internal bool SpoIsLinked => (state & State.Linked) != 0;

    /// <summary>Whether any slot changed since the object was loaded or last committed.</summary>
    internal bool SpoHasChanges
    {
        get
        {
            if (changed != 0)
                return true;
            if (changedAbove is not null)
                foreach (var word in changedAbove)
                    if (word != 0)
                        return true;
            return false;
        }
    }

    /// <summary>Joins <paramref name="objectSpace"/> on load or <c>CreateObject</c>; joining the one it already belongs to does nothing.</summary>
    /// <exception cref="SpoObjectStateException">The object belongs to another ObjectSpace (SPO1074).</exception>
    internal void SpoAttach(object objectSpace, int entitySlotCount = 0)
    {
        ArgumentNullException.ThrowIfNull(objectSpace);
        if (owner is not null && !ReferenceEquals(owner, objectSpace))
            throw new SpoObjectStateException(SpoObjectStateException.OwnedByOtherObjectSpace, GetType().Name);
        owner = objectSpace;
        if (entitySlotCount > 0)
            slotCount = entitySlotCount;
    }

    /// <summary>Whether a read-only query read this object: it belongs to no ObjectSpace and every setter throws SPO1089 (D-118).</summary>
    internal bool SpoIsReadOnly => (state & State.ReadOnly) != 0;

    /// <summary>Marks the object as read by a read-only query, before its row is applied. There is no way back.</summary>
    internal void SpoMarkReadOnly() => state |= State.ReadOnly;

    /// <summary>Sets the slot count of an object that joins no ObjectSpace (a read-only one), as <see cref="SpoAttach"/> does for the others.</summary>
    internal void SpoSetSlotCount(int entitySlotCount)
    {
        if (entitySlotCount > 0)
            slotCount = entitySlotCount;
    }

    /// <summary>Leaves its ObjectSpace, for example when that ObjectSpace forgets the object.</summary>
    internal void SpoDetach() => owner = null;

    /// <summary>Starts loading: setters only store until <see cref="SpoEndLoading"/>.</summary>
    internal void SpoBeginLoading() => state |= State.Loading;

    /// <summary>Ends loading: the loaded values are the baseline, and the <c>Id</c> is fixed.</summary>
    internal void SpoEndLoading()
    {
        state = (state & ~State.Loading) | State.Committed;
        ClearChanges();
    }

    /// <summary>Leaves loading without making the current values the baseline: a reload that failed before its row was applied.</summary>
    internal void SpoAbortLoading() => state &= ~State.Loading;

    /// <summary>Starts putting old values back (<c>Rollback</c>, D-106): the system path, in which setters only store.</summary>
    internal void SpoBeginRestore() => state |= State.Loading | State.Restoring;

    /// <summary>Ends the restore: the values are those of load or of the last commit again, so change bits and old values are cleared.</summary>
    internal void SpoEndRestore()
    {
        state &= ~(State.Loading | State.Restoring | State.Touched);
        ClearChanges();
    }

    /// <summary>Raises <see cref="PropertyChanged"/> for a property the system path changed, so a bound view shows the value.</summary>
    internal void SpoRaisePropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, ChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name)));

    /// <summary>As <see cref="SpoRaisePropertyChanged(string)"/>, but every subscriber is called whatever the others throw; the exceptions are added to <paramref name="failures"/>.</summary>
    internal void SpoRaisePropertyChanged(string propertyName, List<Exception> failures)
    {
        if (PropertyChanged is { } handler)
            Notify(handler, ChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name)), failures);
    }

    /// <summary>After a successful commit: clears change bits and old values and fixes the <c>Id</c>. A failed commit never calls it (D-30).</summary>
    internal void SpoAcceptChanges()
    {
        state |= State.Committed;
        // A delayed slot the code wrote is written to its row now: its value is known, so the next read loads nothing (card P1.F5e.1).
        if ((state & State.DelayedUnloaded) != 0)
            ClearDelayedOfChanged();
        ClearChanges();
    }

    private void ClearDelayedOfChanged()
    {
        if (!DelayedSlots.TryGetValue(this, out var delayed))
            return;
        for (var word = 0; word < delayed.Bits.Length; word++)
            for (var bit = 0; bit < 64; bit++)
                if ((delayed.Bits[word] & (1UL << bit)) != 0 && SpoIsChanged(word * 64 + bit))
                    SpoClearDelayedUnloaded(word * 64 + bit);
    }

    /// <summary>
    /// Takes the change bits and old values off the object, for a commit inside a transaction block that wrote them (D-86); null when
    /// nothing had changed. Unlike <see cref="SpoAcceptChanges"/> it does not make the object a committed one.
    /// </summary>
    internal SpoChangeSnapshot? SpoTakeChanges()
    {
        if (!SpoHasChanges)
        {
            state &= ~State.Touched;
            return null;
        }
        var taken = new SpoChangeSnapshot();
        for (var slot = 0; slot < InlineSlots; slot++)
            if ((changed & (1UL << slot)) != 0)
                taken.Keep(slot, SpoOldValue(slot));
        if (changedAbove is not null)
            for (var slot = InlineSlots; slot < InlineSlots + changedAbove.Length * 64; slot++)
                if (SpoIsChanged(slot))
                    taken.Keep(slot, SpoOldValue(slot));
        ClearChanges();
        return taken;
    }

    /// <summary>
    /// Puts back what <see cref="SpoTakeChanges"/> took, when the block that wrote the object is rolled back: the object is changed
    /// in those slots again, with the old values of that time, and stays changed in the slots a setter changed since.
    /// </summary>
    internal void SpoPutBackChanges(SpoChangeSnapshot earlier)
    {
        if (SpoTakeChanges() is { } since)
            earlier.Absorb(since);
        foreach (var (slot, old) in earlier.Slots)
        {
            KeepOldValue(slot, old);
            SetChanged(slot); // the value stays as it is: no new change version
        }
    }

    /// <summary>
    /// Takes the change bit and the old value off one slot: Core put the slot's value back through the system path, to what it was
    /// before a commit that failed had set it (a sequential number, D-87). The other slots keep their state.
    /// </summary>
    internal void SpoForgetChange(int slot)
    {
        if (slot < InlineSlots)
            changed &= ~(1UL << slot);
        else if (changedAbove is not null && (slot - InlineSlots) / 64 is var word && word < changedAbove.Length)
            changedAbove[word] &= ~(1UL << (slot % 64));
        if (oldValues is not null && slot >= oldBase && slot - oldBase < oldValues.Length)
            oldValues[slot - oldBase] = null;
    }

    /// <summary>Fixes the <c>Id</c> of an object a transaction block inserted and has not committed yet; its row exists (D-86, D-110).</summary>
    internal void SpoFreezeId() => state |= State.Linked;

    /// <summary>Takes back <see cref="SpoFreezeId"/> when the block that inserted the object is rolled back.</summary>
    internal void SpoUnfreezeId() => state &= ~State.Linked;

    /// <summary>The block that inserted the object has committed: it is a saved object now. Changes made since the block wrote it stay.</summary>
    internal void SpoMarkCommitted() => state |= State.Committed;

    /// <summary>
    /// Starts capturing writes as "changed on the server side" (D-80): from now on every real write of a slot, by a setter or by the system,
    /// sets the slot's bit in a third mask. Allocated only here, so an ObjectSpace without a server-change sink never pays for it.
    /// </summary>
    internal void SpoBeginServerCapture()
    {
        ServerMasks.AddOrUpdate(this, new ServerMask { Bits = new ulong[(Math.Max(slotCount, 16) + 63) / 64] });
        state |= State.ServerCapture;
    }

    /// <summary>Stops capturing and drops the mask.</summary>
    internal void SpoEndServerCapture()
    {
        state &= ~State.ServerCapture;
        ServerMasks.Remove(this);
    }

    /// <summary>Whether a capture started on this object; one that did not was created after the baseline of the commit.</summary>
    internal bool SpoHasServerCapture => (state & State.ServerCapture) != 0;

    /// <summary>Whether the slot was written on the server side since <see cref="SpoBeginServerCapture"/>.</summary>
    internal bool SpoIsServerChanged(int slot) =>
        (state & State.ServerCapture) != 0 && ServerMasks.TryGetValue(this, out var mask) && (slot >> 6) < mask.Bits.Length
        && (mask.Bits[slot >> 6] & (1UL << (slot & 63))) != 0;

    /// <summary>Sets the bit of a slot the system wrote, when a capture is on; the caller has compared the values (D-30).</summary>
    internal void SpoMarkServer(int slot)
    {
        if ((state & State.ServerCapture) == 0 || !ServerMasks.TryGetValue(this, out var mask))
            return;
        var word = slot >> 6;
        if (word >= mask.Bits.Length)
            Array.Resize(ref mask.Bits, word + 1);
        mask.Bits[word] |= 1UL << (slot & 63);
    }

    // ---- Change versions for nested ObjectSpaces (D-82, card P1.F5b.2a) ----

    /// <summary>
    /// Starts counting the writes of this object's slots: its ObjectSpace has had a child. Nothing is allocated here; the side structure is
    /// made by the first write. There is no way back, and a commit never resets the versions.
    /// </summary>
    internal void SpoStartVersions() => state |= State.Versioned;

    /// <summary>
    /// The version of the last write of any slot since the counting started; 0 for an object never written to. A child ObjectSpace keeps it
    /// as the stamp of its copy.
    /// </summary>
    internal uint SpoChangeVersion => (state & State.Versioned) != 0 && Versions.TryGetValue(this, out var versions) ? versions.Current : 0;

    /// <summary>Whether the side structure of the versions exists: it is made by the first counted write.</summary>
    internal bool SpoHasChangeVersions => Versions.TryGetValue(this, out _);

    /// <summary>The version at which the slot was last written; 0 when it was not written since the counting started.</summary>
    internal uint SpoSlotVersion(int slot) =>
        (state & State.Versioned) != 0 && Versions.TryGetValue(this, out var versions) && slot < versions.Slots.Length ? versions.Slots[slot] : 0;

    /// <summary>
    /// Counts one write of a slot, by a setter or by the system, when the object is counted: the version rises and the slot takes it. A caller
    /// that writes past the setters calls it itself.
    /// </summary>
    internal void SpoNoteWrite(int slot)
    {
        if ((state & State.Versioned) != 0)
            AddVersion(slot);
    }

    private void AddVersion(int slot)
    {
        var versions = Versions.GetValue(this, static _ => new ChangeVersions());
        if (slot >= versions.Slots.Length)
            Array.Resize(ref versions.Slots, Math.Max(slotCount, slot + 1));
        versions.Slots[slot] = ++versions.Current;
    }

    /// <summary>
    /// Stops counting while Core writes values it takes back at once (the write gate evaluates a row as a commit would store it); the result
    /// goes to <see cref="SpoResumeVersions"/>.
    /// </summary>
    internal bool SpoPauseVersions()
    {
        var counting = (state & State.Versioned) != 0;
        state &= ~State.Versioned;
        return counting;
    }

    /// <summary>Counts again after <see cref="SpoPauseVersions"/>.</summary>
    internal void SpoResumeVersions(bool counting)
    {
        if (counting)
            state |= State.Versioned;
    }

    /// <summary>A system field took another value: the server-side mark of a capture and the change version of its slot.</summary>
    internal void SpoNoteSystemWrite(int slot)
    {
        SpoMarkServer(slot);
        SpoNoteWrite(slot);
    }

    /// <summary>Whether the slot changed since the object was loaded or last committed.</summary>
    internal bool SpoIsChanged(int slot)
    {
        if (slot < InlineSlots)
            return (changed & (1UL << slot)) != 0;
        var word = (slot - InlineSlots) / 64;
        return changedAbove is not null && word < changedAbove.Length && (changedAbove[word] & (1UL << (slot % 64))) != 0;
    }

    /// <summary>The value the slot had before its first change since load or commit; meaningful only while <see cref="SpoIsChanged"/>.</summary>
    internal object? SpoOldValue(int slot) =>
        oldValues is not null && slot >= oldBase && slot - oldBase < oldValues.Length ? oldValues[slot - oldBase] : null;

    // ---- Row path (D-107) ----

    /// <summary>Reads the framework-owned slots of this level and the levels below from the current row.</summary>
    /// <param name="reader">The row, bound to this entity's table.</param>
    /// <remarks>
    /// Generated <c>ReadOwn</c> calls it first, then reads the class's own slots. Values go through the system path, so reading sets no
    /// change bit and raises no event. A slot the row does not have is skipped.
    /// </remarks>
    /// <remarks>It never throws for NULL itself: a typed getter of the reader throws on a NULL in a non-nullable read, and nullable slots are read with <c>IsNull</c> first.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual void ReadBase(ISpoRowReader reader) => ArgumentNullException.ThrowIfNull(reader);

    /// <summary>Writes the framework-owned slots of this level and the levels below to <paramref name="writer"/>, in slot order.</summary>
    /// <param name="writer">The statement parameters, bound to this entity's table.</param>
    /// <param name="changedOnly">True writes only the slots whose change bit is set (an update); false writes every slot (an insert).</param>
    /// <remarks>
    /// Generated <c>WriteOwn</c> calls it first, then writes the class's own slots. <paramref name="changedOnly"/> covers only the change bits:
    /// the system columns of an UPDATE (<c>ModifiedAt</c>, <c>Version</c>) are added by Core (P1.F2.9).
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual void WriteBase(ISpoRowWriter writer, bool changedOnly) => ArgumentNullException.ThrowIfNull(writer);

    // ---- Copies for a nested ObjectSpace (card P1.F5b.1, D-82) ----

    /// <summary>Copies the class's own slots from <paramref name="source"/>, an instance of the same class; generated code overrides it and calls the base first.</summary>
    /// <param name="source">The object to copy from: the parent ObjectSpace's instance.</param>
    /// <remarks>
    /// Core calls it while the new object is loading (the system path: no change bit, no event). A reference is copied as its key only, so a
    /// child resolves the target through its own identity map on the first read; a collection is not copied. A slot the source holds
    /// without a value (not granted, <c>SpoCanCopy</c> false) is skipped.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual void CopyOwn(SPOLiteObject source) => ArgumentNullException.ThrowIfNull(source);

    /// <summary>Whether the value of <paramref name="slot"/> of <paramref name="source"/> can be read: false when it was loaded without it (not granted).</summary>
    /// <param name="source">The object from which the slot would be copied.</param>
    /// <param name="slot">The zero-based tracking slot to check.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static bool SpoCanCopy(SPOLiteObject source, int slot) => !source.SpoIsNotGranted(slot) && !source.SpoIsDelayedUnloaded(slot);

    /// <summary>Copies a reference as its key: the copy resolves its target on the first read, through its own ObjectSpace.</summary>
    /// <typeparam name="TTarget">The entity type referenced by both slots.</typeparam>
    /// <typeparam name="TKey">The target entity's key type.</typeparam>
    /// <param name="to">The destination reference slot.</param>
    /// <param name="from">The source reference slot. A source without a key clears the destination.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static void SpoCopyReference<TTarget, TKey>(ref SpoReference<TTarget, TKey> to, in SpoReference<TTarget, TKey> from)
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        if (from.HasKey)
            SpoReadReference(ref to, from.Key);
        else
            to = default;
    }

    /// <summary>
    /// Makes this object, new from the factory and loading, a copy of <paramref name="source"/>: the framework-owned system fields, then the
    /// class's own slots, then the slots the source holds without a value. The <c>Id</c> is set by the caller first.
    /// </summary>
    internal void SpoCopyFrom(SPOLiteObject source)
    {
        if (SpoHasSystemFields && source.SpoHasSystemFields)
        {
            SystemCreatedAt = source.SystemCreatedAt;
            SystemModifiedAt = source.SystemModifiedAt;
            SystemIsDeleted = source.SystemIsDeleted;
            SystemDeletedAt = source.SystemDeletedAt;
            SystemVersion = source.SystemVersion;
            SystemCreatedBy = source.SystemCreatedBy;
            SystemModifiedBy = source.SystemModifiedBy;
            SystemDeletedBy = source.SystemDeletedBy;
            // Card P1.F14.2: the Guid actor ids; null stays null without allocating the holder.
            SystemCreatedById = source.SystemCreatedById;
            SystemModifiedById = source.SystemModifiedById;
            SystemDeletedById = source.SystemDeletedById;
        }
        CopyOwn(source);
        // Card P1.F5e.1: a delayed slot the source did not read stays not read in the copy, which loads it through its own ObjectSpace.
        ulong[]? unread = null;
        if ((source.state & State.DelayedUnloaded) != 0 && DelayedSlots.TryGetValue(source, out var delayed))
        {
            unread = (ulong[])delayed.Bits.Clone();
            for (var word = 0; word < unread.Length; word++)
                for (var bit = 0; bit < 64; bit++)
                    if ((unread[word] & (1UL << bit)) != 0 && source.SpoIsChanged(word * 64 + bit))
                        unread[word] &= ~(1UL << bit); // the source's code wrote it: the copy holds that value
        }
        SpoSetDelayedUnloaded(unread);
        if ((source.state & State.NotGranted) == 0 || !NotGrantedSlots.TryGetValue(source, out var bits))
            return;
        // A slot the source's code set since its load has a value now: only the others stay withheld.
        var copy = (ulong[])bits.Clone();
        for (var word = 0; word < copy.Length; word++)
            for (var bit = 0; bit < 64; bit++)
                if ((copy[word] & (1UL << bit)) != 0 && source.SpoIsChanged(word * 64 + bit))
                    copy[word] &= ~(1UL << bit);
        SpoSetNotGranted(copy);
    }

    /// <summary>Whether a slot is written: always for an insert, only when changed for an update.</summary>
    /// <param name="slot">The zero-based tracking slot.</param>
    /// <param name="changedOnly">True checks the changed bit for an update. False includes the slot for an insert.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool IsSlotWritten(int slot, bool changedOnly) => !changedOnly || SpoIsChanged(slot);

    // ---- System path (D-106): values Core writes itself never set a change bit or raise an event ----

    /// <summary>Sets the key read by <c>ReadKey</c> before <c>ReadOwn</c> runs, so <c>ReadBase</c> does not read slot 0 a second time (P1.F6a.4).</summary>
    internal virtual void SystemSetIdValue(object value)
    {
    }

    /// <summary>The same for a key of the entity's own type, without boxing it (card P1.F6.A11).</summary>
    internal virtual void SystemSetIdValue<T>(T value) where T : notnull
    {
    }

    /// <summary>Stores the <c>Id</c> of a new object that <c>CreateObject</c> was given a key for: a system write, with no change bit and no event (D-106).</summary>
    internal virtual void SystemAssignId(object value)
    {
    }

    /// <summary>Whether the entity's current <c>Id</c> equals <paramref name="expected"/> (a null <c>Id</c> never does), without allocating a new <see cref="SpoKeyValue"/> (P1.F6a.4).</summary>
    internal virtual bool SpoHasValidKey(SpoKeyValue expected) => false;

    /// <summary>The same for a key of the entity's own type, without making a <see cref="SpoKeyValue"/> or boxing it (card P1.F6.A11).</summary>
    internal virtual bool SpoHasValidKey<T>(T expected) where T : notnull => false;

    /// <summary>Makes the <c>Id</c> ready to be copied by a link: fills an empty <see cref="Guid"/>, refuses an empty <see cref="string"/> (D-110).</summary>
    internal virtual void SpoPrepareLink(ISpoObjectOwner? reachable)
    {
    }

    /// <summary>Whether the object has the system fields of <see cref="SPOObject{TKey}"/>; the system properties below need it.</summary>
    internal virtual bool SpoHasSystemFields => false;

    internal virtual DateTime SystemCreatedAt
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual DateTime SystemModifiedAt
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual bool SystemIsDeleted
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual DateTime? SystemDeletedAt
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual long SystemVersion
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual string? SystemCreatedBy
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual string? SystemModifiedBy
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual string? SystemDeletedBy
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    // Card P1.F14.2: the Guid ids of the "by" users; stored only when the model has actor id columns (built-in security).
    internal virtual Guid? SystemCreatedById
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual Guid? SystemModifiedById
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    internal virtual Guid? SystemDeletedById
    {
        get => throw NoSystemFields();
        set => throw NoSystemFields();
    }

    // A framework bug, never an application error, so the message is not localised.
    private InvalidOperationException NoSystemFields() => new($"'{GetType().Name}' has no system fields; check SpoHasSystemFields first.");

    private int RequireSlot(string propertyName)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        var slot = SlotOf(propertyName);
        return slot >= 0
            ? slot
            : throw new ArgumentException(AbstractionsMessages.PropertyNotPersistent(GetType().Name, propertyName), nameof(propertyName));
    }

    // default! is the property's own default (null for a reference type) until a value is stored.
    private T ValueAt<T>(int slot) => values is not null && slot < values.Length && values[slot] is T value ? value : default!;

    /// <summary>
    /// Marks a slot changed whose value a setter was given but found equal (card P1.F26.28): a server applying a client's change set writes every
    /// field the client sent, as the client's own set-back value keeps its bit (D-106). The old value is the current one; no server bit is set,
    /// since the value is the client's. A slot already changed keeps its state.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="current">The slot's current value, kept as its old value.</param>
    internal void SpoMarkWritten(int slot, object? current)
    {
        if (SpoIsChanged(slot))
            return;
        KeepOldValue(slot, current);
        SpoNoteWrite(slot);
        state |= State.Touched;
        AnnounceFirstChange();
        SetChangeBit(slot);
    }

    // A value was written by a setter: the slot is versioned for the child ObjectSpaces and marked changed.
    private void MarkChanged(int slot)
    {
        SpoNoteWrite(slot);
        SetChanged(slot);
    }

    // Marks the slot changed without a write of its value, as when a rolled back block gives the change bits back.
    private void SetChanged(int slot)
    {
        state |= State.Touched;
        if ((state & State.ServerCapture) != 0)
            SpoMarkServer(slot);
        AnnounceFirstChange();
        SetChangeBit(slot);
    }

    /// <summary>
    /// Tells the owner the object was changed past the setters (a system write that sets no change bit), so the next commit still visits it
    /// and its key rules see the change (card P1.F6.A13).
    /// </summary>
    internal void SpoAnnounceSystemWrite() => (owner as ISpoObjectOwner)?.OnFirstChange(this);

    // The owner learns of the first change bit only (card P1.F6.A13): its next commit visits the changed objects and not every tracked one.
    private void AnnounceFirstChange()
    {
        if (!SpoHasChanges && owner is ISpoObjectOwner tracking)
            tracking.OnFirstChange(this);
    }

    private void SetChangeBit(int slot)
    {
        if (slot < InlineSlots)
        {
            changed |= 1UL << slot;
            return;
        }
        var word = (slot - InlineSlots) / 64;
        if (changedAbove is null || changedAbove.Length <= word)
            Array.Resize(ref changedAbove, word + 1);
        changedAbove[word] |= 1UL << (slot % 64);
    }

    private void KeepOldValue<T>(int slot, T old)
    {
        if (oldValues is null)
        {
            var baseSlot = SpoHasSystemFields && slot >= SystemSlotEnd
                ? SystemSlotEnd
                : (state & (State.Committed | State.Linked)) != 0 && slot >= 1
                    ? 1
                    : 0;
            var totalSlots = slotCount > slot ? slotCount : Math.Max(slot + 1, SpoHasSystemFields ? 16 : 8);
            oldBase = (byte)baseSlot;
            oldValues = new object?[totalSlots - baseSlot];
            oldValues[slot - baseSlot] = old;
            return;
        }
        if (slot < oldBase)
        {
            var shift = oldBase - slot;
            var expanded = new object?[oldValues.Length + shift];
            Array.Copy(oldValues, 0, expanded, shift, oldValues.Length);
            oldBase = (byte)slot;
            oldValues = expanded;
        }
        else if (slot - oldBase >= oldValues.Length)
        {
            Array.Resize(ref oldValues, slot - oldBase + 1);
        }
        oldValues[slot - oldBase] = old;
    }

    private void StoreValue<T>(int slot, T value)
    {
        if (values is null || values.Length <= slot)
            Array.Resize(ref values, slotCount > slot ? slotCount : Math.Max(slot + 1, 16));
        values[slot] = value;
    }

    private void ClearChanges()
    {
        state &= ~State.Touched;
        changed = 0;
        changedAbove = null;
        oldValues = null;
        oldBase = 0;
    }
}
