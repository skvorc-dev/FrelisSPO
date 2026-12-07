namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The soft delete and versioning switches and column names one entity sets itself; null means the model's setting applies (D-52).</summary>
/// <param name="SoftDelete">Soft delete, or null to inherit the model.</param>
/// <param name="Versioning">Versioning, or null to inherit the model.</param>
/// <param name="IdColumn">The column of <c>Id</c>, or null to inherit the model or the convention.</param>
/// <param name="CreatedAtColumn">The column of <c>CreatedAt</c>, or null to inherit the model or the convention.</param>
/// <param name="ModifiedAtColumn">The column of <c>ModifiedAt</c>, or null to inherit the model or the convention.</param>
/// <param name="IsDeletedColumn">The column of <c>IsDeleted</c>, or null to inherit the model or the convention.</param>
/// <param name="DeletedAtColumn">The column of <c>DeletedAt</c>, or null to inherit the model or the convention.</param>
/// <param name="VersionColumn">The column of <c>Version</c>, or null to inherit the model or the convention.</param>
public readonly record struct SpoBaseObjectSettings(
    bool? SoftDelete,
    bool? Versioning,
    string? IdColumn = null,
    string? CreatedAtColumn = null,
    string? ModifiedAtColumn = null,
    string? IsDeletedColumn = null,
    string? DeletedAtColumn = null,
    string? VersionColumn = null)
{
    /// <summary>The column of a legacy delete marker (<see cref="SpoLegacyColumnsAttribute.SoftDeleteMarker"/>), or null to inherit the model (D-135).</summary>
    /// <remarks>With a marker soft delete is on and the class has no <c>DeletedAt</c> and <c>DeletedBy</c> columns. Experimental (D-64).</remarks>
    public string? SoftDeleteMarkerColumn { get; init; }

    /// <summary>The column of a legacy lock counter (<see cref="SpoLegacyColumnsAttribute.LockCounter"/>), or null to inherit the model (D-135).</summary>
    /// <remarks>With a counter versioning is on and the class has no standard version column. Experimental (D-64).</remarks>
    public string? LockCounterColumn { get; init; }
}
