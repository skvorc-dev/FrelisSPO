namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>What a save did to one entity.</summary>
public enum SpoChangeOperation
{
    /// <summary>The entity was inserted.</summary>
    Added,

    /// <summary>The entity's changed columns were updated.</summary>
    Updated,

    /// <summary>The entity was deleted: soft-deleted when its class keeps soft delete, otherwise its row was removed.</summary>
    Deleted,

    /// <summary>A soft-deleted entity was made live again (<c>Restore</c>).</summary>
    Restored,

    /// <summary>The row of an entity whose class keeps soft delete was removed for real (<c>Purge</c>).</summary>
    Purged,
}
