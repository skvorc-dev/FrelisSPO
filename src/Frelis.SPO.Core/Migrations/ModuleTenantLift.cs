using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// Lifts the migrations of a module stream into the tenant shape of a model in tenant mode (D-88, D-68, card P1.F10.15).
/// </summary>
/// <remarks>
/// <para>
/// A module's migrations are written without knowing whether the application turns tenant mode on, so they are written in the plain
/// shape (the module's own scaffold). In a tenant-mode model Frelis SPO renders them in the tenant shape, exactly as the schema builder
/// and the application's scaffold write it after a switch: a created table gets the hidden tenant column first (the model's Guid format,
/// not null) and its primary key, unique keys and foreign keys lead with it; a foreign key added with a column becomes composite; an index
/// leads with the tenant column, and an index named by the convention gets the convention's tenant name, so replay equals create. A drop
/// of such an index follows the same name. Everything else (renames, drops, added plain columns, lengths) is unchanged.
/// </para>
/// <para>
/// Fail closed: raw SQL and tenant or company switches cannot be lifted, so a module stream that holds them is refused in tenant mode
/// (SPO1148). The checksum stays the one of the module's own operations, so a module migration has one checksum in every mode.
/// </para>
/// </remarks>
internal sealed class ModuleTenantLift(string tenantColumn, string guidFormat, int maxIdentifierLength)
{
    // The convention name of an index created by a lifted migration, by its plain name: a later drop in the stream uses the same name.
    private readonly Dictionary<string, string> renamedIndexes = new(StringComparer.Ordinal);

    public IReadOnlyList<SpoMigrationOperation> Lift(IReadOnlyList<SpoMigrationOperation> operations) => [.. operations.Select(Lift)];

    private SpoMigrationOperation Lift(SpoMigrationOperation operation) => operation.Kind switch
    {
        SpoMigrationOperationKind.CreateTable => new(operation.Kind, operation.Table)
        {
            AuditKind = operation.AuditKind,
            Columns = [new SpoMigrationColumn(tenantColumn, SpoStorageType.Guid, false) { Format = guidFormat }, .. operation.Columns],
            KeyColumns = Lead(operation.KeyColumns),
            ForeignKeys = [.. operation.ForeignKeys.Select(Lead)],
            UniqueKeys = [.. operation.UniqueKeys.Select(key => (IReadOnlyList<string>)Lead(key))],
        },
        SpoMigrationOperationKind.AddColumn when operation.ForeignKeys.Count > 0 => new(operation.Kind, operation.Table)
        {
            Column = operation.Column,
            ForeignKeys = [.. operation.ForeignKeys.Select(Lead)],
        },
        SpoMigrationOperationKind.CreateIndex or SpoMigrationOperationKind.CreateUniqueIndex => new(operation.Kind, operation.Table)
        {
            Name = IndexName(operation),
            KeyColumns = Lead(operation.KeyColumns),
            Condition = operation.Condition,
        },
        SpoMigrationOperationKind.DropIndex => new(operation.Kind, operation.Table) { Name = DroppedName(operation.Table, operation.Name!) }, // Safe: a drop names its index.
        SpoMigrationOperationKind.Sql or SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode
            or SpoMigrationOperationKind.MarkCompanyOwned or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode
            or SpoMigrationOperationKind.DisableCompanyMode =>
            throw new SpoModelException(SpoModelException.TenantModeWithMigrations, CoreMessages.ModelTenantModeWithMigrations()),
        _ => operation,
    };

    /// <summary>
    /// The application's migration that turns tenant mode on, in a plan with lifted module migrations, and the plan whose switch also
    /// converts the tables the module streams create (card P1.F10.15).
    /// </summary>
    /// <remarks>
    /// Module streams run before the application's stream, so whenever the switch runs (an upgrade of a plain database, or a replay)
    /// the module tables are still plain: the switch takes them too, behind the tables it lists. The last switch counts; a history that
    /// turns tenant mode off and on again with module migrations is not covered. Without lifted migrations or a switch the plan is
    /// returned as it is, with no switch.
    /// </remarks>
    public static (MigrationPlan Plan, (string Stream, long Version)? At) WithSwitch(MigrationPlan plan, string applicationStream)
    {
        if (!plan.Migrations.Any(static m => m.PlainOperations is not null))
            return (plan, null);
        var at = plan.Migrations.LastOrDefault(m => m.Stream == applicationStream && m.Operations.Any(static o => o.Kind == SpoMigrationOperationKind.EnableTenantMode));
        if (at is null)
            return (plan, null);

        // The tables the module streams leave behind, in the order they were created: created, renamed and dropped as written.
        var tables = new List<string>();
        foreach (var migration in plan.Migrations)
            foreach (var operation in migration.PlainOperations ?? [])
            {
                switch (operation.Kind)
                {
                    case SpoMigrationOperationKind.CreateTable when !tables.Contains(operation.Table, StringComparer.Ordinal):
                        tables.Add(operation.Table);
                        break;
                    case SpoMigrationOperationKind.DropTable:
                        tables.Remove(operation.Table);
                        break;
                    case SpoMigrationOperationKind.RenameTable when tables.IndexOf(operation.Table) is var i and >= 0:
                        tables[i] = QualifiedName.Of(operation.Schema, operation.NewName!); // Safe: a rename names the new table.
                        break;
                }
            }

        var migrations = plan.Migrations.Select(m => m != at ? m : m with
        {
            Operations = [.. m.Operations.Select(o => o.Kind != SpoMigrationOperationKind.EnableTenantMode ? o : new SpoMigrationOperation(o.Kind, o.Table)
            {
                Name = o.Name,
                Tables = [.. o.Tables, .. tables.Where(t => !o.Tables.Contains(t, StringComparer.Ordinal))],
                ExistingRowsTenant = o.ExistingRowsTenant,
                GuidFormat = o.GuidFormat,
            })],
        }).ToArray();
        return (plan.With(migrations), (at.Stream, at.Version));
    }

    private string[] Lead(IReadOnlyList<string> columns) => [tenantColumn, .. columns];

    private SpoMigrationForeignKey Lead(SpoMigrationForeignKey key) => new(Lead(key.Columns), key.ReferencedTable, Lead(key.ReferencedColumns));

    // A name that follows the convention for the plain columns is the convention's name for the tenant columns; any other is kept.
    private string IndexName(SpoMigrationOperation operation)
    {
        var name = operation.Name!; // Safe: the builder refuses an index without a name.
        var unique = operation.Kind == SpoMigrationOperationKind.CreateUniqueIndex;
        if (!string.Equals(name, SchemaNames.Index(operation.Table, operation.KeyColumns, maxIdentifierLength, unique), StringComparison.Ordinal))
            return name;
        var lifted = SchemaNames.Index(operation.Table, Lead(operation.KeyColumns), maxIdentifierLength, unique);
        renamedIndexes[name] = lifted;
        return lifted;
    }

    // An index created by an earlier lifted migration of the stream is dropped by the name it got. Otherwise a name that follows the
    // convention (ix_ or ux_, the table, the columns) gets the tenant column in front of its columns; any other name is kept. A name the
    // convention had to shorten cannot be read back: its drop finds no index and the migration fails and rolls back.
    private string DroppedName(string table, string name)
    {
        if (renamedIndexes.TryGetValue(name, out var lifted))
            return lifted;
        foreach (var (kind, unique) in new[] { ("ix_", false), ("ux_", true) })
        {
            var prefix = kind + table + "_";
            if (name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length && name.Length < maxIdentifierLength)
                return SchemaNames.Index(table, [tenantColumn, name[prefix.Length..]], maxIdentifierLength, unique);
        }
        return name;
    }
}
