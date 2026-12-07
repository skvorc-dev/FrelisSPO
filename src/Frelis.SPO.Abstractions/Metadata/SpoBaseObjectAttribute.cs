namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Renames the system columns of one entity; a column left out keeps the model's name or the naming convention (D-52).</summary>
/// <remarks>
/// Soft delete and versioning are switched with <see cref="SpoSoftDeleteAttribute"/> and <see cref="SpoVersioningAttribute"/>.
/// The values are read at compile time, never by reflection at runtime. On an SPOLiteObject&lt;TKey&gt; only <see cref="IdColumn"/>
/// is valid; any other column is SPO0041. Column names are checked as identifiers when the model is activated (SPO1003) and take part in the collision check (SPO1016).
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoBaseObjectAttribute : Attribute
{
    /// <summary>The column of <c>Id</c> for this entity, instead of the model or convention name.</summary>
    public string? IdColumn { get; set; }

    /// <summary>The column of <c>CreatedAt</c> for this entity, instead of the model or convention name.</summary>
    public string? CreatedAtColumn { get; set; }

    /// <summary>The column of <c>ModifiedAt</c> for this entity, instead of the model or convention name.</summary>
    public string? ModifiedAtColumn { get; set; }

    /// <summary>The column of <c>IsDeleted</c> for this entity, instead of the model or convention name.</summary>
    public string? IsDeletedColumn { get; set; }

    /// <summary>The column of <c>DeletedAt</c> for this entity, instead of the model or convention name.</summary>
    public string? DeletedAtColumn { get; set; }

    /// <summary>The column of <c>Version</c> for this entity, instead of the model or convention name.</summary>
    public string? VersionColumn { get; set; }
}
