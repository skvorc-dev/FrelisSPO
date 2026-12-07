namespace Frelis.SPO.Abstractions.Entities;

/// <summary>Column names and audit-time behavior of the base classes for a model (D-52, D-77).</summary>
/// <remarks>
/// Soft delete and versioning are switched with <c>UseSoftDelete</c> and <c>UseVersioning</c> on the model builder and
/// <c>[SpoSoftDelete]</c> and <c>[SpoVersioning]</c> on a class (D-77). Audit times are always on (D-92).
/// </remarks>
public sealed class SpoBaseObjectOptions
{
    private readonly Dictionary<SpoBaseColumn, string> columnNames = [];

    // Model-wide switches (D-77) are set by the model builder; a class attribute wins over them.
    internal bool SoftDelete { get; set; } = true;

    internal bool Versioning { get; set; } = true;

    // D-135: the model-wide column of the legacy delete marker; set by the model builder's UseLegacyColumns, a class's own wins.
    internal string? SoftDeleteMarker { get; set; }

    internal string? LockCounter { get; set; }

    // Card P1.F14.2: the Guid id columns next to the "by" columns; set by UseSecurity in built-in mode (D-88), never by an application.
    internal bool ActorIds { get; set; }

    /// <summary>
    /// Whether a <c>CreatedAt</c> or <c>ModifiedAt</c> the application supplies is kept instead of stamped (AUD-01). False by default.
    /// </summary>
    public bool KeepsSuppliedAuditTimes { get; private set; }

    /// <summary>The column names set with <see cref="Column"/>; a column not listed keeps its convention name.</summary>
    public IReadOnlyDictionary<SpoBaseColumn, string> ColumnNames => columnNames;

    /// <summary>
    /// Keeps the audit times the application supplies, for imports and sync (AUD-01). On the insert, a non-default <c>CreatedAt</c> and
    /// a non-default <c>ModifiedAt</c> are kept. On <c>Update</c>, a <c>ModifiedAt</c> the application changed since the entity was
    /// loaded or last saved is kept. A default value, or an unchanged <c>ModifiedAt</c>, is stamped with the save time as before.
    /// </summary>
    /// <returns>This object, for chaining.</returns>
    /// <remarks>
    /// A kept value follows the storage rules: it must be UTC and have no ticks finer than a microsecond, and a value that breaks
    /// them fails the save (SPO1007, SPO1022) like any other date. Nothing is rounded. The schema does not change.
    /// </remarks>
    public SpoBaseObjectOptions KeepSuppliedAuditTimes()
    {
        KeepsSuppliedAuditTimes = true;
        return this;
    }

    /// <summary>Stores a base column under <paramref name="name"/> instead of its convention name, for every entity of the model.</summary>
    /// <param name="column">The base column.</param>
    /// <param name="name">The column name. It is checked as an identifier when the model is activated (SPO1003).</param>
    /// <returns>This object, for chaining.</returns>
    /// <remarks>An entity's own <c>[SpoBaseObject]</c> column name wins over this one. A column the model does not name keeps the convention name.</remarks>
    public SpoBaseObjectOptions Column(SpoBaseColumn column, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(column))
            throw new ArgumentOutOfRangeException(nameof(column));
        columnNames[column] = name;
        return this;
    }
}
