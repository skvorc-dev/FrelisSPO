using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.Committed</c>: the objects the commit wrote.</summary>
/// <remarks>
/// Raised at the end of a successful commit, behind the hooks and events of the single objects. The lists are empty when nothing
/// was written (nothing pending, or everything excluded). Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoCommittedEventArgs : EventArgs
{
    internal SpoCommittedEventArgs(SpoCommitResult result, IReadOnlyList<SPOLiteObject> inserted, IReadOnlyList<SPOLiteObject> updated, IReadOnlyList<SPOLiteObject> deleted)
    {
        Result = result;
        Inserted = inserted;
        Updated = updated;
        Deleted = deleted;
    }

    /// <summary>The full result of the commit: the same instance <c>CommitChanges</c> returned (D-80).</summary>
    public SpoCommitResult Result { get; }

    /// <summary>The objects the commit inserted.</summary>
    public IReadOnlyList<SPOLiteObject> Inserted { get; }

    /// <summary>The objects the commit updated, the restored ones included.</summary>
    public IReadOnlyList<SPOLiteObject> Updated { get; }

    /// <summary>The objects the commit deleted: soft-deleted, removed or purged. They no longer belong to the ObjectSpace.</summary>
    public IReadOnlyList<SPOLiteObject> Deleted { get; }
}
