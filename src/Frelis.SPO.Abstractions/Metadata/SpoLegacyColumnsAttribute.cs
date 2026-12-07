namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Maps system properties of an entity of the full base level onto the legacy columns of an existing database (D-118 (1), D-135).
/// </summary>
/// <remarks>
/// <para>
/// With <see cref="SoftDeleteMarker"/> the class has no <c>IsDeleted</c>, <c>DeletedAt</c> and <c>DeletedBy</c> columns but one nullable
/// integer column: NULL means live, a delete writes a random positive integer (one per commit), a restore writes NULL, and any value
/// another client wrote reads as deleted. <c>IsDeleted</c> is true then, and <c>DeletedAt</c> and <c>DeletedBy</c> are always null.
/// Soft delete is on for the class; <c>[SpoSoftDelete(false)]</c> beside it is SPO0184. In an inheritance hierarchy the attribute is
/// declared on the root.
/// </para>
/// <para>
/// With <see cref="LockCounter"/> the class has no <c>Version</c> column but one nullable integer column: NULL counts as 0, an insert
/// writes 0, and an update or a delete matches the expected number (a NULL row matches an expected 0) and writes one more. Versioning is
/// on for the class; <c>[SpoVersioning(false)]</c> beside it is SPO0185. The two columns may be given alone or together.
/// </para>
/// <para>
/// Experimental (D-64). A fixed form: there is no general way to remap how a system field is stored. SQL Server cannot activate a model
/// with a legacy column yet. Bulk statements that would raise a lock counter are refused (SPO1177). The value is read at compile time, never by reflection at runtime.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoLegacyColumnsAttribute : Attribute
{
    /// <summary>The nullable integer column that marks a deleted row; null for the standard soft-delete columns.</summary>
    /// <remarks>Used as written, not converted by the naming convention. It must be an identifier (SPO0183, SPO1003).</remarks>
    public string? SoftDeleteMarker { get; set; }

    /// <summary>The nullable integer column that counts the changes of a row, in place of the version column; null for the standard one.</summary>
    /// <remarks>
    /// Used as written, not converted by the naming convention. It must be an identifier (SPO0183, SPO1003). The column is a 32-bit integer:
    /// a save that would count past 2147483647 fails.
    /// </remarks>
    public string? LockCounter { get; set; }
}
