using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.NestedCommitting</c>: what a nested ObjectSpace is about to merge into this one.</summary>
/// <remarks>The lists hold the child's objects; the parent's instances are in <c>NestedCommitted</c>. Experimental (D-64, D-82).</remarks>
public sealed class SpoNestedCommittingEventArgs : EventArgs
{
    internal SpoNestedCommittingEventArgs(
        ISpoObjectSpace child, IReadOnlyList<SPOLiteObject> inserted, IReadOnlyList<SPOLiteObject> updated, IReadOnlyList<SPOLiteObject> deleted)
    {
        Child = child;
        Inserted = inserted;
        Updated = updated;
        Deleted = deleted;
    }

    /// <summary>The nested ObjectSpace that commits.</summary>
    public ISpoObjectSpace Child { get; }

    /// <summary>The child's new objects.</summary>
    public IReadOnlyList<SPOLiteObject> Inserted { get; }

    /// <summary>The child's changed objects, the restored ones included.</summary>
    public IReadOnlyList<SPOLiteObject> Updated { get; }

    /// <summary>The child's objects marked for delete, the purged ones included.</summary>
    public IReadOnlyList<SPOLiteObject> Deleted { get; }
}
