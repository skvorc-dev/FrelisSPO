using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The provider-neutral description of the tables a model needs.</summary>
/// <remarks>Immutable. Core builds it from the compiled model; a provider renders and checks it.</remarks>
public sealed class SchemaModel
{
    /// <summary>Creates the model; the table list is copied.</summary>
    /// <param name="tables">The tables.</param>
    public SchemaModel(IEnumerable<SchemaTable> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        Tables = new ReadOnlyCollection<SchemaTable>(tables.ToArray());
    }

    /// <summary>The tables in a stable order.</summary>
    public IReadOnlyList<SchemaTable> Tables { get; }

    /// <summary>The views of the model in creation order, each after the views it reads from (card P1.F19.2); empty without any.</summary>
    /// <remarks>Set once at activation, after the dialect rendered each definition; the tables above never depend on a view.</remarks>
    internal IReadOnlyList<SchemaView> Views { get; set; } = [];

    internal IReadOnlyList<SchemaView> ExistingViews { get; set; } = [];

    internal IReadOnlyList<SchemaView> ViewsToCheck => ExistingViews.Count == 0 ? Views : [.. Views, .. ExistingViews];

    /// <summary>The migration history of the database, or null when the model does not record one (MG-03). Internal until the migration cards land.</summary>
    internal SchemaHistory? History { get; init; }

    /// <summary>The tables and clock for recording a native migration in its history transaction, or null without change auditing.</summary>
    internal (SchemaTable Entries, SchemaTable Values, SchemaTable Seals, TimeProvider Clock)? MigrationAudit { get; init; }

    /// <summary>
    /// The hidden tenant column of tenant mode (D-88, card P1.F10.3a), or null without tenant mode. Every table of application rows
    /// starts with it; the migration history table does not have it. In tenant mode the schema check also compares foreign keys.
    /// Internal until card P1.F10.4.
    /// </summary>
    internal string? TenantColumn { get; init; }

    /// <summary>
    /// The hidden company column of company mode (D-88, D-156, card P1.F10.5a-1), or null without company mode. Only the tables of
    /// company-owned classes have it (<see cref="SchemaTable.CompanyColumn"/>). In company mode the schema check also compares foreign keys.
    /// </summary>
    internal string? CompanyColumn { get; init; }

    /// <summary>The file tables whose soft delete is switched off, each with the column that would then go (D-90, card P1.F5d.1a).</summary>
    internal IReadOnlyList<(string Table, string Column)> SoftDeleteOff { get; init; } = [];

    /// <summary>The soft-delete columns a schema check found still there: before it reports them, the provider counts the rows they mark.</summary>
    internal IEnumerable<(string Table, string Column)> SoftDeleteStillIn(IEnumerable<SpoSchemaDifference> differences) =>
        SoftDeleteOff.Where(off => differences.Any(d => d.Kind == SpoSchemaMismatchKind.ExtraColumn
            && string.Equals(d.Table, off.Table, StringComparison.OrdinalIgnoreCase) && string.Equals(d.Column, off.Column, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The soft-delete columns <paramref name="operations"/> would drop: before they run, the provider counts the rows they mark.</summary>
    internal IEnumerable<(string Table, string Column)> SoftDeleteDroppedBy(IEnumerable<Migrations.SpoMigrationOperation> operations, string tablePrefix) =>
        SoftDeleteOff.Where(off => operations.Any(o => o.Kind == Migrations.SpoMigrationOperationKind.DropColumn
            && string.Equals(tablePrefix + o.Table, off.Table, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Name, off.Column, StringComparison.OrdinalIgnoreCase)));
}
