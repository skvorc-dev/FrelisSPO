using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.Committing</c>: what the commit is about to write, and a way to leave objects out.</summary>
/// <remarks>
/// Raised in phase 1 of every commit, also when nothing is pending. Valid only while the handlers run. Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoCommittingEventArgs : EventArgs
{
    private Action<SPOLiteObject>? exclude;

    internal SpoCommittingEventArgs(IReadOnlyCollection<SPOLiteObject> pending, Action<SPOLiteObject> exclude)
    {
        Pending = pending;
        this.exclude = exclude;
    }

    /// <summary>The objects the commit will write as the event starts: new, changed, restored and marked for delete.</summary>
    /// <remarks>A snapshot: objects a handler creates or deletes join the commit but do not show here.</remarks>
    public IReadOnlyCollection<SPOLiteObject> Pending { get; }

    /// <summary>Leaves a tracked object out of this commit attempt: no hook, no event and no statement for it.</summary>
    /// <param name="obj">An object the ObjectSpace tracks.</param>
    /// <exception cref="InvalidOperationException">The event is over.</exception>
    /// <remarks>
    /// The object stays tracked with its changes, also when another object's hook changes it in a later pass, and the next commit
    /// takes it again. Keeping the rest consistent (a row that refers to an excluded new row) is the caller's job. When the
    /// exclusion leaves nothing to write, no transaction is opened and <c>Committed</c> has empty lists.
    /// </remarks>
    public void Exclude(SPOLiteObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        (exclude ?? throw new InvalidOperationException("Objects can be excluded only while the Committing event runs."))(obj);
    }

    internal void Close() => exclude = null;
}
