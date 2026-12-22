namespace Frelis.SPO.Abstractions.Entities;

/// <summary>What an object tells the ObjectSpace it belongs to from its setters (D-106, D-110).</summary>
/// <remarks>Internal: only Core implements it.</remarks>
internal interface ISpoObjectOwner
{
    /// <summary>Pays a failed Block-mode read audit before a navigation value can be returned.</summary>
    void CheckReadAudit() { }

    /// <summary>Asynchronous form of the same check, including a collection that was already loaded.</summary>
    Task CheckReadAuditAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called by the <c>Id</c> setter of a real change, before the value is stored: the owner re-keys its identity map at once, or throws
    /// to refuse the value (for example a duplicate key), and then nothing is stored.
    /// </summary>
    /// <param name="entity">The object whose <c>Id</c> changes; it still holds the old value.</param>
    /// <param name="newId">The new <c>Id</c>.</param>
    void OnIdChanging(SPOLiteObject entity, object? newId);

    /// <summary>
    /// Called by a setter after a real change of a persistent property of a tracked object, behind the object's own <c>OnChanged</c>
    /// and <c>PropertyChanged</c> (never while loading, never for a system write). Returns whether the owner wants the values:
    /// only then are they boxed and passed to <see cref="OnObjectChanged(SPOLiteObject, string, object?, object?)"/> (D-79).
    /// </summary>
    /// <param name="entity">The object that changed.</param>
    /// <param name="propertyName">The property that changed.</param>
    /// <returns>True when someone listens for the old and the new value.</returns>
    bool OnObjectChanged(SPOLiteObject entity, string propertyName) => false;

    /// <summary>The second step of the change notification: the values, for the owner's <c>ObjectChanged</c> event.</summary>
    /// <param name="entity">The object that changed.</param>
    /// <param name="propertyName">The property that changed.</param>
    /// <param name="oldValue">The value before the change.</param>
    /// <param name="newValue">The value now.</param>
    void OnObjectChanged(SPOLiteObject entity, string propertyName, object? oldValue, object? newValue)
    {
    }

    /// <summary>
    /// Called when a stored object gets its first change bit since it was loaded or committed (card P1.F6.A13), before the bit is set and
    /// before any notification. The owner remembers the object as a candidate of the next commit, so a commit visits what changed and
    /// not every tracked object. Later changes of the same object do not call it again.
    /// </summary>
    /// <param name="entity">The object that is about to be changed.</param>
    void OnFirstChange(SPOLiteObject entity)
    {
    }

    /// <summary>
    /// Called after the key a reference of a tracked object stores changed for real (D-83), before the change notifications. The owner
    /// remembers the object: until the next commit its row no longer says which object it refers to, so a keyed load asks the object.
    /// </summary>
    /// <param name="entity">The object whose reference changed.</param>
    void OnReferenceChanged(SPOLiteObject entity)
    {
    }

    /// <summary>Returns true when the owner deferred a reference setter's inverse collection changes.</summary>
    bool DeferReferenceCollectionMove(SPOLiteObject item, SPOLiteObject? oldTarget, SPOLiteObject? newTarget, string associationName) => false;

    /// <summary>
    /// Called when <paramref name="item"/> is removed from the collection <paramref name="propertyName"/> of <paramref name="owner"/>.
    /// When the collection is aggregated, the owner of the objects deletes the item, as its delete call would, and returns true:
    /// an owned object has no life without its owner (D-83). Otherwise it returns false and the collection clears the reference.
    /// </summary>
    /// <param name="owner">The object whose collection it is.</param>
    /// <param name="propertyName">The collection property.</param>
    /// <param name="item">The removed object.</param>
    /// <returns>True when the item was deleted.</returns>
    bool DeleteRemoved(SPOLiteObject owner, string propertyName, SPOLiteObject item) => false;

    /// <summary>
    /// Whether the collection <paramref name="propertyName"/> of <paramref name="owner"/> is one end of a many-to-many association
    /// (its other end is a collection too), so its items are joined to the owner by link rows and not by a reference (D-83).
    /// </summary>
    /// <param name="owner">The object whose collection it is.</param>
    /// <param name="propertyName">The collection property.</param>
    /// <returns>True for an end of a many-to-many association.</returns>
    bool IsLinkCollection(SPOLiteObject owner, string propertyName) => false;

    /// <summary>
    /// Called when <paramref name="item"/> was added to or removed from the many-to-many collection <paramref name="propertyName"/>
    /// of <paramref name="owner"/>: the owner of the objects keeps the change and writes the link row with its next commit.
    /// </summary>
    /// <param name="owner">The object whose collection it is.</param>
    /// <param name="propertyName">The collection property.</param>
    /// <param name="item">The object that joined or left.</param>
    /// <param name="added">True for an added link, false for a removed one.</param>
    void OnLinkChanged(SPOLiteObject owner, string propertyName, SPOLiteObject item, bool added)
    {
    }

    /// <summary>
    /// Loads the unloaded reference or collection <paramref name="propertyName"/> of <paramref name="entity"/> because it was read
    /// (a lazy load, D-83): a sync database call. The owner refuses it with <see cref="Exceptions.SpoNavigationNotLoadedException"/>
    /// when the model loads explicitly only, or when the owner can load nothing any more.
    /// </summary>
    /// <param name="entity">The object whose property was read.</param>
    /// <param name="propertyName">The reference or collection property.</param>
    void LoadNavigation(SPOLiteObject entity, string propertyName) =>
        throw new Exceptions.SpoNavigationNotLoadedException(entity.SpoEntityName, propertyName);

    /// <summary>Loads the reference or collection <paramref name="propertyName"/> of <paramref name="entity"/> without blocking; asked for by name, so also allowed when the model loads explicitly only.</summary>
    /// <param name="entity">The object whose property is loaded.</param>
    /// <param name="propertyName">The reference or collection property.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>A task that completes when the property is loaded.</returns>
    Task LoadNavigationAsync(SPOLiteObject entity, string propertyName, CancellationToken cancellationToken) =>
        Task.FromException(new Exceptions.SpoNavigationNotLoadedException(entity.SpoEntityName, propertyName));

    /// <summary>
    /// Loads the delayed value of the slot <paramref name="slot"/> of <paramref name="entity"/> because its property was read (card P1.F5e.1): one keyed
    /// statement, a sync database call. The owner refuses it with <see cref="Exceptions.SpoNavigationNotLoadedException"/> when the model loads explicitly only.
    /// </summary>
    /// <param name="entity">The object whose property was read.</param>
    /// <param name="slot">The property's slot.</param>
    /// <param name="propertyName">The delayed property.</param>
    void LoadDelayed(SPOLiteObject entity, int slot, string propertyName) =>
        throw Exceptions.SpoNavigationNotLoadedException.ForDelayed(entity.SpoEntityName, propertyName);

    /// <summary>
    /// Whether the owner runs the setter hook <paramref name="hook"/> (<c>OnChanging</c> or <c>OnChanged</c>) of <paramref name="entity"/>: a
    /// remote client runs those of its side only (D-78). A local owner runs every hook.
    /// </summary>
    /// <param name="entity">The object that changes.</param>
    /// <param name="hook">The hook's bit.</param>
    /// <returns>True when the hook runs here.</returns>
    bool RunsHook(SPOLiteObject entity, Metadata.SpoHookMask hook) => true;

    /// <summary>Generates a new UUIDv7 key from the model's clock for an object that is about to be linked.</summary>
    /// <param name="entity">The entity receiving the key.</param>
    /// <returns>A new UUIDv7.</returns>
    Guid NewGuidKey(SPOLiteObject entity);
}
