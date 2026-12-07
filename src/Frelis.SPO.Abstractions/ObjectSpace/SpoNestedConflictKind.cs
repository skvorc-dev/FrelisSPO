namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Why a nested ObjectSpace could not commit one of its objects into its parent (D-82, card P1.F5b.2b).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoNestedConflictKind
{
    /// <summary>The parent, or another child's commit, changed the same property after the child copied it.</summary>
    Changed = 1,

    /// <summary>The child deletes an object that the parent, or another child's commit, changed after the child copied it.</summary>
    ChangedBeforeDelete = 2,

    /// <summary>The child changes or restores an object that the parent, or another child's commit, deleted or marked for delete.</summary>
    Deleted = 3,

    /// <summary>The child's new object has an <c>Id</c> that the parent already holds.</summary>
    KeyInUse = 4,

    /// <summary>A reference points to an object whose application-assigned key is still empty.</summary>
    ReferenceKeyEmpty = 5,

    /// <summary>A reference points to an object that the parent deleted or marked for delete.</summary>
    ReferenceDeleted = 6,

    /// <summary>A reference points to an object that the parent does not know and that this commit does not bring to it.</summary>
    ReferenceUnknown = 7,
}
