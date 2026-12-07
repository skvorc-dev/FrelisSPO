namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What the next commit of an ObjectSpace will do with one tracked object (card P1.F5b.8; experimental, D-64).</summary>
public enum SpoPendingIntent
{
    /// <summary>The next commit does nothing with the object: it is unchanged, or a running transaction block has already written its delete.</summary>
    None = 0,

    /// <summary>A new object is inserted.</summary>
    Insert = 1,

    /// <summary>The changed values of a saved object are written.</summary>
    Update = 2,

    /// <summary>A saved object is deleted: soft-deleted when its class keeps soft delete, otherwise its row is removed.</summary>
    Delete = 3,

    /// <summary>A soft-deleted object is made live again (<c>Restore</c>); changes made to it are written with it.</summary>
    Restore = 4,

    /// <summary>The row of an object whose class keeps soft delete is removed for real (<c>Purge</c>, or the cascade of one).</summary>
    Purge = 5,
}
