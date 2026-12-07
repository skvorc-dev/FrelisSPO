namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The columns that <see cref="SPOBaseObject"/> adds to an entity's table (D-43, D-52).</summary>
/// <remarks>Use it with <see cref="SpoBaseObjectOptions.Column"/> to store one of them under another name.</remarks>
public enum SpoBaseColumn
{
    /// <summary>The primary key.</summary>
    Id,

    /// <summary>When the object was created.</summary>
    CreatedAt,

    /// <summary>When the object was last modified.</summary>
    ModifiedAt,

    /// <summary>The soft-delete flag.</summary>
    IsDeleted,

    /// <summary>When the object was soft-deleted.</summary>
    DeletedAt,

    /// <summary>The row version used for the concurrency check.</summary>
    Version,

    /// <summary>The user who created the object (text, at most 250 characters), or null.</summary>
    CreatedBy,

    /// <summary>The user who last modified the object (text, at most 250 characters), or null.</summary>
    ModifiedBy,

    /// <summary>The user who soft-deleted the object (text, at most 250 characters), or null. Exists only with soft delete.</summary>
    DeletedBy,

    /// <summary>The <see cref="System.Guid"/> key of the user who created the object, or null. Exists only with built-in security (card P1.F14.2).</summary>
    CreatedById,

    /// <summary>The <see cref="System.Guid"/> key of the user who last modified the object, or null. Exists only with built-in security.</summary>
    ModifiedById,

    /// <summary>The <see cref="System.Guid"/> key of the user who soft-deleted the object, or null. Exists only with built-in security and soft delete.</summary>
    DeletedById,
}
