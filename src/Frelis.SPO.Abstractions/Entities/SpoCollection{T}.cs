using System.Collections;
using System.Collections.Specialized;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The collection end of an association: the objects whose reference points to the owner (D-83).</summary>
/// <typeparam name="T">The entity class on the other end.</typeparam>
/// <remarks>
/// <para>
/// Created by generated code only, one instance per owner and association, on the first read of the property. Declare it as
/// <c>[SpoAssociation("…")] public partial SpoCollection&lt;T&gt; Items { get; }</c>.
/// </para>
/// <para>
/// The collection is the in-memory view of the references: the reference is the only stored truth. <see cref="Add"/> assigns the
/// item's reference to the owner, <see cref="Remove"/> clears it, and assigning an item's reference to another owner moves the item
/// from the one loaded collection to the other, so both ends always agree in memory. Order: the load order (by key), then additions
/// in the order they were made; there is no other ordering promise.
/// </para>
/// <para>
/// The collection of an object that was never saved is loaded and empty. Any other collection is loaded by <c>Include</c>, by
/// <c>Load</c>, by <see cref="LoadAsync"/>, or by the first read (<see cref="Count"/>, the indexer, <see cref="Contains"/>, an
/// enumeration): a lazy load, one keyed query through the owner's ObjectSpace, a sync database call. <see cref="SpoCollection.IsLoaded"/> tells
/// whether a read would hit the database. A read throws <see cref="SpoNavigationNotLoadedException"/> (SPO1033) where it cannot
/// load: the model was built with <c>UseExplicitLoading()</c>, the owner belongs to no ObjectSpace (made with <c>new</c>, or read
/// by a read-only query), or its ObjectSpace was disposed. <see cref="Add"/> and <see cref="Remove"/> work on a collection that is
/// not loaded, without loading it: they assign and clear the reference, and the load then shows the rows of the database plus
/// what was added and minus what was removed.
/// </para>
/// <para>
/// Many-to-many: when the other end is a collection too (two collections with one association name, one on each class), there
/// is no reference; the objects are joined by rows of a generated link table. <see cref="Add"/> and <see cref="Remove"/> then
/// add and remove a link: both loaded collections change at once, nothing is written before the commit, and adding and then
/// removing the same pair is no change. Whether a link exists is known only from the rows, so they load the collection first.
/// </para>
/// <para>
/// <see cref="CollectionChanged"/> is raised for every object that joins or leaves a loaded collection, whoever caused it (the
/// collection, the reference, a rollback, a committed delete), and with <see cref="NotifyCollectionChangedAction.Reset"/> when a
/// load replaces the content or the collection is unloaded. Not thread-safe, like the objects (D-106). Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoCollection<T> : SpoCollection, IList<T>, IReadOnlyList<T>, INotifyCollectionChanged
    where T : SPOLiteObject
{
    private List<T> items = [];
    // Whether the other end is a collection too (many-to-many): asked once from the owner's ObjectSpace.
    private bool? linked;
    // Objects that joined while the collection was not loaded; the load adds the ones it did not bring and that still point here.
    private List<T>? pending;

    internal SpoCollection(SPOLiteObject owner, string propertyName, string associationName, bool loaded)
        : base(owner, propertyName, associationName, loaded)
    {
    }

    /// <summary>Raised when an object joined or left the loaded collection, and with a reset when its content was replaced or dropped.</summary>
    /// <remarks>Nothing is allocated for it without a subscriber. A handler that throws passes its exception to the caller of the change, which is already made.</remarks>
    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>The number of objects.</summary>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    public int Count => Loaded().Count;

    /// <summary>Always false: objects are added and removed through the collection.</summary>
    bool ICollection<T>.IsReadOnly => false;

    /// <summary>The object at <paramref name="index"/>: load order (by key), then additions in the order they were made.</summary>
    /// <param name="index">The zero-based position.</param>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the collection.</exception>
    public T this[int index] => Loaded()[index];

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Setting a position: the collection has no order of its own. Use <see cref="Remove"/> and <see cref="Add"/>.</exception>
    T IList<T>.this[int index]
    {
        get => Loaded()[index];
        set => throw new NotSupportedException();
    }

    /// <summary>Adds <paramref name="item"/> by assigning its reference to the owner; an item that is already in the collection is not added again.</summary>
    /// <param name="item">The object to add. If its reference pointed to another owner, it moves from that owner's loaded collection to this one.</param>
    /// <remarks>Works on a collection that is not loaded, without loading it.</remarks>
    /// <exception cref="SpoObjectStateException">
    /// <paramref name="item"/> belongs to another ObjectSpace than the owner (SPO1074); the owner or the item is read-only (SPO1089);
    /// the owner's <c>Id</c> is a null or empty <see cref="string"/> (SPO1076).
    /// </exception>
    /// <exception cref="NotSupportedException">The other end is a collection (many-to-many) and the owner belongs to no ObjectSpace: only an ObjectSpace keeps links.</exception>
    public void Add(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Changeable();
        if (item.SpoOwner is { } itemSpace && Owner.SpoOwner is { } ownerSpace && !ReferenceEquals(itemSpace, ownerSpace))
            throw new SpoObjectStateException(SpoObjectStateException.OwnedByOtherObjectSpace, item.GetType().Name);
        if (LinkSpace() is { } links)
        {
            // Many-to-many: a link, not a reference. Whether the link exists is known from the rows, so the collection loads first.
            if (Has(Loaded(), item))
                return;
            links.OnLinkChanged(Owner, PropertyName, item, added: true);
            SpoItemJoined(item);
            // The collection of a new item is made for it when it was not read yet: nothing would load the link later.
            item.SpoJoinCollection(AssociationName, Owner);
            return;
        }
        // The reference setter does the rest: it links the owner, tracks the change and puts the item into this collection.
        if (!item.SpoAssignReferenceCore(AssociationName, Owner))
            throw new NotSupportedException();
        // The reference already pointed here (no change), and the item was not listed: a collection loaded before the item was created.
        SpoItemJoined(item);
    }

    /// <summary>Creates a new <typeparamref name="T"/> through the owner's ObjectSpace, adds it to the collection and returns it.</summary>
    /// <returns>The new object: made as <c>CreateObject&lt;T&gt;()</c> of the owner's ObjectSpace makes it (its <c>Id</c>, <c>AfterConstruction</c>, company defaults), then added as <see cref="Add"/> adds it.</returns>
    /// <remarks>
    /// <para>
    /// For a business method that makes a child of its object: <c>Taxes.AddNew().Rate = 20;</c>. Both ends are kept in step, for an
    /// aggregated collection too (the child is saved and deleted with the owner), and for many-to-many a link is added. On a
    /// remote client the object is created locally and goes with the next commit; in a nested ObjectSpace it belongs to that one.
    /// </para>
    /// <para>It does not load the collection. To create a child of another class, or with a given key, use the ObjectSpace's <c>CreateObject</c> and <see cref="Add"/>.</para>
    /// </remarks>
    /// <exception cref="SpoObjectStateException">The owner belongs to no ObjectSpace: it was made with <c>new</c> (SPO1193); or it is read-only (SPO1089).</exception>
    /// <exception cref="ObjectDisposedException">The owner's ObjectSpace was disposed.</exception>
    public T AddNew()
    {
        Changeable();
        if (Owner.SpoOwner is not ISpoObjectSpace space)
            throw new SpoObjectStateException(SpoObjectStateException.NoObjectSpaceToCreate, Owner.GetType().Name);
        var item = space.CreateObject<T>();
        try
        {
            Add(item);
        }
        catch
        {
            // A child that could not be linked is not left behind: it was never saved, so deleting it only untracks it.
            space.Delete(item);
            throw;
        }
        return item;
    }

    /// <summary>Removes <paramref name="item"/> by clearing its reference; from an aggregated collection, by deleting it.</summary>
    /// <param name="item">The object to remove.</param>
    /// <returns>True when the item was in the collection.</returns>
    /// <remarks>
    /// <para>
    /// Works on a collection that is not loaded, without loading it: an object is one of the collection's when its reference holds
    /// the owner's key.
    /// </para>
    /// <para>
    /// A collection declared with <c>[SpoAggregated]</c> owns its objects: removing one marks it for delete in the owner's
    /// ObjectSpace, as <c>Delete</c> does (a new object is untracked at once), and its reference stays. The next commit deletes it;
    /// <c>Rollback</c> puts it back into the collection. To move an object to another owner, assign its reference or add it to the
    /// other collection instead.
    /// </para>
    /// </remarks>
    /// <exception cref="SpoObjectStateException">
    /// The item's reference is required (not nullable), so it cannot be cleared (SPO1108): assign the item to another owner, or
    /// delete it. Or the owner or the item is read-only (SPO1089).
    /// </exception>
    public bool Remove(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Changeable();
        if (LinkSpace() is { } links)
        {
            if (!Has(Loaded(), item))
                return false;
            links.OnLinkChanged(Owner, PropertyName, item, added: false);
            SpoItemLeft(item);
            item.SpoFindCollectionCore(AssociationName)?.SpoItemLeft(Owner);
            return true;
        }
        if (IsLoaded ? IndexOf(item) < 0 : !item.SpoReferencePointsToCore(AssociationName, Owner))
            return false;
        // An aggregated child is deleted by its ObjectSpace. Its reference stays, as its row keeps it until the commit.
        if (Owner.SpoOwner is ISpoObjectOwner space && space.DeleteRemoved(Owner, PropertyName, item))
        {
            SpoItemLeft(item);
            return true;
        }
        // The reference setter does the rest: it tracks the change and takes the item out of this collection.
        if (!item.SpoAssignReferenceCore(AssociationName, null))
            throw new NotSupportedException();
        return true;
    }

    /// <summary>Removes every object, as <see cref="Remove"/> does for each.</summary>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    /// <exception cref="SpoObjectStateException">A reference is required (SPO1108), or the owner or an item is read-only (SPO1089); the items before it are removed.</exception>
    public void Clear()
    {
        Changeable();
        foreach (var item in Loaded().ToArray())
            Remove(item);
    }

    /// <summary>Loads the collection without blocking when it is not loaded; does nothing when it is.</summary>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>A task that completes when the collection is loaded.</returns>
    /// <remarks>
    /// The async form of the load a read would run; allowed also in a model built with <c>UseExplicitLoading()</c>, because it is
    /// asked for by name. To load again, use <c>Load</c> of the ObjectSpace.
    /// </remarks>
    /// <exception cref="SpoNavigationNotLoadedException">The owner belongs to no ObjectSpace, or its ObjectSpace was disposed (SPO1033).</exception>
    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        IsLoaded
            ? (Owner.SpoOwner as ISpoObjectOwner)?.CheckReadAuditAsync(cancellationToken) ?? Task.CompletedTask
            : Owner.SpoLoadNavigationAsync(PropertyName, cancellationToken);

    /// <summary>Whether <paramref name="item"/> is in the collection, by instance.</summary>
    /// <param name="item">The object to look for.</param>
    /// <returns>True when the collection holds this instance.</returns>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    public bool Contains(T item) => IndexOf(item) >= 0;

    /// <summary>The position of <paramref name="item"/>, by instance, or -1.</summary>
    /// <param name="item">The object to look for.</param>
    /// <returns>The zero-based position, or -1.</returns>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    public int IndexOf(T item)
    {
        var loaded = Loaded();
        for (var i = 0; i < loaded.Count; i++)
            if (ReferenceEquals(loaded[i], item))
                return i;
        return -1;
    }

    /// <summary>Copies the objects to <paramref name="array"/>, starting at <paramref name="arrayIndex"/>.</summary>
    /// <param name="array">The destination.</param>
    /// <param name="arrayIndex">The first position in <paramref name="array"/>.</param>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    public void CopyTo(T[] array, int arrayIndex) => Loaded().CopyTo(array, arrayIndex);

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: the collection has no order of its own. Use <see cref="Add"/>.</exception>
    void IList<T>.Insert(int index, T item) => throw new NotSupportedException();

    /// <inheritdoc/>
    void IList<T>.RemoveAt(int index) => Remove(Loaded()[index]);

    /// <summary>Enumerates the objects without allocating.</summary>
    /// <returns>The enumerator.</returns>
    /// <exception cref="SpoNavigationNotLoadedException">The collection is not loaded and cannot be loaded by reading it (SPO1033).</exception>
    public List<T>.Enumerator GetEnumerator() => Loaded().GetEnumerator();

    /// <inheritdoc/>
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    internal override void SpoSetLoaded(IEnumerable? items)
    {
        // A fresh list: an enumerator of the old content stays valid, and nobody keeps a list they could change.
        var loaded = new List<T>();
        if (items is not null)
            foreach (var item in items)
                loaded.Add((T)item);
        MergePending(loaded);
        this.items = loaded;
        IsLoaded = true;
        RaiseReset();
    }

    /// <inheritdoc/>
    internal override void SpoMarkLoaded(bool loaded)
    {
        if (loaded == IsLoaded)
            return;
        if (loaded)
            MergePending(items);
        else
            items = [];
        IsLoaded = loaded;
        RaiseReset();
    }

    /// <inheritdoc/>
    internal override void SpoItemJoined(SPOLiteObject item)
    {
        if (item is not T typed)
            return;
        if (!IsLoaded)
        {
            // Remembered for the load, which may not bring it: an object that no ObjectSpace tracks has no row to be found by.
            if (pending is null || !Has(pending, typed))
                (pending ??= []).Add(typed);
            return;
        }
        if (Has(items, typed))
            return;
        items.Add(typed);
        if (CollectionChanged is { } handler)
            handler(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, typed, items.Count - 1));
    }

    /// <inheritdoc/>
    internal override void SpoItemLeft(SPOLiteObject item)
    {
        if (item is not T typed)
            return;
        if (!IsLoaded)
        {
            if (pending is not null && At(pending, typed) is var waiting and >= 0)
                pending.RemoveAt(waiting);
            return;
        }
        var at = At(items, typed);
        if (at < 0)
            return;
        items.RemoveAt(at);
        if (CollectionChanged is { } handler)
            handler(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, typed, at));
    }

    // The objects that joined while the collection was not loaded follow the loaded ones, in the order they joined, unless the load
    // brought them already or their reference has moved on since.
    private void MergePending(List<T> loaded)
    {
        if (pending is null)
            return;
        foreach (var item in pending)
            if (!Has(loaded, item) && item.SpoReferencePointsToCore(AssociationName, Owner))
                loaded.Add(item);
        pending = null;
    }

    private void RaiseReset()
    {
        if (CollectionChanged is { } handler)
            handler(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private static bool Has(List<T> list, T item) => At(list, item) >= 0;

    private static int At(List<T> list, T item)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item))
                return i;
        return -1;
    }

    // The content for a read: a collection that is not loaded is loaded by the owner's ObjectSpace first (D-83), or the read is SPO1033.
    private List<T> Loaded()
    {
        if (Owner.SpoOwner is ISpoObjectOwner space)
            space.CheckReadAudit();
        if (!IsLoaded)
        {
            Owner.SpoLoadNavigation(PropertyName);
            if (!IsLoaded)
                throw new SpoNavigationNotLoadedException(Owner.SpoEntityName, PropertyName);
        }
        return items;
    }

    // The owner's ObjectSpace when this collection is an end of a many-to-many association, else null. An owner without an
    // ObjectSpace is asked again later: only an ObjectSpace knows the model.
    private ISpoObjectOwner? LinkSpace()
    {
        if (linked == false || Owner.SpoOwner is not ISpoObjectOwner space)
            return null;
        linked ??= space.IsLinkCollection(Owner, PropertyName);
        return linked == true ? space : null;
    }

    // A change needs an owner that takes writes; the collection does not have to be loaded.
    private void Changeable()
    {
        if (Owner.SpoIsReadOnly)
            throw new SpoObjectStateException(SpoObjectStateException.ReadOnly, Owner.GetType().Name);
    }
}
