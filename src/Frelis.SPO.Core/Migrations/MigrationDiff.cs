using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>The operations from one stream snapshot to the next, matched by entity ID and field number (card P1.F9.4b, D-37).</summary>
/// <remarks>
/// The operations run in this order, so each one finds the names it needs: indexes that go are dropped (under the old table names),
/// tables that go are dropped, then renames, dropped columns, changed columns, added columns, new tables, and last the indexes that
/// are new or were dropped to be rebuilt. An index on a column whose type changes is rebuilt, because SQL Server refuses to alter an
/// indexed column.
/// <para>
/// In company mode (D-88, D-156, card P1.F10.5b) the table of a company-owned class is written in the company shape: the hidden company
/// column behind the tenant column, the primary key without it, the unique key ([tenant,] company, key) as the target of references,
/// foreign keys between company-owned tables led by ([tenant,] company), and every index but the plain index of a reference to a shared
/// class led by ([tenant,] company), as <see cref="Schema.SchemaBuilder"/> builds it.
/// </para>
/// <para>
/// A class that becomes company-owned, or stops being so, switches with <c>MarkCompanyOwned</c> or <c>UnmarkCompanyOwned</c> (D-159,
/// card P1.F10.5c-1), as tenant mode switches: unmarking and turning the counter table's company column off run first, so every other
/// change is written in the shape after them; turning the column on and marking run last, so every other change is written in the
/// shape before them. A new table that refers to a marked class is created with a plain reference, which the switch rebuilds.
/// </para>
/// </remarks>
internal sealed class MigrationDiff(SpoModelDefinition definition, SchemaModel schema, StreamSnapshot previous, StreamSnapshot next, string provider,
    int maxIdentifierLength, string? tenantColumnName = null, string? companyColumnName = null, IReadOnlyList<SchemaView>? finalViews = null)
{
    // D-88, P1.F10.3b-1: the tenant column is written out only when both snapshots are in tenant mode. A migration that switches writes
    // every other change in the plain shape: turning the mode on comes last, turning it off first.
    private readonly string? tenant = previous.TenantMode && next.TenantMode ? tenantColumnName ?? schema.TenantColumn : null;
    private readonly List<SpoMigrationOperation> switchOff = [];
    private readonly List<SpoMigrationOperation> switchOn = [];
    private readonly SpoMigrationBuilder dropViews = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder dropIndexes = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder dropTables = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder renames = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder dropColumns = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder alterColumns = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder addColumns = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder createTables = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder createIndexes = new() { AllowsKeys = true };
    private readonly SpoMigrationBuilder createViews = new() { AllowsKeys = true };
    private readonly Dictionary<SpoMigrationOperation, (string Entity, string? Property, string? Column)> origins = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Guid, EntityMetadata> metadata = definition.Entities.GroupBy(static e => e.Id.Value).ToDictionary(static g => g.Key, static g => g.First());
    // D-156: the hidden company column of company-owned tables. D-159: the switch of a class that changes ownership runs first (unmark) or
    // last (mark), so between them a class is owned when it is owned in the next snapshot and was not shared in the previous one; a class
    // that goes keeps the ownership it had.
    private readonly string? company = schema.CompanyColumn;
    private readonly HashSet<Guid> owned = Owned(previous, next);
    private readonly List<SpoMigrationOperation> companyOff = [];
    private readonly List<SpoMigrationOperation> companyOn = [];

    // The classes that are there and become company-owned in this migration, and the indexes that are created after their switch: a
    // switch finds what refers to a marked class by its foreign keys, so it cannot shape the index of a reference that has none.
    private readonly HashSet<Guid> marked = [.. next.Entities.Where(e => e.CompanyOwned && previous.Entities.Any(o => o.Id == e.Id && !o.CompanyOwned)).Select(static e => e.Id)];
    private readonly SpoMigrationBuilder referenceIndexes = new() { AllowsKeys = true };

    private static HashSet<Guid> Owned(StreamSnapshot previous, StreamSnapshot next)
    {
        var before = previous.Entities.ToDictionary(static e => e.Id);
        var after = next.Entities.Select(static e => e.Id).ToHashSet();
        return
        [
            .. next.Entities.Where(e => e.CompanyOwned && (!before.TryGetValue(e.Id, out var old) || old.CompanyOwned)).Select(static e => e.Id),
            .. previous.Entities.Where(e => e.CompanyOwned && !after.Contains(e.Id)).Select(static e => e.Id),
        ];
    }

    public List<SpoScaffoldRefusal> Refused { get; } = [];

    public IReadOnlyList<SpoMigrationOperation> Operations =>
        [.. dropViews.Operations, .. switchOff, .. companyOff,
            .. new[] { dropIndexes, dropTables, renames, dropColumns, alterColumns, addColumns, createTables, createIndexes }.SelectMany(static b => b.Operations),
            .. companyOn, .. referenceIndexes.Operations, .. switchOn, .. createViews.Operations];

    /// <summary>Whether the operations switch the company ownership of a class or the counter table's company column (D-159).</summary>
    public bool SwitchesCompany => companyOff.Count + companyOn.Count > 0;

    /// <summary>The class, property and column an operation was made for, for a refusal by the provider.</summary>
    public (string Entity, string? Property, string? Column) Origin(SpoMigrationOperation operation) =>
        origins.TryGetValue(operation, out var origin) ? origin : (operation.Table, null, null);

    public void Run()
    {
        var before = previous.Entities.ToDictionary(static e => e.Id);
        var after = next.Entities.ToDictionary(static e => e.Id);

        // Tables that go: one that refers to another is dropped first, so PostgreSQL and SQL Server never drop a referenced table.
        var dropped = previous.Entities.Where(e => !after.ContainsKey(e.Id)).ToList();
        while (dropped.Count > 0)
        {
            var free = dropped.FirstOrDefault(e => !dropped.Any(other => other != e && other.ForeignKeys.Any(k => k.GenerateConstraint && k.References == e.Id))) ?? dropped[0];
            dropped.Remove(free);
            Add(dropTables, m => m.DropTable(free.Table), free.Table, null, null);
        }

        foreach (var entity in next.Entities)
        {
            if (before.TryGetValue(entity.Id, out var old))
                Compare(old, entity, before, after);
            else
                Create(entity, after);
        }

        CompareLinks();
        Switch();
        SwitchCompany();
        CompareViews();
    }

    // Card P1.F19.5a: drop removed/changed views and any view transitively depending on a structurally altered source table before table
    // operations (dependents first), then recreate surviving/new views in dependency order after table operations.
    private void CompareViews()
    {
        if (previous.Views.Count == 0 && next.Views.Count == 0)
            return;

        var changedTables = new HashSet<string>(StringComparer.Ordinal);
        void MarkChanged(IEnumerable<SpoMigrationOperation> ops)
        {
            foreach (var op in ops)
            {
                if (!string.IsNullOrEmpty(op.Table))
                    changedTables.Add(op.Table);
                if (!string.IsNullOrEmpty(op.NewName))
                    changedTables.Add(op.Kind == SpoMigrationOperationKind.RenameTable ? QualifiedName.Of(op.Schema, op.NewName) : op.NewName);
                foreach (var t in op.Tables)
                    changedTables.Add(t);
            }
        }
        MarkChanged(dropTables.Operations);
        MarkChanged(renames.Operations);
        MarkChanged(dropColumns.Operations);
        MarkChanged(alterColumns.Operations);
        MarkChanged(switchOff);
        MarkChanged(switchOn);
        MarkChanged(companyOff);
        MarkChanged(companyOn);

        // An application's view carries its physical name, a snapshot name has none of the prefix (D-56): both are compared as the database knows them.
        var tablePrefix = definition.Options.TablePrefix ?? string.Empty;
        var externalIds = schema.ExistingViews.Select(static view => view.Id.Value).ToHashSet();
        var externalNames = schema.ExistingViews.Select(static view => view.UnprefixedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previouslyOwned = previous.Views.Where(view => !externalIds.Contains(view.Id) && !externalNames.Contains(tablePrefix + view.Name)).ToArray();
        var beforeById = previouslyOwned.ToDictionary(static v => v.Id);
        var afterById = next.Views.ToDictionary(static v => v.Id);

        var toDropNames = new HashSet<string>(StringComparer.Ordinal);
        var toDropIds = new HashSet<Guid>();
        foreach (var old in previouslyOwned)
        {
            var removed = !afterById.TryGetValue(old.Id, out var now);
            var changed = !removed && (!string.Equals(old.Name, now!.Name, StringComparison.Ordinal)
                || !string.Equals(old.DefinitionHash, now.DefinitionHash, StringComparison.Ordinal));
            var sourceChanged = old.SourceTables.Any(changedTables.Contains);
            if (removed || changed || sourceChanged)
            {
                toDropNames.Add(old.Name);
                toDropIds.Add(old.Id);
            }
        }
        // Propagate transitively: any view depending on a view being dropped must also be dropped first.
        var expanded = true;
        while (expanded)
        {
            expanded = false;
            foreach (var old in previouslyOwned)
            {
                if (toDropIds.Contains(old.Id))
                    continue;
                if (old.DependsOn.Any(toDropNames.Contains))
                {
                    toDropNames.Add(old.Name);
                    toDropIds.Add(old.Id);
                    expanded = true;
                }
            }
        }

        // Emit DropView in reverse dependency order (dependents first).
        var remainingDrop = previouslyOwned.Where(v => toDropIds.Contains(v.Id)).ToList();
        while (remainingDrop.Count > 0)
        {
            var leaf = remainingDrop.FirstOrDefault(v => !remainingDrop.Any(other => other != v && other.DependsOn.Contains(v.Name, StringComparer.Ordinal))) ?? remainingDrop[0];
            remainingDrop.Remove(leaf);
            Add(dropViews, m => m.DropView(leaf.Name), leaf.Name, null, null);
        }

        // Emit CreateView in dependency order (the views are already topologically ordered: dependencies first). Views are created after the
        // last switch, so they are written in the final shape, which is not the plain one of the tables when tenant mode is turned on.
        foreach (var schemaView in finalViews ?? schema.Views)
        {
            if (!afterById.TryGetValue(schemaView.Id.Value, out var nextView))
                continue;
            var isNew = !beforeById.ContainsKey(nextView.Id);
            if (isNew || toDropIds.Contains(nextView.Id))
                Add(createViews, m => m.CreateView(nextView.Name, schemaView.Select), nextView.Name, null, null);
        }
    }

    // D-159: the classes whose ownership changes, their link tables and the entity ids of their counters. The scaffolder knows no company
    // for the rows that are there: the operation has none, and the class it writes does not compile until the developer fills one in.
    // Unmarking names the tables as they are before the migration, marking as they are after it.
    private void SwitchCompany()
    {
        var column = company ?? companyColumnName;
        var before = previous.Entities.ToDictionary(static e => e.Id);
        var after = next.Entities.ToDictionary(static e => e.Id);
        var marked = next.Entities.Where(e => e.CompanyOwned && before.TryGetValue(e.Id, out var old) && !old.CompanyOwned).ToList();
        var unmarked = previous.Entities.Where(e => e.CompanyOwned && after.TryGetValue(e.Id, out var now) && !now.CompanyOwned).ToList();
        if (column is null)
            return;
        if (unmarked.Count > 0)
        {
            var ids = unmarked.Select(static e => e.Id).ToHashSet();
            companyOff.Add(new SpoMigrationOperation(SpoMigrationOperationKind.UnmarkCompanyOwned, string.Empty)
            {
                Name = column,
                Tables = [.. unmarked.Select(static e => e.Table)],
                Links = [.. previous.Links.Where(l => ids.Contains(l.First) || ids.Contains(l.Second)).Select(static l => l.Table)],
                EntityIds = [.. unmarked.Where(static e => e.Sequentials.Count > 0).Select(static e => e.Id)],
            });
        }
        // The counter table changes whenever company mode does in a later release, whether or not the model numbers anything now: it can
        // be there from an earlier one, and the snapshot does not tell. Every provider does nothing when there is no table. A first
        // release has no table to change.
        var released = previous.Entities.Count > 0;
        if (released && previous.CompanyMode && !next.CompanyMode)
            companyOff.Add(new SpoMigrationOperation(SpoMigrationOperationKind.DisableCompanyMode, SpoMigrationBuilder.SequenceTableName) { Name = column });
        if (released && !previous.CompanyMode && next.CompanyMode)
            companyOn.Add(new SpoMigrationOperation(SpoMigrationOperationKind.EnableCompanyMode, SpoMigrationBuilder.SequenceTableName) { Name = column });
        if (marked.Count > 0)
        {
            var ids = marked.Select(static e => e.Id).ToHashSet();
            var oldLinks = previous.Links.Select(static l => l.Association).ToHashSet(StringComparer.Ordinal);
            // A link table that is new in this migration is created in the company shape already (it has no rows); only the ones that
            // were there are switched.
            companyOn.Add(new SpoMigrationOperation(SpoMigrationOperationKind.MarkCompanyOwned, string.Empty)
            {
                Name = column,
                Tables = [.. marked.Select(static e => e.Table)],
                Links = [.. next.Links.Where(l => oldLinks.Contains(l.Association) && (ids.Contains(l.First) || ids.Contains(l.Second))).Select(static l => l.Table)],
                EntityIds = [.. marked.Where(static e => e.Sequentials.Count > 0).Select(static e => e.Id)],
            });
        }
    }

    // The scaffolder knows no tenant for the rows that are there: the operation has none, and the class it writes does not compile until
    // the developer fills one in. Both directions list the stream's entity and link tables as they are when the switch runs.
    private void Switch()
    {
        if (previous.TenantMode == next.TenantMode)
            return;
        var column = tenantColumnName ?? schema.TenantColumn ?? throw new InvalidOperationException("The tenant column has no name.");
        if (next.TenantMode)
            switchOn.Add(new SpoMigrationOperation(SpoMigrationOperationKind.EnableTenantMode, string.Empty)
            {
                Name = column,
                Tables = [.. next.Entities.Select(static e => e.Table), .. next.Links.Select(static l => l.Table)],
            });
        else
            switchOff.Add(new SpoMigrationOperation(SpoMigrationOperationKind.DisableTenantMode, string.Empty)
            {
                Name = column,
                Tables = [.. previous.Entities.Select(static e => e.Table), .. previous.Links.Select(static l => l.Table)],
            });
    }

    // The hidden tenant column of a created table in tenant mode: the model's Guid format, not null, first.
    private SpoMigrationColumn TenantColumn() =>
        new(tenant!, SpoStorageType.Guid, false)
        {
            Format = (schema.Tables.FirstOrDefault(t => t.TenantColumn is not null)?.Columns[0].GuidFormat ?? default).ToString(),
        };

    private IReadOnlyList<int> Lead(IReadOnlyList<int> fields) => tenant is null ? fields : [Schema.BaseFieldNumbers.TenantId, .. fields];

    // The hidden company column of a created company-owned table: the model's Guid format, not null, behind the tenant column.
    private SpoMigrationColumn CompanyColumn() =>
        new(company!, SpoStorageType.Guid, false)
        {
            Format = (schema.Tables.FirstOrDefault(t => t.CompanyColumn is not null)?.Columns.First(c => c.Name == company).GuidFormat ?? default).ToString(),
        };

    private bool Owned(Guid entity) => company is not null && owned.Contains(entity);

    // Every index of a company-owned table but a reference's leads with ([tenant,] company) (D-156).
    private IReadOnlyList<int> LeadAll(EntitySnapshot entity, IReadOnlyList<int> fields) =>
        Owned(entity.Id) ? Lead([Schema.BaseFieldNumbers.CompanyId, .. fields]) : Lead(fields);

    // A reference between two company-owned tables is ([tenant,] company, ref) -> the target's unique key ([tenant,] company, key); a
    // reference to a shared table is ([tenant,] ref) -> its primary key. A shared table never refers to an owned one (SPO1156), except
    // a class that a later MarkCompanyOwned of this migration makes owned: until then its reference is plain, and the switch rebuilds it.
    private (IReadOnlyList<int> Fields, IReadOnlyList<int> Referenced) Reference(EntitySnapshot entity, ForeignKeySnapshot key) =>
        Owned(key.References) && Owned(entity.Id)
            ? (Lead([Schema.BaseFieldNumbers.CompanyId, .. key.Fields]), Lead([Schema.BaseFieldNumbers.CompanyId, .. key.ReferencedFields]))
            : (Lead(key.Fields), Lead(key.ReferencedFields));

    private void Create(EntitySnapshot entity, Dictionary<Guid, EntitySnapshot> after)
    {
        var name = EntityName(entity.Id, entity.Table);
        var generatedKey = entity.KeyGenerated ? entity.PrimaryKey[^1] : (int?)null;
        var columns = entity.Fields.Select(field => Column(field) with { IsGenerated = field.Number == generatedKey }).ToList();
        if (tenant is not null)
            columns.Insert(0, TenantColumn());
        var primaryKey = Lead(entity.PrimaryKey);
        IReadOnlyList<string>[] uniqueKeys = [];
        if (Owned(entity.Id))
        {
            columns.Insert(tenant is null ? 0 : 1, CompanyColumn());
            uniqueKeys = [Columns(entity, [.. primaryKey.Take(primaryKey.Count - 1), Schema.BaseFieldNumbers.CompanyId, primaryKey[^1]])];
        }
        var keys = new List<SpoMigrationForeignKey>();
        foreach (var key in entity.ForeignKeys.Where(static key => key.GenerateConstraint))
        {
            if (!after.TryGetValue(key.References, out var target))
            {
                Refuse(SpoScaffoldRefusalKind.ForeignKeyChange, name, null, entity.Table, null);
                return;
            }
            var (fields, referenced) = Reference(entity, key);
            keys.Add(new SpoMigrationForeignKey(Columns(entity, fields), target.Table, Columns(target, referenced)));
        }
        Add(createTables, m => m.CreateTable(entity.Table, columns, Columns(entity, primaryKey), keys, uniqueKeys.Length == 0 ? null : uniqueKeys), name, null, null);
        foreach (var index in Indexes(entity))
            CreateIndex(entity, index, name);
    }

    private void Compare(EntitySnapshot old, EntitySnapshot entity, Dictionary<Guid, EntitySnapshot> before, Dictionary<Guid, EntitySnapshot> after)
    {
        var name = EntityName(entity.Id, entity.Table);
        var refusals = Refused.Count;
        var sameKey = old.PrimaryKey.SequenceEqual(entity.PrimaryKey);
        if (!sameKey)
            Refuse(SpoScaffoldRefusalKind.KeyChange, name, null, entity.Table, null);
        else if (old.KeyGenerated != entity.KeyGenerated)
        {
            var keyNumber = entity.PrimaryKey[^1];
            var key = entity.Fields.Single(field => field.Number == keyNumber);
            var prior = old.Fields.Single(field => field.Number == keyNumber);
            if (provider == "SQL Server" || old.CompanyOwned != entity.CompanyOwned || key.StorageType != prior.StorageType
                || key.StorageType is not (nameof(SpoStorageType.Int32) or nameof(SpoStorageType.Int64))
                || key.Nullable || prior.Nullable || key.Format is not null || prior.Format is not null
                || key.ColumnDefault is not null || prior.ColumnDefault is not null)
                Refuse(SpoScaffoldRefusalKind.KeyChange, name, PropertyName(entity.Id, key.Number, key.Column), entity.Table, key.Column);
            else
                Add(alterColumns, m => m.ChangeGeneratedKey(entity.Table, Column(key) with { IsGenerated = entity.KeyGenerated }), name,
                    PropertyName(entity.Id, key.Number, key.Column), key.Column);
        }
        if (!old.Sequentials.Select(static s => (s.Number, string.Join(",", s.SeriesFields)))
                .SequenceEqual(entity.Sequentials.Select(static s => (s.Number, string.Join(",", s.SeriesFields)))))
            Refuse(SpoScaffoldRefusalKind.SequentialChange, name, null, entity.Table, null);

        if (!string.Equals(old.Table, entity.Table, StringComparison.Ordinal))
        {
            // D-135: a rename stays in its schema; moving a table to another one is no migration step.
            if (!string.Equals(QualifiedName.SchemaOf(old.Table), QualifiedName.SchemaOf(entity.Table), StringComparison.Ordinal))
                Refuse(SpoScaffoldRefusalKind.SchemaChange, name, null, entity.Table, null);
            else
                Add(renames, m => m.RenameTable(old.Table, QualifiedName.Bare(entity.Table)), name, null, null);
        }

        var oldFields = old.Fields.ToDictionary(static f => f.Number);
        var newFields = entity.Fields.ToDictionary(static f => f.Number);
        var altered = new HashSet<int>();
        static string? ReferenceOf(EntitySnapshot e, int number) =>
            e.ForeignKeys.FirstOrDefault(k => k.Fields.Contains(number)) is { } key
                ? key.References + ":" + string.Join(",", key.Fields) + ":" + string.Join(",", key.ReferencedFields) + ":" + key.GenerateConstraint
                : null;

        foreach (var field in old.Fields.Where(f => !newFields.ContainsKey(f.Number)))
        {
            // A removed reference would need its foreign key dropped first, which SQLite cannot do without rebuilding the table.
            if (old.ForeignKeys.Any(key => key.GenerateConstraint && key.Fields.Contains(field.Number)))
                Refuse(SpoScaffoldRefusalKind.ForeignKeyChange, name, field.Column, entity.Table, field.Column);
            else
                Add(dropColumns, m => m.DropColumn(entity.Table, field.Column), name, field.Column, field.Column);
        }

        foreach (var field in entity.Fields)
        {
            var property = PropertyName(entity.Id, field.Number, field.Column);
            if (!oldFields.TryGetValue(field.Number, out var was))
            {
                AddColumn(entity, field, after, name, property);
                continue;
            }
            if (was.StorageType != field.StorageType || was.Format != field.Format || was.Precision != field.Precision || was.Scale != field.Scale)
            {
                Refuse(SpoScaffoldRefusalKind.TypeChange, name, property, entity.Table, field.Column);
                continue;
            }
            if (was.EnumMembers is { } members && !members.All(member => field.EnumMembers?.Contains(member) == true))
                Refuse(SpoScaffoldRefusalKind.EnumMembersChange, name, property, entity.Table, field.Column);
            var reference = ReferenceOf(entity, field.Number);
            if (ReferenceOf(old, field.Number) != reference)
            {
                Refuse(SpoScaffoldRefusalKind.ForeignKeyChange, name, property, entity.Table, field.Column);
                continue;
            }
            if (!string.Equals(was.Column, field.Column, StringComparison.Ordinal))
                Add(renames, m => m.RenameColumn(entity.Table, was.Column, field.Column), name, property, field.Column);

            var isKey = entity.PrimaryKey.Contains(field.Number) || reference is not null;
            if (!ColumnDefaultSql.Same(was.ColumnDefault?.ForProvider(provider), field.ColumnDefault?.ForProvider(provider)))
                Add(alterColumns, m => m.ChangeColumnDefault(entity.Table, Column(field)), name, property, field.Column);
            if (was.Nullable != field.Nullable)
            {
                if (!field.Nullable)
                    Refuse(SpoScaffoldRefusalKind.NullabilityNarrowed, name, property, entity.Table, field.Column);
                else if (isKey)
                    Refuse(SpoScaffoldRefusalKind.KeyChange, name, property, entity.Table, field.Column);
                else
                {
                    Add(alterColumns, m => m.MakeNullable(entity.Table, Column(field)), name, property, field.Column);
                    altered.Add(field.Number);
                }
            }
            // D-154: a collation lives in SQLite's table declaration and orders the column's indexes, so a change is refused (a rebuild later).
            if (!string.Equals(was.Collation, field.Collation, StringComparison.OrdinalIgnoreCase) || was.CollationIgnoresCase != field.CollationIgnoresCase)
                Refuse(SpoScaffoldRefusalKind.CollationChange, name, property, entity.Table, field.Column);
            if (was.MaxLength != field.MaxLength)
            {
                if (field.MaxLength is { } length && (was.MaxLength is not { } longer || length < longer))
                    Refuse(SpoScaffoldRefusalKind.LengthNarrowed, name, property, entity.Table, field.Column);
                else if (isKey)
                    Refuse(SpoScaffoldRefusalKind.KeyChange, name, property, entity.Table, field.Column);
                else
                {
                    Add(alterColumns, m => m.ChangeMaxLength(entity.Table, Column(field), was.MaxLength), name, property, field.Column);
                    altered.Add(field.Number);
                }
            }
        }
        CheckSuppressedReferenceIndexes(old, entity, before, after);
        if (Refused.Count > refusals)
            return;

        // An index stays when its name, columns, uniqueness and condition stay and none of its columns changes type; any other is rebuilt.
        var oldIndexes = Indexes(old).ToList();
        var newIndexes = Indexes(entity).ToList();
        bool Kept(IndexShape index, List<IndexShape> other) => !index.Fields.Any(altered.Contains) && other.Any(o => o.SameAs(index));
        foreach (var index in oldIndexes.Where(i => !Kept(i, newIndexes)))
        {
            // A column that is dropped takes no index with it on SQLite, which refuses the drop, so its indexes go first.
            Add(dropIndexes, m => m.DropIndex(old.Table, index.Name), name, null, null);
        }
        foreach (var index in newIndexes.Where(i => !Kept(i, oldIndexes)))
            CreateIndex(entity, index, name);
    }

    private void CheckSuppressedReferenceIndexes(EntitySnapshot old, EntitySnapshot entity, Dictionary<Guid, EntitySnapshot> before,
        Dictionary<Guid, EntitySnapshot> after)
    {
        if (!entity.CompanyOwned)
            return;

        // Provider ownership switches infer a plain reference index's scope from the live foreign key.
        foreach (var key in entity.ForeignKeys)
        {
            if (key.GenerateConstraint || !old.Indexes.Any(index => index.SequenceEqual(key.Fields))
                || !entity.Indexes.Any(index => index.SequenceEqual(key.Fields)) || !after.TryGetValue(key.References, out var target) || !before.TryGetValue(key.References, out var oldTarget))
                continue;
            var markingSharedReference = !old.CompanyOwned && !target.CompanyOwned;
            var targetChangedOwnership = old.CompanyOwned && oldTarget.CompanyOwned != target.CompanyOwned;
            if (markingSharedReference || targetChangedOwnership)
            {
                var field = entity.Fields.First(field => field.Number == key.Fields[0]);
                Refuse(SpoScaffoldRefusalKind.ForeignKeyChange, EntityName(entity.Id, entity.Table),
                    PropertyName(entity.Id, field.Number, field.Column), entity.Table, field.Column);
            }
        }
    }

    private void AddColumn(EntitySnapshot entity, FieldSnapshot field, Dictionary<Guid, EntitySnapshot> after, string name, string property)
    {
        var column = Column(field);
        // The scaffolder knows no value for the rows that are there; the placeholder makes the developer write one.
        // D-84, card P1.F2b.3: the rows that are there are rows of the root's own class, so the type column's default is the root's entity id.
        // Card P1.F20.7: the application's own type column stands under the same number; it is nullable, NULL being the root class, so it takes none.
        if (field.Number == Schema.BaseFieldNumbers.SpoType && !field.Nullable)
            column = column with { DefaultValue = entity.Id };
        else if (!field.Nullable && field.ColumnDefault is null)
            column = column with { DefaultValue = SpoMigrationDefaultPlaceholder.Instance };
        if (entity.ForeignKeys.FirstOrDefault(k => k.GenerateConstraint && k.Fields.Contains(field.Number)) is { } key)
        {
            if (key.Fields.Count != 1 || !after.TryGetValue(key.References, out var target))
            {
                Refuse(SpoScaffoldRefusalKind.ForeignKeyChange, name, property, entity.Table, field.Column);
                return;
            }
            // In tenant mode the foreign key of a new reference is composite, led by the tenant column (card P1.F10.3b-2); between two
            // company-owned tables it is led by the company column too (card P1.F10.5b).
            var (fields, referenced) = Reference(entity, key);
            if (fields.Count > 1)
                Add(addColumns, m => m.AddColumn(entity.Table, column,
                    new SpoMigrationForeignKey(Columns(entity, fields), target.Table, Columns(target, referenced))), name, property, field.Column);
            else
                Add(addColumns, m => m.AddColumn(entity.Table, column, target.Table, Columns(target, key.ReferencedFields)[0]), name, property, field.Column);
        }
        else
            Add(addColumns, m => m.AddColumn(entity.Table, column), name, property, field.Column);
    }

    private void CompareLinks()
    {
        var before = previous.Links.ToDictionary(static l => l.Association, StringComparer.Ordinal);
        var after = next.Links.ToDictionary(static l => l.Association, StringComparer.Ordinal);
        foreach (var link in previous.Links.Where(l => !after.ContainsKey(l.Association)))
            Add(dropTables, m => m.DropTable(link.Table), link.Association, null, null);
        foreach (var link in next.Links)
        {
            var table = schema.Tables.Single(t => t.Name == link.Table);
            if (!before.TryGetValue(link.Association, out var old))
            {
                Add(createTables, m => m.CreateTable(table.Name, table.Columns.Select(Column), table.PrimaryKey,
                    table.ForeignKeys.Select(static k => new SpoMigrationForeignKey(k.Columns, k.ReferencedTable, k.ReferencedColumns))), link.Association, null, null);
                foreach (var index in table.Indexes)
                    Add(createIndexes, m => AddIndex(m, table.Name, index.Name, index.Columns, index.IsUnique, index.Condition), link.Association, null, null);
                continue;
            }
            if (old.First != link.First || old.Second != link.Second || old.FirstColumn != link.FirstColumn || old.SecondColumn != link.SecondColumn)
            {
                Refuse(SpoScaffoldRefusalKind.KeyChange, link.Association, null, link.Table, null);
                continue;
            }
            if (!string.Equals(QualifiedName.SchemaOf(old.Table), QualifiedName.SchemaOf(link.Table), StringComparison.Ordinal))
            {
                Refuse(SpoScaffoldRefusalKind.SchemaChange, link.Association, null, link.Table, null);
                continue;
            }
            if (!string.Equals(old.Table, link.Table, StringComparison.Ordinal))
            {
                // The link's index is named after its table by the convention, so it is rebuilt under the new name.
                string[] lead = [.. new[] { tenant, Owned(old.First) ? company : null }.OfType<string>()];
                Add(dropIndexes, m => m.DropIndex(old.Table, SchemaNames.Index(old.Table, [.. lead, old.SecondColumn], maxIdentifierLength)),
                    link.Association, null, null);
                Add(renames, m => m.RenameTable(old.Table, QualifiedName.Bare(link.Table)), link.Association, null, null);
                foreach (var index in table.Indexes)
                    Add(createIndexes, m => AddIndex(m, table.Name, index.Name, index.Columns, index.IsUnique, index.Condition), link.Association, null, null);
            }
        }
    }

    private void CreateIndex(EntitySnapshot entity, IndexShape index, string name)
    {
        var builder = createIndexes;
        if (index.Reference is { GenerateConstraint: false } reference && (marked.Contains(entity.Id) || marked.Contains(reference.References)))
        {
            // The shape the model has after the switch, which this index is created behind: without the company column, because a reference
            // between two company-owned classes always has its foreign key (SPO1647).
            var fields = Lead(reference.Fields);
            index = index with { Name = SchemaNames.Index(entity.Table, Columns(entity, fields), maxIdentifierLength), Fields = fields };
            builder = referenceIndexes;
        }
        var columns = Columns(entity, index.Fields);
        SchemaIndexCondition? condition = index.Terms.Count == 0
            ? null
            : new SchemaIndexCondition(index.Terms.Select(t => new SchemaIndexTerm(Columns(entity, [t.Field])[0], Enum.Parse<SchemaIndexOperator>(t.Operator), t.Value)));
        Add(builder, m => AddIndex(m, entity.Table, index.Name, columns, index.Unique, condition), name, null, null);
    }

    private static void AddIndex(SpoMigrationBuilder m, string table, string name, IReadOnlyList<string> columns, bool unique, SchemaIndexCondition? condition)
    {
        if (condition is null)
            _ = unique ? m.CreateUniqueIndex(table, name, columns) : m.CreateIndex(table, name, columns);
        else
            _ = unique ? m.CreateUniqueIndex(table, name, columns, condition) : m.CreateIndex(table, name, columns, condition);
    }

    // Every index of an entity, named as the schema names it: the convention's name for the provider's length unless declared (D-130).
    // In tenant mode every index leads with the tenant column, and the convention's name includes it (P1.F10.3a). On a company-owned
    // table every index leads with ([tenant,] company) too, except the plain index of a reference, which has the reference's columns.
    private IEnumerable<IndexShape> Indexes(EntitySnapshot entity)
    {
        foreach (var key in entity.UniqueKeys.Select(k => LeadAll(entity, k)))
            yield return new IndexShape(SchemaNames.Index(entity.Table, Columns(entity, key), maxIdentifierLength, unique: true), key, true, []);
        foreach (var plain in entity.Indexes)
        {
            var reference = entity.ForeignKeys.FirstOrDefault(k => k.Fields.SequenceEqual(plain));
            var key = reference is not null ? Reference(entity, reference).Fields : LeadAll(entity, plain);
            yield return new IndexShape(SchemaNames.Index(entity.Table, Columns(entity, key), maxIdentifierLength), key, false, []) { Reference = reference };
        }
        foreach (var index in entity.IndexDefinitions)
        {
            var fields = LeadAll(entity, index.Fields);
            yield return new IndexShape(index.Name ?? SchemaNames.Index(entity.Table, Columns(entity, fields), maxIdentifierLength, index.Unique),
                fields, index.Unique, index.Condition);
        }
    }

    // The reserved numbers of the hidden tenant and company columns (D-52) stand for the columns the model names.
    private string[] Columns(EntitySnapshot entity, IEnumerable<int> numbers) =>
        [.. numbers.Select(number => number switch
        {
            Schema.BaseFieldNumbers.TenantId when tenant is not null => tenant,
            Schema.BaseFieldNumbers.CompanyId when company is not null => company,
            _ => entity.Fields.First(f => f.Number == number).Column,
        })];

    private static SpoMigrationColumn Column(FieldSnapshot field) =>
        new(field.Column, Enum.Parse<SpoStorageType>(field.StorageType), field.Nullable)
        {
            Format = field.Format,
            Precision = field.Precision,
            Scale = field.Scale,
            MaxLength = field.MaxLength,
            Collation = field.Collation,
            CollationIgnoresCase = field.Collation is not null && field.CollationIgnoresCase,
            ColumnDefault = field.ColumnDefault,
        };

    // A link table's columns are the keys of its ends; the schema has their stored forms.
    private static SpoMigrationColumn Column(SchemaColumn column) =>
        new(column.Name, column.StorageType, column.IsNullable)
        {
            MaxLength = column.StorageType is SpoStorageType.String or SpoStorageType.Binary ? column.MaxLength : null,
            Format = column.StorageType switch
            {
                SpoStorageType.Guid => column.GuidFormat.ToString(),
                SpoStorageType.DateTime => column.DateTimeFormat.ToString(),
                SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat.ToString(),
                SpoStorageType.Decimal => column.DecimalFormat.ToString(),
                _ => null,
            },
        };

    private string EntityName(Guid id, string table) => metadata.TryGetValue(id, out var entity) ? entity.ClrName : table;

    private string PropertyName(Guid id, int number, string column)
    {
        // Card P1.F2b.11: the column of a complex value type member is named by its property and the member.
        if (Schema.ValueMemberNumbers.IsMember(number))
        {
            var (owner, member) = Schema.ValueMemberNumbers.Split(number);
            return metadata.TryGetValue(id, out var holder) && holder.Properties.FirstOrDefault(p => p.Number == owner) is { ValueType: { } valueType } property
                && valueType.Members.FirstOrDefault(m => m.Number == member) is { } memberProperty ? property.ClrName + "." + memberProperty.ClrName : column;
        }
        return metadata.TryGetValue(id, out var entity) && entity.Properties.FirstOrDefault(p => p.Number == number) is { } found ? found.ClrName : column;
    }

    private void Refuse(SpoScaffoldRefusalKind kind, string entity, string? property, string table, string? column) =>
        Refused.Add(SpoMigrationScaffolder.Refusal(kind, entity, property, table, column, provider));

    private void Add(SpoMigrationBuilder builder, Action<SpoMigrationBuilder> add, string entity, string? property, string? column)
    {
        var count = builder.Operations.Count;
        add(builder);
        for (var i = count; i < builder.Operations.Count; i++)
            origins[builder.Operations[i]] = (entity, property, column);
    }

    private sealed record IndexShape(string Name, IReadOnlyList<int> Fields, bool Unique, IReadOnlyList<IndexTermSnapshot> Terms)
    {
        // The reference a plain reference index belongs to.
        public ForeignKeySnapshot? Reference { get; init; }

        public bool SameAs(IndexShape other) =>
            Name == other.Name && Unique == other.Unique && Fields.SequenceEqual(other.Fields) && Terms.SequenceEqual(other.Terms);
    }
}
