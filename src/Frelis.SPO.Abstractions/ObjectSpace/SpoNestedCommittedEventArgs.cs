using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.NestedCommitted</c>: what a nested ObjectSpace merged into this one.</summary>
/// <remarks>The lists hold this ObjectSpace's instances. Nothing is written to the database. Experimental (D-64, D-82).</remarks>
public sealed class SpoNestedCommittedEventArgs : EventArgs
{
    internal SpoNestedCommittedEventArgs(
        ISpoObjectSpace child, SpoCommitResult result, IReadOnlyList<SPOLiteObject> inserted, IReadOnlyList<SPOLiteObject> updated, IReadOnlyList<SPOLiteObject> deleted)
    {
        Child = child;
        Result = result;
        Inserted = inserted;
        Updated = updated;
        Deleted = deleted;
    }

    /// <summary>The nested ObjectSpace that committed.</summary>
    public ISpoObjectSpace Child { get; }

    /// <summary>The full result of the child's commit: the same instance <c>CommitChanges</c> of the child returned, with <see cref="SpoCommitResult.IsNestedCommit"/> set (card P1.F5b.7).</summary>
    public SpoCommitResult Result { get; }

    /// <summary>The new objects of this ObjectSpace, one per new object of the child.</summary>
    public IReadOnlyList<SPOLiteObject> Inserted { get; }

    /// <summary>The objects of this ObjectSpace the child's changes and restores went into.</summary>
    public IReadOnlyList<SPOLiteObject> Updated { get; }

    /// <summary>
    /// The objects of this ObjectSpace the child's deletes went into: marked for delete, or untracked when they were new here. An object
    /// that was gone already is not listed.
    /// </summary>
    public IReadOnlyList<SPOLiteObject> Deleted { get; }
}
