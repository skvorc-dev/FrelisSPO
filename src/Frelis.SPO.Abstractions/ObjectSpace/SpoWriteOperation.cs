namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a commit does to one object, as the write gate sees it (D-88, card P1.F10.8; experimental, D-64).</summary>
public enum SpoWriteOperation
{
    /// <summary>A new object is inserted.</summary>
    Insert = 0,

    /// <summary>The changed columns of a saved object are updated.</summary>
    Update = 1,

    /// <summary>A saved object is deleted: soft-deleted when its class keeps soft delete, otherwise its row is removed.</summary>
    Delete = 2,

    /// <summary>A soft-deleted object is made live again (<c>Restore</c>).</summary>
    Restore = 3,

    /// <summary>The row of an object whose class keeps soft delete is removed for real (<c>Purge</c>).</summary>
    Purge = 4,

    /// <summary>
    /// Not a change: a read of a class the execution context holds no read grant for at all (D-178 (1), card P1.F14.6). It appears only as the
    /// <see cref="Exceptions.SpoAccessDeniedException.Operation"/> of a denied read, never in a write gate's change entry.
    /// </summary>
    Read = 5,
}
