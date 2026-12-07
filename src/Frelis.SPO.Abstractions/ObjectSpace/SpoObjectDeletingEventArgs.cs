using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.ObjectDeleting</c>: one stored object the commit will delete, with the data its <c>OnDeleting</c> hook gets.</summary>
/// <remarks>
/// Raised in the saving passes, right after the object's own <c>OnDeleting</c>, once per commit attempt. One instance is reused
/// for every object of a commit: do not keep it beyond the handler call. Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoObjectDeletingEventArgs : EventArgs
{
    private SPOLiteObject? entity;
    private SpoDeletingContext? context;

    internal SpoObjectDeletingEventArgs()
    {
    }

    /// <summary>The object that is about to be deleted.</summary>
    public SPOLiteObject Object => entity ?? throw NotSet();

    /// <summary>The context the object's <c>OnDeleting</c> hook received.</summary>
    public SpoDeletingContext Context => context ?? throw NotSet();

    /// <summary>Whether the delete only marks the row as deleted.</summary>
    public bool IsSoftDelete => Context.IsSoftDelete;

    /// <summary>Whether the delete is a purge: the row of a class with soft delete is removed for real.</summary>
    public bool IsPurge => Context.IsPurge;

    /// <summary>Rejects the delete of the object; the commit writes nothing and reports every rejection of the pass at once (SPO1081).</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    public void Reject(string code, string message) => Context.Reject(code, message);

    /// <summary>Rejects the delete of the object because of one of its properties, so a form can show the rejection at the field.</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    /// <param name="propertyName">The persistent property the rejection is about; null for the whole object.</param>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    public void Reject(string code, string message, string? propertyName) => Context.Reject(code, message, propertyName);

    internal void Reset(SPOLiteObject target, SpoDeletingContext delete)
    {
        entity = target;
        context = delete;
    }

    // A framework bug, never an application error: the commit always points the arguments at an object before raising the event.
    private static InvalidOperationException NotSet() => new("The event arguments do not describe an object yet.");
}
