using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Schema;

/// <summary>Builds the provider-neutral schema from a compiled model.</summary>
/// <remarks>Table = entity class name, column = property name. Output order is the model order, then field number. Nothing is written.</remarks>
internal static class SchemaBuilder
{
    internal const int FrameworkFieldNumbers = 1000000; // D-43, D-110: reserved for the base classes
    private const int IdFieldNumber = BaseFieldNumbers.Id;

    /// <summary>The longest text an audit "by" column takes (P1.F2.11).</summary>
    internal const int ByLength = 250;

    public static SchemaModel Build(CompiledModel model, SpoNamingConvention convention = SpoNamingConvention.None, SpoStorageFormats? formats = null,
        SpoBaseObjectOptions? baseObject = null, string? tablePrefix = null, bool requireTablePrefix = false, bool tenantMode = false, bool companyMode = false) =>
        Build(model, out _, convention, formats, baseObject, tablePrefix, requireTablePrefix, tenantMode, companyMode);

    /// <summary>The column name of the hidden tenant column (D-88, P1.F10.3a): <c>TenantId</c> after the naming convention, checked as an identifier.</summary>
    public static string TenantColumn(SpoNamingConvention convention, int maxLength) => Identifier(NameConversion.Apply("TenantId", convention), maxLength);

    /// <summary>The column name of the hidden company column (D-88, P1.F10.5a-1): <c>CompanyId</c> after the naming convention, checked as an identifier.</summary>
    public static string CompanyColumn(SpoNamingConvention convention, int maxLength) => Identifier(NameConversion.Apply("CompanyId", convention), maxLength);

    /// <summary>Builds the schema and tells which of its tables are link tables: they follow the entity tables, one per many-to-many association.</summary>
    /// <remarks>
    /// In tenant mode (D-88, P1.F10.3a) every entity and link table starts with the hidden tenant column (<see cref="TenantColumn"/>,
    /// field number <see cref="BaseFieldNumbers.TenantId"/>, a non-null Guid); the primary key, every foreign key and every index lead
    /// with it, and a foreign key refers to the target's (tenant, key). A property whose column has the tenant column's name is
    /// refused (SPO1149). The returned model's <see cref="SchemaModel.TenantColumn"/> names the column.
    /// <para>
    /// In company mode (D-88, D-156, P1.F10.5a-1) the table of a company-owned class has the hidden company column
    /// (<see cref="CompanyColumn"/>, field number <see cref="BaseFieldNumbers.CompanyId"/>, a non-null Guid) behind the tenant column.
    /// Its primary key stays ([tenant,] key), so a key is unique in its tenant whatever its company; a unique key ([tenant,] company,
    /// key) is the target of every foreign key to the table, and a foreign key to it is ([tenant,] company, ref), so the database refuses
    /// a reference across companies. Every other index of the table leads with ([tenant,] company), except the plain index of a foreign
    /// key, which has the foreign key's columns. A link table between two company-owned classes has one company column that both
    /// foreign keys share. A class that is not company-owned and refers to one, or a link between an owned and a shared class, is
    /// refused before (SPO1156, SPO1157); here such a reference declares nothing.
    /// </para>
    /// </remarks>
    public static SchemaModel Build(CompiledModel model, out IReadOnlyList<SchemaLink> links, SpoNamingConvention convention = SpoNamingConvention.None,
        SpoStorageFormats? formats = null, SpoBaseObjectOptions? baseObject = null, string? tablePrefix = null, bool requireTablePrefix = false,
        bool tenantMode = false, bool companyMode = false, (string Name, bool IgnoreCase)? defaultCollation = null, string? schema = null,
        List<(string Table, SchemaForeignKey Key)>? omittedForeignKeys = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (schema is not null)
            schema = Identifier(schema, model.MaxIdentifierLength);
        formats ??= new SpoStorageFormats();
        baseObject ??= new SpoBaseObjectOptions();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tenant = tenantMode ? TenantColumn(convention, model.MaxIdentifierLength) : null;
        var companyColumn = companyMode ? CompanyColumn(convention, model.MaxIdentifierLength) : null;
        var map = TableMap.Of(model.Entities);
        var derivedRoots = map.RootsWithDerived(model.Entities);
        var drafts = new List<TableDraft>();
        var softDeleteOff = new List<(string Table, string Column)>();
        // Pass 1: the table of every root and every own-table class. A class of the parent-table mode has none: its columns join pass 2.
        for (var i = 0; i < model.Entities.Count; i++)
        {
            var entity = model.Entities[i];
            if (entity.Hierarchy is { Mode: SpoInheritance.ParentTable })
                continue;
            var company = entity.CompanyOwned ? companyColumn : null;
            // D-135: the class's own schema, else the model's; the table's key is schema.table then.
            var name = QualifiedName.Of(entity.Schema is { } own ? Identifier(own, model.MaxIdentifierLength) : schema,
                TableNameOf(entity, convention, model.MaxIdentifierLength, tablePrefix, requireTablePrefix));
            if (!names.Add(name))
                throw new SpoModelException(SpoModelException.DuplicateTableName, CoreMessages.ModelDuplicateTableName(name));
            var draft = new TableDraft(name, company);
            var (softDelete, versioning) = Effective(entity.BaseObject, baseObject);
            if (!softDelete && entity.HasTypeColumnAlways && entity.Properties.FirstOrDefault(static p => p.Number == BaseFieldNumbers.IsDeleted) is { } deleted)
                softDeleteOff.Add((name, Identifier(PropertyColumns.Of(deleted, entity, baseObject, convention), model.MaxIdentifierLength)));
            var marker = PropertyColumns.DeleteMarkerOf(entity, baseObject) is not null;
            var actorIds = baseObject.ActorIds;
            if (tenant is not null)
            {
                // D-88: the hidden tenant column comes first; it has a reserved field number and no property (D-52).
                draft.ColumnNames.Add(tenant);
                draft.Numbers[BaseFieldNumbers.TenantId] = tenant;
                draft.Columns.Add(new SchemaColumn(tenant, SpoStorageType.Guid, false, formats.Guid));
            }
            if (company is not null)
            {
                // D-156: the hidden company column follows the tenant column; a property with its name is a duplicate column.
                draft.ColumnNames.Add(company);
                draft.Numbers[BaseFieldNumbers.CompanyId] = company;
                draft.Columns.Add(new SchemaColumn(company, SpoStorageType.Guid, false, formats.Guid));
            }
            var isRoot = entity.Hierarchy is null;
            var rootEntity = model.Entities[map.RootEntity[i]];
            var typePending = isRoot && derivedRoots.Contains(entity.Id);
            // Framework fields (reserved numbers) come first, then the type column of a root with derived classes, then the entity's own, each by field number.
            // An own table has only its key besides its own fields: the system columns live on the root row (D-84).
            var ordered = entity.Properties
                .Where(p => isRoot ? IsKept(p.Number, softDelete, versioning, actorIds, marker) : p.Number == IdFieldNumber && p.ClrName == "Id" || IsOwn(entity, p))
                .OrderBy(p => p.Number >= FrameworkFieldNumbers ? 0 : 1).ThenBy(p => p.Number).ToArray();
            foreach (var property in ordered)
            {
                if (typePending && property.Number < FrameworkFieldNumbers)
                {
                    AddTypeColumn(draft, entity, formats, model.MaxIdentifierLength);
                    typePending = false;
                }
                AddProperty(draft, property, property.Number == IdFieldNumber ? rootEntity : entity, name, tenant, convention, formats, baseObject, model.MaxIdentifierLength, defaultCollation, model.ProviderName, forceNullable: false);
            }
            if (typePending)
                AddTypeColumn(draft, entity, formats, model.MaxIdentifierLength);
            // The key of every entity is its Id, field 1000001, stored by its TKey (D-110); there is no other key.
            var keyProperties = ordered.Where(p => p.Number == IdFieldNumber && p.ClrName == "Id").Take(1).ToArray();
            draft.PrimaryKey = keyProperties.Select(p => Identifier(PropertyColumns.Of(p, rootEntity, baseObject, convention), model.MaxIdentifierLength)).ToArray();
            // D-135, card P1.F20.1: the key of the table of a root is generated when the root says so; the key of an own table of a derived class
            // is a copy of it, so it is never generated.
            if (isRoot && entity.KeyGeneratedByDatabase && draft.PrimaryKey.Length > 0)
                MarkGenerated(draft, draft.PrimaryKey[0], keyProperties[0]);
            if (tenant is not null && draft.PrimaryKey.Length > 0)
                draft.PrimaryKey = [tenant, .. draft.PrimaryKey];
            drafts.Add(draft);
        }
        // Pass 2 (D-84): the columns of a parent-table class join the table of the nearest ancestor that has one. They are nullable there:
        // the rows of the other classes of that table have no value for them. Collisions are found by the same column-name check.
        for (var i = 0; i < model.Entities.Count; i++)
        {
            var entity = model.Entities[i];
            if (entity.Hierarchy is not { Mode: SpoInheritance.ParentTable })
                continue;
            var draft = drafts[map.Own[i]];
            foreach (var property in entity.Properties.Where(p => IsOwn(entity, p)).OrderBy(p => p.Number))
                AddProperty(draft, property, entity, draft.Name, tenant, convention, formats, baseObject, model.MaxIdentifierLength, defaultCollation, model.ProviderName, forceNullable: true);
        }
        var tables = new List<SchemaTable>(drafts.Count);
        var columnOfNumber = new List<Dictionary<int, string>>(drafts.Count); // per table: field number -> column name, for the foreign keys
        foreach (var draft in drafts)
        {
            // D-93, card P1.F16.5: the keyed-hash column of each searchable protected column, behind every other column of the table.
            foreach (var searchable in draft.Searchable)
            {
                var hash = Identifier(searchable + SearchSuffix, model.MaxIdentifierLength);
                if (!draft.ColumnNames.Add(hash))
                    throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(draft.Name, hash));
                var source = draft.Columns.Single(column => column.Name == searchable);
                draft.Columns.Add(ParameterField.Copy(new SchemaColumn(hash, SpoStorageType.Binary, true, formats.Guid)
                    { MaxLength = SearchHashLength, SearchOf = searchable }, source, activating: true));
            }
            if (draft.Columns.Count > model.MaxParameters)
                throw new SpoModelException(SpoModelException.TooManyColumns, CoreMessages.ModelTooManyColumns(draft.Name, model.MaxParameters));
            // D-156: the target of references to a company-owned table; the key alone stays the primary key.
            IReadOnlyList<string>[] uniqueKeys = draft.Company is not null && draft.PrimaryKey.Length > 0 ? [[.. draft.PrimaryKey[..^1], draft.Company, draft.PrimaryKey[^1]]] : [];
            tables.Add(new SchemaTable(draft.Name, draft.Columns, draft.PrimaryKey) { TenantColumn = tenant, CompanyColumn = draft.Company, CompanyMode = companyMode, UniqueKeys = uniqueKeys });
            columnOfNumber.Add(draft.Numbers);
        }
        var all = WithConstraints(model, tables, columnOfNumber, tenant, map, omittedForeignKeys);
        links = LinkTables(model, all, names, convention, tablePrefix, tenant, map, schema);
        all.AddRange(links.Select(static link => link.Table));
        return new SchemaModel(all) { TenantColumn = tenant, CompanyColumn = companyColumn, SoftDeleteOff = softDeleteOff };
    }

    // One table under construction: the columns of its own class and, in pass 2, those of the parent-table classes stored in it.
    private sealed class TableDraft(string name, string? company)
    {
        public string Name { get; } = name;
        public string? Company { get; } = company;
        public List<SchemaColumn> Columns { get; } = [];
        public HashSet<string> ColumnNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> Numbers { get; } = [];
        // The protected columns that are searchable, in column order: each gets a hidden hash column behind all others (card P1.F16.5).
        public List<string> Searchable { get; } = [];
        public string[] PrimaryKey { get; set; } = [];
    }

    /// <summary>Which table holds each entity (D-84, card P1.F2b.2); in a model without derived classes entity <c>i</c> has table <c>i</c>.</summary>
    internal sealed class TableMap
    {
        private TableMap(int[] own, int[] root, int[] rootEntity)
        {
            Own = own;
            Root = root;
            RootEntity = rootEntity;
        }

        /// <summary>Per entity: the table its own fields are stored in. A root and an own-table class have a table of their own, in model order; a parent-table class uses the table of the nearest ancestor that has one.</summary>
        public int[] Own { get; }

        /// <summary>Per entity: the table of the root of its hierarchy, which every reference to the entity points at.</summary>
        public int[] Root { get; }

        /// <summary>Per entity: the index of the entity of its root.</summary>
        public int[] RootEntity { get; }

        public static TableMap Of(IReadOnlyList<EntityMetadata> entities)
        {
            var count = entities.Count;
            var index = new Dictionary<EntityId, int>(count);
            var own = new int[count];
            var next = 0;
            for (var i = 0; i < count; i++)
            {
                index[entities[i].Id] = i;
                own[i] = entities[i].Hierarchy is { Mode: SpoInheritance.ParentTable } ? -1 : next++;
            }
            var root = new int[count];
            var rootEntity = new int[count];
            for (var i = 0; i < count; i++)
            {
                var hierarchy = entities[i].Hierarchy;
                if (hierarchy is null)
                {
                    rootEntity[i] = i;
                    continue;
                }
                // The model refuses a missing parent or root (CompiledModel); a map of a model that was not checked fails the same way.
                if (!index.TryGetValue(hierarchy.RootId, out rootEntity[i]))
                    throw new SpoModelException(SpoModelException.HierarchyIncomplete, CoreMessages.ModelHierarchyIncomplete(entities[i].ClrName, "its root"));
                // TableId names the nearest ancestor that has a table, so it is never a parent-table class itself.
                if (own[i] < 0)
                    own[i] = index.TryGetValue(hierarchy.TableId, out var table) && entities[table].Hierarchy is not { Mode: SpoInheritance.ParentTable } ? own[table]
                        : throw new SpoModelException(SpoModelException.HierarchyIncomplete,
                            CoreMessages.ModelHierarchyIncomplete(entities[i].ClrName, "the class that holds its table"));
            }
            for (var i = 0; i < count; i++)
                root[i] = own[rootEntity[i]];
            return new TableMap(own, root, rootEntity);
        }

        /// <summary>The roots that have at least one derived class in the model: only their tables get the type column.</summary>
        public HashSet<EntityId> RootsWithDerived(IReadOnlyList<EntityMetadata> entities) =>
            [.. entities.Where(static e => e.Hierarchy is not null).Select(static e => e.Hierarchy!.RootId),
                .. entities.Where(static e => e.HasTypeColumnAlways).Select(static e => e.Id),
                // Card P1.F20.7: a root with a legacy type column reads and writes it also before it has a derived class.
                .. entities.Where(static e => e.Hierarchy is null && e.LegacyTypeColumn is not null).Select(static e => e.Id)];

    }

    // Only an int or a long key can be generated; the generator refuses any other (SPO0182), so this is for hand-written metadata.
    private static void MarkGenerated(TableDraft draft, string column, PropertyMetadata key)
    {
        var at = draft.Columns.FindIndex(c => c.Name == column);
        var stored = draft.Columns[at];
        if (stored.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64))
            Unsupported(key);
        draft.Columns[at] = ParameterField.Copy(stored with { IsGenerated = true }, stored, activating: true);
    }

    // The property is declared by this class, not by one of its parents or base classes.
    internal static bool IsOwn(EntityMetadata entity, PropertyMetadata property) =>
        entity.Hierarchy is not { } hierarchy || !hierarchy.ParentFieldNumbers.Contains(property.Number);

    // D-84: the type column holds the entity ID of the concrete class; not null, indexed (the index joins the table's indexes in WithConstraints).
    private static void AddTypeColumn(TableDraft draft, EntityMetadata root, SpoStorageFormats formats, int maxLength)
    {
        if (root.LegacyTypeColumn is { } legacy)
        {
            AddLegacyTypeColumn(draft, legacy, maxLength);
            return;
        }
        draft.ColumnNames.Add(TypeColumn);
        draft.Numbers[BaseFieldNumbers.SpoType] = TypeColumn;
        draft.Columns.Add(new SchemaColumn(TypeColumn, SpoStorageType.Guid, false, formats.Guid));
    }

    // Card P1.F20.7: the application's own integer column; nullable, since a row written before the first derived class holds NULL, and with no
    // index of FrankenSPO's. The four names are checked here, whether the attribute or hand-written metadata gave them.
    private static void AddLegacyTypeColumn(TableDraft draft, SpoLegacyTypeColumn legacy, int maxLength)
    {
        var column = Identifier(legacy.Column, maxLength);
        Identifier(legacy.TypeTable, maxLength);
        var (id, name) = (Identifier(legacy.IdColumn, maxLength), Identifier(legacy.NameColumn, maxLength));
        if (string.Equals(id, name, StringComparison.OrdinalIgnoreCase))
            throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(legacy.TypeTable, name));
        if (!draft.ColumnNames.Add(column))
            throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(draft.Name, column));
        draft.Columns.Add(new SchemaColumn(column, SpoStorageType.Int32, true) { IsLegacyType = true });
    }

    /// <summary>The name of the type column of a root table that has derived classes (D-84); fixed, like the name of the migration history table.</summary>
    internal const string TypeColumn = "spo_type";

    /// <summary>What the hidden hash column of a searchable protected column adds to the column's name (D-93, card P1.F16.5).</summary>
    internal const string SearchSuffix = "__h";

    /// <summary>The length of the keyed hash of a searchable value: HMAC-SHA256.</summary>
    internal const int SearchHashLength = 32;

    private static void AddProperty(TableDraft draft, PropertyMetadata property, EntityMetadata entity, string tableName, string? tenant, SpoNamingConvention convention,
        SpoStorageFormats formats, SpoBaseObjectOptions baseObject, int maxLength, (string Name, bool IgnoreCase)? defaultCollation, string providerName, bool forceNullable)
    {
        // Card P1.F2b.11: a complex value type has no column of its own; each member has one, nullable throughout when the property is.
        if (property.ValueType is not null)
        {
            foreach (var (member, number, name) in PropertyColumns.MembersOf(property, entity, baseObject, convention))
                AddColumn(draft, member, number, Identifier(name, maxLength), property, entity, tableName, tenant, formats, baseObject, defaultCollation, providerName, forceNullable || property.IsNullable);
            return;
        }
        AddColumn(draft, property, property.Number, Identifier(PropertyColumns.Of(property, entity, baseObject, convention), maxLength), property, entity, tableName, tenant,
            formats, baseObject, defaultCollation, providerName, forceNullable);
    }

    // One column of a table: of a property, or of a member of the complex value type that the property <paramref name="owner"/> holds.
    private static void AddColumn(TableDraft draft, PropertyMetadata property, int number, string column, PropertyMetadata owner, EntityMetadata entity, string tableName,
        string? tenant, SpoStorageFormats formats, SpoBaseObjectOptions baseObject, (string Name, bool IgnoreCase)? defaultCollation, string providerName, bool forceNullable)
    {
        if (tenant is not null && string.Equals(column, tenant, StringComparison.OrdinalIgnoreCase))
            throw new SpoModelException(SpoModelException.TenantColumnReserved, CoreMessages.ModelTenantColumnReserved(entity.ClrName, owner.ClrName, tenant));
        if (!draft.ColumnNames.Add(column))
            throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(tableName, column));
        var enumFormat = property.EnumUnderlyingType is null ? SpoEnumFormat.Integer : property.EnumFormat ?? formats.Enum;
        draft.Numbers[number] = column;
        // D-93, card P1.F16.4: whatever the C# type, a protected value is stored as the bytes of its ciphertext, so the column is the provider's binary
        // type and carries none of the type's formats, sizes or collation.
        if (property.IsProtected)
        {
            draft.Columns.Add(ParameterField.Link(new SchemaColumn(column, SpoStorageType.Binary, forceNullable || property.IsNullable, formats.Guid),
                property, owner, entity));
            if (property.Protection is { Searchable: true })
                draft.Searchable.Add(column);
            return;
        }
        // D-135: the column of a legacy delete marker is a nullable integer, whatever the property (the bool IsDeleted) says.
        if (number == BaseFieldNumbers.IsDeleted && PropertyColumns.DeleteMarkerOf(entity, baseObject) is not null)
        {
            draft.Columns.Add(ParameterField.Link(new SchemaColumn(column, SpoStorageType.Int32, true) { IsDeleteMarker = true }, property, owner, entity));
            return;
        }
        // D-135: so is the column of a legacy lock counter, whose property is the long Version.
        if (number == BaseFieldNumbers.Version && PropertyColumns.LockCounterOf(entity, baseObject) is not null)
        {
            draft.Columns.Add(ParameterField.Link(new SchemaColumn(column, SpoStorageType.Int32, true) { IsLockCounter = true }, property, owner, entity));
            return;
        }
        var storageType = StorageTypeOf(property);
        // D-92, D-135, card P1.F20.4: the other application's inserts name no audit column, so on a legacy-mapped class the two times,
        // the only ones that are not nullable already, are nullable too.
        var legacyAuditTime = number is BaseFieldNumbers.CreatedAt or BaseFieldNumbers.ModifiedAt && PropertyColumns.IsLegacyMapped(entity, baseObject);
        var declaredCollation = ValidCollation(property);
        var effectiveDefault = property.ClrType == typeof(string) && property.ReferencedType is null && property.EnumUnderlyingType is null
            ? defaultCollation
            : null;
        draft.Columns.Add(ParameterField.Link(new SchemaColumn(column, storageType, legacyAuditTime || forceNullable || property.IsNullable, formats.Guid, formats.DateTimeOffset,
            formats.DateTime, enumFormat, enumFormat.IsText() ? StoredEnumNames(property, enumFormat) : null)
        {
            DecimalFormat = storageType == SpoStorageType.Decimal ? DecimalFormatOf(formats, property, entity) : SpoDecimalFormat.Text,
            NativeDecimal = storageType == SpoStorageType.Decimal && formats.NativeDecimals,
            Precision = storageType == SpoStorageType.Decimal ? property.Precision : null,
            Scale = storageType == SpoStorageType.Decimal ? property.Scale : null,
            // D-130: a declared length bounds a text column; an enum stored as text and a Guid stored as text have none.
            // The audit "by" columns are text of at most 250 characters (P1.F2.11) and say so through the same field.
            MaxLength = storageType != SpoStorageType.String || property.EnumUnderlyingType is not null ? null
                : property.Number is BaseFieldNumbers.CreatedBy or BaseFieldNumbers.ModifiedBy or BaseFieldNumbers.DeletedBy ? ByLength
                : ValidLength(property, entity),
            // D-154: a collation orders text; the provider check and the name check come after the tables are built (CollationCheck).
            Collation = declaredCollation ?? effectiveDefault?.Name,
            CollationIgnoresCase = declaredCollation is not null ? property.CollationIgnoresCase : effectiveDefault?.IgnoreCase ?? false,
            IsLegacyAuditTime = legacyAuditTime,
            IsDatabaseFilled = property.DatabaseValue is not null,
            DeclaredDefault = property.ColumnDefault,
            DefaultExpression = property.ColumnDefault?.ForProvider(providerName)?.Trim(),
            AcceptsExistingType = (!BaseFieldNumbers.IsSystem(number) || number == BaseFieldNumbers.Id)
                && property.EnumUnderlyingType is null
                && (property.ReferencedType is not null || property.ClrType != typeof(short) && property.ClrType != typeof(byte)),
        }, property, owner, entity));
    }

    // The columns a reference to the table refers to: the unique key ([tenant,] company, key) of a company-owned table, else its primary key.
    private static IReadOnlyList<string> ReferenceTarget(SchemaTable table) => table.CompanyColumn is null ? table.PrimaryKey : table.UniqueKeys[0];

    // The columns every index of the table but a foreign key's leads with: the tenant column, then the company column of a company-owned table.
    private static string[] LeadOf(SchemaTable table) =>
        [.. table.TenantColumn is { } tenant ? [tenant] : Array.Empty<string>(), .. table.CompanyColumn is { } company ? [company] : Array.Empty<string>()];

    // D-83: two collections with one association name, one on each class, are many-to-many and get a link table: named from the
    // model prefix and the association name, two columns with the Ids of both ends, the pair as primary key, one foreign key per
    // column, and an index on the second column (the key covers the first). Sorted by association name, behind the entity tables.
    // D-88: in tenant mode the link table starts with the tenant column, which both foreign keys share; the key and the index lead with it.
    private static List<SchemaLink> LinkTables(CompiledModel model, List<SchemaTable> allTables, HashSet<string> names, SpoNamingConvention convention, string? tablePrefix,
        string? tenant, TableMap map, string? schema)
    {
        var keyCount = tenant is null ? 1 : 2;
        // A reference or link points at the table of the root of the hierarchy (D-84): the table of a class that stores only its own fields has no row for the others.
        var tables = map.Root.Select(t => allTables[t]).ToList();
        var links = new List<SchemaLink>();
        var indexOf = new Dictionary<EntityId, int>();
        for (var i = 0; i < model.Entities.Count; i++)
            indexOf[model.Entities[i].Id] = i;
        var byId = model.Entities.ToDictionary(static e => e.Id);
        for (var i = 0; i < model.Entities.Count; i++)
        {
            foreach (var end in model.Entities[i].Associations)
            {
                // Each pair once, from the end whose class sorts first. An association of a class with itself has no link table. A
                // parent's end is the parent's (D-84).
                if (HierarchyEnds.IsInherited(model.Entities[i], end, byId) || end.Kind != AssociationKind.Collection || end.ForeignKeyFieldNumbers.Count != 0
                    || !indexOf.TryGetValue(end.TargetEntityId, out var j) || j == i
                    || string.CompareOrdinal(model.Entities[i].ClrName, model.Entities[j].ClrName) >= 0)
                    continue;
                var (first, second) = (model.Entities[i], model.Entities[j]);
                var other = second.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Collection && a.ForeignKeyFieldNumbers.Count == 0
                    && a.AssociationName == end.AssociationName && a.TargetEntityId == first.Id);
                // D-157: a link between a company-owned class and a shared one is refused at activation (SPO1157).
                if (other is null || tables[i].PrimaryKey.Count != keyCount || tables[j].PrimaryKey.Count != keyCount
                    || (tables[i].CompanyColumn is null) != (tables[j].CompanyColumn is null))
                    continue;

                // The prefix of the classes when they share one, so a module's link table carries the module's prefix.
                var shared = first.TableName is null && second.TableName is null && first.TablePrefix == second.TablePrefix ? first.TablePrefix : null;
                // D-135: a link table is no class: it lives in the model's schema.
                var name = QualifiedName.Of(schema, Identifier((tablePrefix ?? string.Empty) + (shared ?? string.Empty) + NameConversion.Apply(LinkName(end.AssociationName), convention), model.MaxIdentifierLength));
                if (!names.Add(name))
                    throw new SpoModelException(SpoModelException.DuplicateTableName, CoreMessages.ModelDuplicateTableName(name));
                var firstColumn = Identifier(NameConversion.Apply(ShortName(first), convention), model.MaxIdentifierLength);
                var secondColumn = Identifier(NameConversion.Apply(ShortName(second), convention), model.MaxIdentifierLength);
                if (string.Equals(firstColumn, secondColumn, StringComparison.OrdinalIgnoreCase))
                    throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(name, firstColumn));
                if (tenant is not null && (string.Equals(firstColumn, tenant, StringComparison.OrdinalIgnoreCase) || string.Equals(secondColumn, tenant, StringComparison.OrdinalIgnoreCase)))
                    throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(name, tenant));
                var company = tables[i].CompanyColumn;
                if (company is not null && (string.Equals(firstColumn, company, StringComparison.OrdinalIgnoreCase) || string.Equals(secondColumn, company, StringComparison.OrdinalIgnoreCase)))
                    throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(name, company));
                var (firstKey, secondKey) = (KeyColumn(tables[i]), KeyColumn(tables[j]));
                // D-156: a link between two company-owned classes has one company column, shared by both foreign keys, so both ends are
                // rows of one company.
                var lead = LeadOf(tables[i]);
                var hidden = lead.Select(column => tables[i].Columns.First(c => c.Name == column));
                var table = new SchemaTable(name,
                    [.. hidden, ParameterField.Copy(firstKey with { Name = firstColumn, IsNullable = false, IsGenerated = false }, firstKey, activating: true),
                        ParameterField.Copy(secondKey with { Name = secondColumn, IsNullable = false, IsGenerated = false }, secondKey, activating: true)],
                    [.. lead, firstColumn, secondColumn])
                {
                    TenantColumn = tenant,
                    CompanyColumn = company,
                    CompanyMode = tables[i].CompanyMode,
                    IsGeneratedLinkTable = true,
                    ForeignKeys =
                    [
                        new SchemaForeignKey([.. lead, firstColumn], tables[i].Name, ReferenceTarget(tables[i])) { Name = SchemaNames.ForeignKey(name, [.. lead, firstColumn], model.MaxIdentifierLength) },
                        new SchemaForeignKey([.. lead, secondColumn], tables[j].Name, ReferenceTarget(tables[j])) { Name = SchemaNames.ForeignKey(name, [.. lead, secondColumn], model.MaxIdentifierLength) },
                    ],
                    Indexes = [new SchemaIndex(SchemaNames.Index(name, [.. lead, secondColumn], model.MaxIdentifierLength), [.. lead, secondColumn])],
                };
                links.Add(new SchemaLink(end.AssociationName, table, first, end, firstColumn, second, other, secondColumn));
            }
        }
        links.Sort(static (a, b) => string.CompareOrdinal(a.AssociationName, b.AssociationName));
        return links;
    }

    // The entity's own key column: the last column of the primary key (the first one in tenant mode is the tenant column).
    private static SchemaColumn KeyColumn(SchemaTable table) => table.Columns.First(c => c.Name == table.PrimaryKey[^1]);

    private static string ShortName(EntityMetadata entity) => entity.ClrName[(entity.ClrName.LastIndexOf('.') + 1)..];

    // The association name as a name: letters, digits and underscores stay, anything else goes and starts a new word.
    private static string LinkName(string associationName)
    {
        var name = new System.Text.StringBuilder(associationName.Length);
        var upper = false;
        foreach (var c in associationName)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_')
            {
                name.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
            {
                upper = name.Length > 0;
            }
        }
        return name.ToString();
    }

    // D-63: a created table declares one FOREIGN KEY per reference, without ON DELETE.
    // D-83: every reference column gets an index, so the rows that refer to a target (a collection, the delete guard) are found
    // without a scan. The index of a one-to-one reference is unique; on a class with soft delete it covers only the rows that are
    // not soft-deleted, so a soft-deleted dependent does not block a new one (D-130).
    // A reference whose target is not in the model, or whose key does not line up, declares nothing: it could not be loaded either.
    // D-88: in tenant mode a foreign key is (tenant, ref) -> (tenant, key), so the database refuses a reference to another tenant's row,
    // and every index leads with the tenant column: a key or a number is unique per tenant, and every statement filters by tenant first.
    // D-156: a foreign key to a company-owned table is ([tenant,] company, ref) -> its unique key ([tenant,] company, key); every other
    // index of a company-owned table leads with ([tenant,] company), so a declared unique value or a number is unique per company.
    private static List<SchemaTable> WithConstraints(CompiledModel model, List<SchemaTable> tables, List<Dictionary<int, string>> columnOfNumber,
        string? tenant, TableMap map, List<(string Table, SchemaForeignKey Key)>? omittedForeignKeys)
    {
        string[] tenantLead = tenant is null ? [] : [tenant];
        var indexOf = new Dictionary<EntityId, int>();
        for (var i = 0; i < model.Entities.Count; i++)
            indexOf[model.Entities[i].Id] = i;

        var byId = model.Entities.ToDictionary(static e => e.Id);
        var indexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foreignKeys = tables.Select(static _ => new List<SchemaForeignKey>()).ToArray();
        var lengths = new Dictionary<string, int>?[tables.Count];
        var indexes = tables.Select(static _ => new List<SchemaIndex>()).ToArray();
        // The default indexes of plain references (card P1.F8.7); one that a declared index covers is dropped again below.
        var referenceIndexes = tables.Select(static _ => new List<SchemaIndex>()).ToArray();
        for (var t = 0; t < tables.Count; t++)
        {
            // The unique key is created with the table under the name of the convention; an index of the same name would collide with it.
            foreach (var unique in tables[t].UniqueKeys)
            {
                var uniqueName = SchemaNames.Index(tables[t].Name, unique, model.MaxIdentifierLength, unique: true);
                if (!indexNames.Add(uniqueName))
                    throw new SpoModelException(SpoModelException.DuplicateIndexName, CoreMessages.ModelDuplicateIndexName(uniqueName, tables[t].Name));
            }
            // D-84: the type column of a root table that has derived classes is indexed.
            if (columnOfNumber[t].TryGetValue(BaseFieldNumbers.SpoType, out var typeColumn))
            {
                var lead = LeadOf(tables[t]);
                string[] typeIndexColumns = [.. lead, typeColumn];
                indexes[t].Add(new SchemaIndex(SchemaNames.Index(tables[t].Name, typeIndexColumns, model.MaxIdentifierLength), typeIndexColumns));
            }
        }
        // One pass per entity: a parent-table class adds its references and indexes to the table it shares with its ancestors.
        for (var i = 0; i < model.Entities.Count; i++)
        {
            var t = map.Own[i];
            var table = tables[t];
            var lead = LeadOf(table);
            var live = !columnOfNumber[t].TryGetValue(BaseFieldNumbers.IsDeleted, out var isDeleted) ? null
                : table.Columns.First(c => c.Name == isDeleted).IsDeleteMarker ? SchemaIndexCondition.IsNull(isDeleted) : SchemaIndexCondition.Equal(isDeleted, false);
            foreach (var association in model.Entities[i].Associations.Where(a => a.Kind == AssociationKind.Reference))
            {
                // A parent's reference is declared once, with the parent's table (D-84).
                if (HierarchyEnds.IsInherited(model.Entities[i], association, byId))
                    continue;
                if (!indexOf.TryGetValue(association.TargetEntityId, out var targetEntity)
                    || association.ForeignKeyFieldNumbers.Any(n => !columnOfNumber[t].ContainsKey(n)))
                    continue;
                // A reference to a class in a hierarchy points at the table of its root (D-84).
                var target = map.Root[targetEntity];
                // A reference from a shared class to a company-owned one is refused at activation (SPO1156); it declares nothing here.
                var targetCompany = tables[target].CompanyColumn;
                var ownCompany = table.CompanyColumn;
                if (targetCompany is not null && ownCompany is null)
                    continue;
                var referenced = ReferenceTarget(tables[target]);
                string[] columns = [.. tenantLead, .. targetCompany is null || ownCompany is null ? Array.Empty<string>() : [ownCompany],
                    .. association.ForeignKeyFieldNumbers.Select(n => columnOfNumber[t][n])];
                if (referenced.Count != columns.Length)
                    continue;
                if (association.HasForeignKeyConstraint || omittedForeignKeys is not null)
                {
                    var key = new SchemaForeignKey(columns, tables[target].Name, referenced)
                    {
                        Name = SchemaNames.ForeignKey(table.Name, columns, model.MaxIdentifierLength),
                    };
                    if (association.HasForeignKeyConstraint)
                        foreignKeys[t].Add(key);
                    else
                        omittedForeignKeys!.Add((table.Name, key));
                }
                // D-130: a reference column holds the target's key, so it has the key's declared length.
                for (var c = 0; c < columns.Length; c++)
                {
                    var keyColumn = tables[target].Columns.First(k => k.Name == referenced[c]);
                    if (keyColumn.StorageType == SpoStorageType.String && keyColumn.MaxLength is { } keyLength)
                        (lengths[t] ??= new Dictionary<string, int>(StringComparer.Ordinal))[columns[c]] = keyLength;
                }
                // The index of a one-to-one reference is unique per company on a company-owned table (D-156); a plain one has the foreign key's columns.
                string[] indexColumns = association.IsUnique && ownCompany is not null && targetCompany is null
                    ? [.. lead, .. columns[tenantLead.Length..]]
                    : columns;
                var name = SchemaNames.Index(table.Name, indexColumns, model.MaxIdentifierLength, association.IsUnique);
                // Two references on the same columns share one index.
                // Card P1.F8.7: [SpoAssociation(Index = false)] leaves out the plain index; the index of a one-to-one reference is its constraint and stays.
                if (!association.IsUnique && !association.HasIndex)
                    continue;
                if (indexes[t].TrueForAll(index => index.Name != name))
                {
                    var referenceIndex = new SchemaIndex(name, indexColumns, association.IsUnique, association.IsUnique ? live : null);
                    indexes[t].Add(referenceIndex);
                    if (!association.IsUnique)
                        referenceIndexes[t].Add(referenceIndex);
                }
            }
            AddDeclaredIndexes(model, model.Entities[i], table, columnOfNumber[t], live, indexes[t], lead);
            AddSequentialIndexes(model, model.Entities[i], table, columnOfNumber[t], indexes[t], lead);
            DropCoveredReferenceIndexes(indexes[t], referenceIndexes[t]);
            // D-84: an own table's id is a foreign key to the id of the nearest ancestor that has a table; no ON DELETE, like every foreign key.
            // Card P1.F2b.10: in tenant mode it is (tenant, id), and an own table of a company-owned class refers with ([tenant,] company, id) to
            // the parent's unique key, so the database refuses an own-table row of another tenant's or another company's object.
            if (model.Entities[i].Hierarchy is { Mode: SpoInheritance.OwnTable } own)
            {
                var parent = map.Own[indexOf[own.ParentId]];
                var (idColumn, parentId) = (table.PrimaryKey[^1], tables[parent].PrimaryKey[^1]);
                string[] ownColumns = [.. lead, idColumn];
                foreignKeys[t].Add(new SchemaForeignKey(ownColumns, tables[parent].Name, ReferenceTarget(tables[parent]))
                {
                    Name = SchemaNames.ForeignKey(table.Name, ownColumns, model.MaxIdentifierLength),
                });
                // The own table's id has the parent's declared length, like any column that holds a key.
                var parentKey = tables[parent].Columns.First(k => k.Name == parentId);
                if (parentKey.StorageType == SpoStorageType.String && parentKey.MaxLength is { } parentLength)
                    (lengths[t] ??= new Dictionary<string, int>(StringComparer.Ordinal))[idColumn] = parentLength;
            }
        }
        var result = new List<SchemaTable>(tables.Count);
        for (var t = 0; t < tables.Count; t++)
        {
            foreach (var index in indexes[t])
            {
                // An index name is unique in the database schema, not only in its table (D-135: per named schema).
                if (!indexNames.Add(QualifiedName.Of(tables[t].Schema, index.Name)))
                    throw new SpoModelException(SpoModelException.DuplicateIndexName, CoreMessages.ModelDuplicateIndexName(index.Name, tables[t].Name));
            }
            var length = lengths[t];
            result.Add(foreignKeys[t].Count == 0 && indexes[t].Count == 0 && lengths[t] is null
                ? tables[t]
                : new SchemaTable(tables[t].Name,
                    length is null ? tables[t].Columns : tables[t].Columns.Select(c => length.TryGetValue(c.Name, out var l) ? ParameterField.Copy(c with { MaxLength = l }, c, activating: true) : c),
                    tables[t].PrimaryKey)
                {
                    ForeignKeys = foreignKeys[t],
                    Indexes = indexes[t],
                    TenantColumn = tables[t].TenantColumn,
                    CompanyColumn = tables[t].CompanyColumn,
                    CompanyMode = tables[t].CompanyMode,
                    UniqueKeys = tables[t].UniqueKeys,
                });
        }
        return result;
    }

    // Card P1.F8.7: the default index of a reference is left out when another index of the table, not conditional, starts with exactly
    // its columns (a declared index (reference, code), or a unique index on the same columns): a second index would only cost writes.
    // A conditional index (NotDeleted, NotNull) does not cover it: the checks before a delete also look at rows the condition leaves out.
    private static void DropCoveredReferenceIndexes(List<SchemaIndex> indexes, List<SchemaIndex> referenceIndexes)
    {
        foreach (var plain in referenceIndexes)
            if (indexes.Any(other => !ReferenceEquals(other, plain) && !referenceIndexes.Contains(other) && other.Condition is null
                    && other.Columns.Count >= plain.Columns.Count && other.Columns.Take(plain.Columns.Count).SequenceEqual(plain.Columns, StringComparer.OrdinalIgnoreCase)))
                indexes.Remove(plain);
    }

    // D-130: the indexes a class declares with [SpoIndex], after the indexes of its references. A declared index that is the index
    // of a reference (same name and shape) is that index, not a second one.
    private static void AddDeclaredIndexes(CompiledModel model, EntityMetadata entity, SchemaTable table, Dictionary<int, string> columnOfNumber,
        SchemaIndexCondition? live, List<SchemaIndex> indexes, string[] lead)
    {
        foreach (var declared in entity.Indexes)
        {
            var columns = new List<string>(lead.Length + declared.FieldNumbers.Count);
            columns.AddRange(lead);
            foreach (var number in declared.FieldNumbers)
            {
                if (!columnOfNumber.TryGetValue(number, out var column))
                    throw new SpoModelException(SpoModelException.IndexPropertyWithoutColumn, CoreMessages.ModelIndexPropertyWithoutColumn(entity.ClrName, number));
                // D-93, card P1.F16.5: an index on a searchable protected field is an index on its keyed hash, never on the ciphertext.
                if (entity.Properties.FirstOrDefault(p => p.Number == number) is { Protection.Searchable: true }
                    && table.Columns.FirstOrDefault(c => string.Equals(c.SearchOf, column, StringComparison.Ordinal)) is { } hash)
                    column = hash.Name;
                columns.Add(column);
            }
            var name = declared.Name is null
                ? SchemaNames.Index(table.Name, columns, model.MaxIdentifierLength, declared.IsUnique)
                : Identifier(declared.Name, model.MaxIdentifierLength);
            SchemaIndexCondition? condition = null;
            switch (declared.Condition)
            {
                case SpoIndexCondition.NotDeleted:
                    condition = live ?? throw new SpoModelException(SpoModelException.IndexNotDeletedWithoutSoftDelete,
                        CoreMessages.ModelIndexNotDeletedWithoutSoftDelete(entity.ClrName, name));
                    break;
                case SpoIndexCondition.NotNull:
                    // A column that cannot be null needs no term; without a nullable column the index covers every row.
                    foreach (var column in columns.Where(c => table.Columns.First(t => t.Name == c).IsNullable))
                        condition = condition is null ? SchemaIndexCondition.NotNull(column) : condition.And(SchemaIndexCondition.NotNull(column));
                    break;
            }
            var index = new SchemaIndex(name, columns, declared.IsUnique, condition);
            var same = indexes.Find(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));
            if (same is null)
                indexes.Add(index);
            else if (same.IsUnique != index.IsUnique || !same.Columns.SequenceEqual(index.Columns) || !Equals(same.Condition, index.Condition))
                throw new SpoModelException(SpoModelException.DuplicateIndexName, CoreMessages.ModelDuplicateIndexName(name, table.Name));
        }
    }

    // D-87: per sequential property a unique index on (series columns…, number) over the rows whose number is set (not null and
    // not 0), so a number is never used twice in a series. Soft-deleted rows stay in it: their numbers are not given out again.
    private static void AddSequentialIndexes(CompiledModel model, EntityMetadata entity, SchemaTable table, Dictionary<int, string> columnOfNumber, List<SchemaIndex> indexes,
        string[] lead)
    {
        foreach (var property in entity.Properties.Where(p => IsOwn(entity, p)))
        {
            if (property.Sequential is not { } sequential)
                continue;
            var columns = new List<string>(lead.Length + sequential.SeriesFieldNumbers.Count + 1);
            columns.AddRange(lead);
            foreach (var number in sequential.SeriesFieldNumbers.Append(property.Number))
            {
                if (!columnOfNumber.TryGetValue(number, out var column))
                    throw new SpoModelException(SpoModelException.IndexPropertyWithoutColumn, CoreMessages.ModelIndexPropertyWithoutColumn(entity.ClrName, number));
                columns.Add(column);
            }
            var numberColumn = columns[^1];
            var set = SchemaIndexCondition.NotEqual(numberColumn, 0);
            if (property.IsNullable)
                set = SchemaIndexCondition.NotNull(numberColumn).And(set);
            var name = SchemaNames.Index(table.Name, columns, model.MaxIdentifierLength, unique: true);
            // A declared index with the same name and another shape was already refused as a duplicate by its own rule; here the
            // name is free unless the class declares exactly this index too.
            var same = indexes.Find(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));
            if (same is null)
                indexes.Add(new SchemaIndex(name, columns, isUnique: true, set));
            else if (!same.IsUnique || !same.Columns.SequenceEqual(columns) || !Equals(same.Condition, set))
                throw new SpoModelException(SpoModelException.DuplicateIndexName, CoreMessages.ModelDuplicateIndexName(name, table.Name));
        }
    }

    // A collation only means something on a text property; a reference stores a key and an enum stored as text is not ordered as text.
    private static string? ValidCollation(PropertyMetadata property)
    {
        if (property.Collation is not { } name)
            return null;
        if (property.ClrType != typeof(string) || property.EnumUnderlyingType is not null || property.ReferencedType is not null)
            throw new SpoModelException(SpoModelException.UnsupportedStorageType, CoreMessages.ModelUnsupportedStorageType(property.ClrName));
        return name;
    }

    // Hand-written metadata can declare a length the generator would have refused.
    private static int? ValidLength(PropertyMetadata property, EntityMetadata entity)
    {
        if (property.MaxLength is not { } length)
            return null;
        if (property.ClrType != typeof(string) || length is < 1 or > SpoMaxLengthAttribute.Maximum)
            throw new SpoModelException(SpoModelException.UnsupportedStorageType, CoreMessages.ModelUnsupportedStorageType(property.ClrName));
        return length;
    }

    // D-67: a scaled integer needs the declared size, and 18 digits are what a 64-bit integer holds for certain. Every provider checks it, so a
    // model that works on one provider does not fail on another.
    private static SpoDecimalFormat DecimalFormatOf(SpoStorageFormats formats, PropertyMetadata property, EntityMetadata entity)
    {
        // Hand-written metadata can declare a size the generator would have refused; a half or impossible size is not guessed at.
        if (property.Precision.HasValue != property.Scale.HasValue
            || (property.Precision is { } p && property.Scale is { } sc && (p is < 1 or > 29 || sc < 0 || sc > p || sc > 28)))
            throw new SpoModelException(SpoModelException.UnsupportedStorageType, CoreMessages.ModelUnsupportedStorageType(property.ClrName));
        if (formats.Decimal == SpoDecimalFormat.ScaledInteger && property.Precision is not (>= 1 and <= 18))
            throw new SpoModelException(SpoModelException.DecimalScaledIntegerNeedsPrecision,
                CoreMessages.ModelDecimalScaledIntegerNeedsPrecision(entity.ClrName, property.ClrName));
        return formats.Decimal;
    }

    // Stored names are the member names with a lower-case first letter (D-50). Two members that would store the same name fail the model.
    internal static IReadOnlyList<SpoEnumMember> StoredEnumNames(PropertyMetadata property, SpoEnumFormat format)
    {
        var members = property.EnumMembers ?? Array.Empty<SpoEnumMember>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var stored = new List<SpoEnumMember>(members.Count);
        foreach (var member in members)
        {
            // TY-03: a Pascal-case name is the declared name; a camel-case name has a lower-case first letter.
            var name = format == SpoEnumFormat.TextPascalCase ? member.Name : char.ToLowerInvariant(member.Name[0]) + member.Name[1..];
            if (!names.Add(name))
                throw new SpoModelException(SpoModelException.EnumNameCollision, CoreMessages.ModelEnumNameCollision(property.ClrType.Name, name));
            stored.Add(member with { Name = name });
        }
        return stored;
    }

    // D-52, D-77: a switched-off feature's columns leave the schema, so creation and CheckOnly never see them.
    // A lite entity (D-110) has none of these fields, so neither switch can add a column to it.
    private static bool IsKept(int number, bool softDelete, bool versioning, bool actorIds, bool marker) => number switch
    {
        // D-135: a legacy marker is the one soft-delete column; when and by whom the row was deleted is not stored.
        BaseFieldNumbers.DeletedAt or BaseFieldNumbers.DeletedBy or BaseFieldNumbers.DeletedById when marker => false,
        BaseFieldNumbers.IsDeleted or BaseFieldNumbers.DeletedAt or BaseFieldNumbers.DeletedBy => softDelete,
        // Card P1.F14.2: the Guid id columns exist only with built-in security (D-88, D-177); the deleting user's only with soft delete.
        BaseFieldNumbers.CreatedById or BaseFieldNumbers.ModifiedById => actorIds,
        BaseFieldNumbers.DeletedById => actorIds && softDelete,
        BaseFieldNumbers.Version => versioning,
        _ => true,
    };

    // An entity's own switch wins over the model's; a switch it does not set inherits the model (D-52).
    private static (bool SoftDelete, bool Versioning) Effective(SpoBaseObjectSettings? entity, SpoBaseObjectOptions model) => (
        entity?.SoftDeleteMarkerColumn is not null || (entity?.SoftDelete ?? model.SoftDelete),
        entity?.LockCounterColumn is not null || (entity?.Versioning ?? model.Versioning));

    /// <summary>Whether soft delete is on for the root class <paramref name="entity"/>: it has the property and nothing switches it off.</summary>
    internal static bool HasSoftDelete(EntityMetadata entity, SpoBaseObjectOptions model) =>
        entity.Properties.Any(static p => p.Number == BaseFieldNumbers.IsDeleted) && Effective(entity.BaseObject, model).SoftDelete;

    // Views share the relational name space with mapped and built-in tables, including the history table.
    internal static void ValidateViewNames(IReadOnlyList<ViewMetadata> views, IEnumerable<SchemaTable> tables, string historyTable,
        SpoNamingConvention convention, int maxLength, string? tablePrefix, bool requireTablePrefix)
    {
        if (views.Count == 0)
            return;

        var names = tables.Select(static table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(historyTable);
        foreach (var view in views)
        {
            if (requireTablePrefix && view.ViewPrefix is null && view.Name is null)
                throw new SpoModelException(SpoModelException.TablePrefixRequired, CoreMessages.ModelTablePrefixRequired(view.ClrName));

            var name = ViewName(view, convention, maxLength, tablePrefix);
            if (!names.Add(name))
                throw new SpoModelException(SpoModelException.DuplicateTableName, CoreMessages.ModelDuplicateTableName(name));

            for (var i = 0; i < view.Properties.Count; i++)
                _ = ViewColumn(view, i, convention, maxLength);
        }
    }

    /// <summary>The database name of a view (card P1.F19.1): its explicit name or the prefix and the converted class name, behind the application's table prefix.</summary>
    internal static string ViewName(ViewMetadata view, SpoNamingConvention convention, int maxLength, string? tablePrefix)
    {
        var shortName = view.ClrName[(view.ClrName.LastIndexOf('.') + 1)..];
        var inner = view.Name ?? ((view.ViewPrefix ?? "v_") + NameConversion.Apply(shortName, convention));
        if (view.IsExisting)
            return QualifiedName.Of(view.Schema is { } schema ? Identifier(schema, maxLength) : null, Identifier(inner, maxLength));
        return Identifier((tablePrefix ?? string.Empty) + inner, maxLength);
    }

    /// <summary>The column of a view property, named as every other column is (card P1.F19.2).</summary>
    internal static string ViewColumn(string property, SpoNamingConvention convention, int maxLength) =>
        Identifier(NameConversion.Apply(property, convention), maxLength);

    internal static string ViewColumn(ViewMetadata view, int slot, SpoNamingConvention convention, int maxLength)
    {
        if (view.IsExisting && (slot == 0 ? view.IdColumn : view.ColumnNames[slot]) is { } name)
            return Identifier(name, maxLength);
        return ViewColumn(view.Properties[slot].Name, convention, maxLength);
    }

    private static string TableNameOf(EntityMetadata entity, SpoNamingConvention convention, int maxLength, string? tablePrefix, bool requireTablePrefix)
    {
        if (requireTablePrefix && entity.TablePrefix is null && entity.TableName is null)
            throw new SpoModelException(SpoModelException.TablePrefixRequired, CoreMessages.ModelTablePrefixRequired(entity.ClrName));

        var appPrefix = tablePrefix ?? string.Empty;
        var inner = entity.TableName ?? ((entity.TablePrefix ?? string.Empty) + NameConversion.Apply(entity.ClrName[(entity.ClrName.LastIndexOf('.') + 1)..], convention));
        return Identifier(appPrefix + inner, maxLength);
    }

    // Converted and explicit names are checked here, after the convention has been applied (D-48).
    private static string Identifier(string name, int maxLength)
    {
        try
        {
            return new SqlIdentifier(name, maxLength).Value;
        }
        catch (ArgumentException)
        {
            throw new SpoModelException(SpoModelException.InvalidName, CoreMessages.ModelInvalidName(name));
        }
    }

    private static SpoStorageType StorageTypeOf(PropertyMetadata property)
    {
        var type = property.EnumUnderlyingType ?? property.ClrType;
        if (property.EnumUnderlyingType is not null)
            return type == typeof(uint) || type == typeof(long) ? SpoStorageType.Int64
                : IsSmallInteger(type) ? SpoStorageType.Int32 : Unsupported(property);
        if (type == typeof(bool)) return SpoStorageType.Boolean;
        if (type == typeof(int)) return SpoStorageType.Int32;
        if (type == typeof(long)) return SpoStorageType.Int64;
        if (type == typeof(decimal)) return SpoStorageType.Decimal;
        if (type == typeof(double)) return SpoStorageType.Double;
        if (type == typeof(string)) return SpoStorageType.String;
        if (type == typeof(Guid)) return SpoStorageType.Guid;
        if (type == typeof(DateTime)) return SpoStorageType.DateTime;
        if (type == typeof(DateTimeOffset)) return SpoStorageType.DateTimeOffset;
        if (type == typeof(DateOnly)) return SpoStorageType.DateOnly;
        if (type == typeof(TimeOnly)) return SpoStorageType.TimeOnly;
        if (type == typeof(byte[])) return SpoStorageType.Binary;
        return Unsupported(property);
    }

    private static bool IsSmallInteger(Type type) =>
        type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) || type == typeof(int);

    private static SpoStorageType Unsupported(PropertyMetadata property) =>
        throw new SpoModelException(SpoModelException.UnsupportedStorageType, CoreMessages.ModelUnsupportedStorageType(property.ClrName));
}
