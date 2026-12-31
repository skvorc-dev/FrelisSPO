using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>What a saving hook (<c>OnSaving</c>, <c>OnSavingServer</c>) knows about the object being saved, and how it rejects the save.</summary>
/// <remarks>
/// <para>
/// One context is reused for every object of a saving pass, so do not keep it, or a <see cref="ChangedProperties"/> enumerator, beyond the
/// hook call that received it. Only the framework creates it. Rejection codes and messages are the application's own strings; FrankenSPO
/// neither interprets nor translates them.
/// </para>
/// <para>
/// A commit runs the saving hooks in passes, before its transaction starts. The first pass covers every object the commit will insert
/// or update. A further pass covers the objects that joined them, and runs a hook again when another object's hook changed its object
/// after it ran, so a rule is always checked against the values the other hooks left; what a hook changes on its own object asks for no
/// further run. After 10 passes with a hook still due the commit fails (SPO1080). <see cref="Reject(string, string)"/> does not stop the pass: every
/// hook of it runs, then the commit fails with all rejections (SPO1081) and writes nothing.
/// </para>
/// <para>
/// <c>OnSavingServer</c> gets the same context once per object, inside the transaction, after the passes. An object pending delete
/// gets no saving hook: its hook is <c>OnDeleting</c> (D-123).
/// </para>
/// <para>Experimental (D-64).</para>
/// </remarks>
public sealed class SpoSavingContext
{
    private readonly List<SpoHookRejection> rejections = [];
    private SPOLiteObject? entity;
    private SpoChangeSnapshot? earlier;
    private IReadOnlyList<PropertyMetadata> properties = [];
    private int[] slots = [];

    internal SpoSavingContext(ISpoObjectSpace space, ISpoExecutionContext executionContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(executionContext);
        Space = space;
        ExecutionContext = executionContext;
        CancellationToken = cancellationToken;
    }

    /// <summary>The ObjectSpace that saves the object; a hook may load or change objects through it.</summary>
    /// <remarks>
    /// <c>OnSaving</c> may read (<c>GetObjectByKey</c>, queries, <c>Load</c>) and change (<c>CreateObject</c>, <c>Delete</c>);
    /// <c>OnSavingServer</c> may only read. <c>CommitChanges</c> and <c>Dispose</c>, and any other call the running hook may not make,
    /// fail with SPO1085 (D-123).
    /// </remarks>
    public ISpoObjectSpace Space { get; }

    /// <summary>The execution context of the ObjectSpace (user, tenant, company).</summary>
    public ISpoExecutionContext ExecutionContext { get; }

    /// <summary>The cancellation token of the commit.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Whether the object is new: it has never been written.</summary>
    public bool IsNew { get; private set; }

    /// <summary>Whether the commit of a nested ObjectSpace runs the hook: it only merges into the parent, and the root runs the hook again.</summary>
    /// <remarks>A hook that creates objects checks for them first, or does nothing while this is true. Experimental (D-64, D-82).</remarks>
    public bool IsNestedCommit => Space.IsNested;

    /// <summary>Whether the commit runs in a non-persistent ObjectSpace: nothing is written, numbered or sent to a server, and the hook runs for a preview.</summary>
    /// <remarks>A hook that calls a service or creates records of its own checks this first. Experimental (D-64, D-112).</remarks>
    public bool IsInMemoryCommit => Space.IsNonPersistent;

    /// <summary>Whether any persistent property changed since the object was loaded or last committed.</summary>
    public bool HasChanges => Entity.SpoHasChanges;

    /// <summary>The names of the persistent properties that changed since the object was loaded or last committed, in field order.</summary>
    /// <remarks>Read from the change bits; enumerating allocates nothing.</remarks>
    public SpoChangedPropertyEnumerator ChangedProperties => new(Entity, properties, slots);

    /// <summary>The value a persistent property had when the object was loaded or last committed.</summary>
    /// <typeparam name="T">The property type.</typeparam>
    /// <param name="propertyName">The persistent property, usually <c>nameof(Property)</c>.</param>
    /// <returns>The value before the first change; the current value when the property did not change. For a new object, the value before its first change.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <exception cref="InvalidCastException"><typeparamref name="T"/> does not match the property type.</exception>
    /// <exception cref="SpoFieldNotGrantedException">The property was loaded without its value because a field access does not grant its read (SPO1169): its original value is unknown, also after the code set it, so a rule on it fails closed.</exception>
    /// <exception cref="SpoObjectStateException">The property is delayed and was written without being read, so the value of load is unknown (SPO1450).</exception>
    public T Original<T>(string propertyName)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        var current = Entity;
        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            if (!string.Equals(property.ClrName, propertyName, StringComparison.Ordinal))
                continue;
            // A value of load that was never read (field access, card P1.F10.9) is unknown, also after the code set the property: a rule
            // on it must fail, never see a default (a check like "may not change away from X" would pass on it).
            if (slots[i] >= 0 && current.SpoIsNotGranted(slots[i], original: true))
                throw new SpoFieldNotGrantedException(current.SpoEntityName, propertyName);
            // The same for a delayed value that was written without being read (card P1.F5e.1): the value of load was never loaded.
            if (slots[i] >= 0 && current.SpoIsChanged(slots[i]) && current.SpoIsDelayedUnloaded(slots[i], original: true))
                throw SpoObjectStateException.ForOriginalNotLoaded(current.SpoEntityName, propertyName);
            // Inside a transaction block that wrote the object, the value from before the block is the original one (D-86).
            var value = slots[i] >= 0 && earlier is not null && earlier.IsChanged(slots[i])
                ? earlier.OldValue(slots[i])
                : slots[i] >= 0 && current.SpoIsChanged(slots[i])
                ? current.SpoOldValue(slots[i])
                : property.GetValue is { } get
                    ? get(current)
                    // A framework bug, never an application error, so the message is not localised.
                    : throw new InvalidOperationException($"Property '{propertyName}' has no getter in the metadata of '{current.GetType().Name}'.");
            // default! is the property's own default (null for a reference type), the value a null stands for.
            return value is null ? default! : (T)value;
        }
        throw new ArgumentException(AbstractionsMessages.PropertyNotPersistent(current.GetType().Name, propertyName), nameof(propertyName));
    }

    /// <summary>Rejects the save of the object; the commit writes nothing and reports every rejection of the pass at once.</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes its text by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> or <paramref name="message"/> is null, empty or white space.</exception>
    public void Reject(string code, string message) => Reject(code, message, null);

    /// <summary>Rejects the save of the object because of one of its properties, so a form can show the rejection at the field.</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes its text by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    /// <param name="propertyName">The persistent property the rejection is about, usually <c>nameof(Property)</c>; null for the whole object.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="code"/> or <paramref name="message"/> is null, empty or white space, or <paramref name="propertyName"/> is not
    /// a persistent property of the object (a programming error, not a business rejection).
    /// </exception>
    /// <remarks>The commit reports this and any other collected rejections as <c>SpoCommitRejectedException</c> (SPO1081).</remarks>
    public void Reject(string code, string message, string? propertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var target = Entity;
        if (propertyName is not null && target.SpoSlotOf(propertyName) < 0)
            throw new ArgumentException(AbstractionsMessages.PropertyNotPersistent(target.GetType().Name, propertyName), nameof(propertyName));
        rejections.Add(new SpoHookRejection(target, code, message, propertyName));
    }

    /// <summary>The rejections collected since the context was created or last cleared.</summary>
    internal IReadOnlyList<SpoHookRejection> Rejections => rejections;

    /// <summary>Points the context at the next object of the pass; rejections are kept.</summary>
    /// <param name="target">The object.</param>
    /// <param name="isNew">Whether the object was never written.</param>
    /// <param name="persistentProperties">The persistent properties of the object's class.</param>
    /// <param name="propertySlots">The slot of each property, or -1 for a property without one.</param>
    /// <param name="changedBefore">What had changed when a transaction block last wrote the object and has not committed yet; null outside a block.</param>
    internal void Reset(SPOLiteObject target, bool isNew, IReadOnlyList<PropertyMetadata> persistentProperties, int[] propertySlots, SpoChangeSnapshot? changedBefore = null)
    {
        earlier = changedBefore;
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(persistentProperties);
        ArgumentNullException.ThrowIfNull(propertySlots);
        if (persistentProperties.Count != propertySlots.Length)
            throw new ArgumentException("Every property needs one slot.", nameof(propertySlots));
        entity = target;
        IsNew = isNew;
        properties = persistentProperties;
        slots = propertySlots;
    }

    /// <summary>Forgets the collected rejections, for a new save attempt.</summary>
    internal void ClearRejections() => rejections.Clear();

    // A framework bug, never an application error: the commit always points the context at an object before calling a hook.
    private SPOLiteObject Entity => entity ?? throw new InvalidOperationException("The saving context does not describe an object yet.");
}
