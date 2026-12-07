namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a commit did to one object, as a server-changes entry tells it (D-80).</summary>
public enum SpoServerChangeOperation
{
    /// <summary>The object was inserted.</summary>
    Inserted,

    /// <summary>The object's row was updated.</summary>
    Updated,

    /// <summary>The object was deleted: soft-deleted, or removed when its class keeps no soft delete.</summary>
    Deleted,

    /// <summary>A soft-deleted object was made live again.</summary>
    Restored,

    /// <summary>The row of a soft-delete class was removed for good.</summary>
    Purged,
}
