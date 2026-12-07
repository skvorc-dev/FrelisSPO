namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>How the set of objects of an ObjectSpace changed, as <c>ISpoObjectSpace.ObjectsChanged</c> reports it.</summary>
/// <remarks>Experimental (D-64, D-79).</remarks>
public enum SpoObjectsChangeKind
{
    /// <summary>New objects joined the ObjectSpace (<c>CreateObject</c>).</summary>
    Created = 1,

    /// <summary>Stored objects were marked for delete (<c>Delete</c>, <c>Purge</c>); they are still tracked.</summary>
    DeleteMarked = 2,

    /// <summary>A delete mark was cleared without a commit (<c>Rollback</c>, <c>Refresh</c>, <c>ReloadObject</c>, <c>Restore</c> of a purge-marked object).</summary>
    Undeleted = 3,

    /// <summary>
    /// Objects left the ObjectSpace: a new object that was deleted or rolled back, an object whose delete was committed, an object
    /// whose row was found missing on reload or refresh.
    /// </summary>
    Removed = 4,
}
