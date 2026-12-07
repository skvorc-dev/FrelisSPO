using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.ObjectSaving</c>: one object the commit will insert or update, with the data its <c>OnSaving</c> hook gets.</summary>
/// <remarks>
/// Raised in the saving passes, right after the object's own <c>OnSaving</c>, once per pass in which the object was due. One
/// instance is reused for every object of a commit: do not keep it beyond the handler call. Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoObjectSavingEventArgs : EventArgs
{
    private SPOLiteObject? entity;
    private SpoSavingContext? context;

    internal SpoObjectSavingEventArgs()
    {
    }

    /// <summary>The object that is about to be saved.</summary>
    public SPOLiteObject Object => entity ?? throw NotSet();

    /// <summary>The context the object's <c>OnSaving</c> hook received: the ObjectSpace, the changed properties, the original values, the token.</summary>
    public SpoSavingContext Context => context ?? throw NotSet();

    /// <summary>Whether the commit inserts the object.</summary>
    public bool IsNew => Context.IsNew;

    /// <summary>Rejects the save of the object; the commit writes nothing and reports every rejection of the pass at once (SPO1081).</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    public void Reject(string code, string message) => Context.Reject(code, message);

    /// <summary>Rejects the save of the object because of one of its properties, so a form can show the rejection at the field.</summary>
    /// <param name="code">The application's code for the rejection: the stable key an application localizes by.</param>
    /// <param name="message">The application's message for the rejection.</param>
    /// <param name="propertyName">The persistent property the rejection is about; null for the whole object.</param>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    public void Reject(string code, string message, string? propertyName) => Context.Reject(code, message, propertyName);

    internal void Reset(SPOLiteObject target, SpoSavingContext save)
    {
        entity = target;
        context = save;
    }

    // A framework bug, never an application error: the commit always points the arguments at an object before raising the event.
    private static InvalidOperationException NotSet() => new("The event arguments do not describe an object yet.");
}
