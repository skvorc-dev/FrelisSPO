using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>What a deleting hook (<c>OnDeleting</c>) knows about the delete, and how it rejects it.</summary>
/// <remarks>
/// <para>
/// One context is reused for every object of a pass, so do not keep it beyond the hook call that received it. Only the framework creates
/// it. Rejection codes and messages are the application's own strings; FrankenSPO neither interprets nor translates them.
/// </para>
/// <para>
/// A commit runs <c>OnDeleting</c> once per attempt for every saved object that is pending delete, in the passes of the saving
/// hooks and before its transaction starts (D-123). <see cref="Reject(string, string)"/> does not stop the pass: every hook of it runs, then the
/// commit fails with all rejections (SPO1081), writes nothing and leaves the delete pending.
/// </para>
/// <para>Experimental (D-64).</para>
/// </remarks>
public sealed class SpoDeletingContext
{
    private readonly List<SpoHookRejection> rejections = [];
    private SPOLiteObject? entity;

    internal SpoDeletingContext(ISpoObjectSpace space, ISpoExecutionContext executionContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(executionContext);
        Space = space;
        ExecutionContext = executionContext;
        CancellationToken = cancellationToken;
    }

    /// <summary>The ObjectSpace that deletes the object; a hook may load or change objects through it.</summary>
    /// <remarks>
    /// The hook may read (<c>GetObjectByKey</c>, queries, <c>Load</c>) and change (<c>CreateObject</c>, <c>Delete</c>);
    /// <c>CommitChanges</c> and <c>Dispose</c> fail with SPO1085 (D-123).
    /// </remarks>
    public ISpoObjectSpace Space { get; }

    /// <summary>The execution context of the ObjectSpace (user, tenant, company).</summary>
    public ISpoExecutionContext ExecutionContext { get; }

    /// <summary>The cancellation token of the commit.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Whether the commit of a nested ObjectSpace runs the hook: it only merges into the parent, and the root runs the hook again.</summary>
    /// <remarks>A hook that creates objects checks for them first, or does nothing while this is true. Experimental (D-64, D-82).</remarks>
    public bool IsNestedCommit => Space.IsNested;

    /// <summary>Whether the commit runs in a non-persistent ObjectSpace: nothing is written, numbered or sent to a server, and the hook runs for a preview.</summary>
    /// <remarks>A hook that calls a service or creates records of its own checks this first. Experimental (D-64, D-112).</remarks>
    public bool IsInMemoryCommit => Space.IsNonPersistent;

    /// <summary>Whether the delete only marks the row as deleted (soft delete) instead of removing it.</summary>
    public bool IsSoftDelete { get; private set; }

    /// <summary>Whether the delete is a purge: the row of a class that keeps soft delete is removed for real (<c>Purge</c>).</summary>
    /// <remarks>True only for an object the application purged; <see cref="IsSoftDelete"/> is false then. Experimental (D-64).</remarks>
    public bool IsPurge { get; private set; }

    /// <summary>Rejects the delete of the object; the commit writes nothing and reports every rejection of the pass at once.</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes its text by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> or <paramref name="message"/> is null, empty or white space.</exception>
    public void Reject(string code, string message) => Reject(code, message, null);

    /// <summary>Rejects the delete of the object because of one of its properties, so a form can show the rejection at the field.</summary>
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
        // A framework bug, never an application error: the commit always points the context at an object before calling a hook.
        var target = entity ?? throw new InvalidOperationException("The deleting context does not describe an object yet.");
        if (propertyName is not null && target.SpoSlotOf(propertyName) < 0)
            throw new ArgumentException(AbstractionsMessages.PropertyNotPersistent(target.GetType().Name, propertyName), nameof(propertyName));
        rejections.Add(new SpoHookRejection(target, code, message, propertyName));
    }

    /// <summary>The rejections collected since the context was created or last cleared.</summary>
    internal IReadOnlyList<SpoHookRejection> Rejections => rejections;

    /// <summary>Points the context at the next object of the pass; rejections are kept.</summary>
    internal void Reset(SPOLiteObject target, bool isSoftDelete, bool isPurge = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        entity = target;
        IsSoftDelete = isSoftDelete;
        IsPurge = isPurge;
    }

    /// <summary>Forgets the collected rejections, for a new save attempt.</summary>
    internal void ClearRejections() => rejections.Clear();
}
