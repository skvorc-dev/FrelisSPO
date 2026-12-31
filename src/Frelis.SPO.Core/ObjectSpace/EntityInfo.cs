using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>What the ObjectSpace needs to know about one entity: its table and the property behind each column.</summary>
/// <remarks>Built once at activation. Values move through the generated delegates; enums are converted to and from their integer.</remarks>
internal sealed class EntityInfo
{
    internal IReadOnlyDictionary<string, BoundQueryFunction>? QueryFunctions { get; set; }

    private readonly PropertyMetadata?[] properties;
    private readonly bool hasAccessors;
    private readonly SpoHookMask clientHooks;
    private readonly SpoHookMask serverHooks;

    // Object life cycle, not a rule: these run wherever the object is made or read (D-164).
    private const SpoHookMask LifeCycleHooks = SpoHookMask.AfterConstruction | SpoHookMask.OnLoading | SpoHookMask.OnLoaded;

    private const SpoHookMask ServerSavingHooks = SpoHookMask.OnSavingServer | SpoHookMask.OnSavingServerAsync;

    // D-78: a bit with no recorded side (hand-written metadata) is Both. OnSavingServer runs on the server only, whatever side was
    // recorded for it: it is the hook that needs the data.
    private static (SpoHookMask Client, SpoHookMask Server) SplitHooks(EntityMetadata metadata)
    {
        SpoHookMask client = 0, server = 0;
        foreach (var bit in Enum.GetValues<SpoHookMask>())
        {
            if ((metadata.Hooks & bit) == 0)
                continue;
            var side = metadata.HookSides.TryGetValue(bit, out var recorded) ? recorded : SpoHookSide.Both;
            if ((bit & LifeCycleHooks) != 0)
                side = SpoHookSide.Both;
            else if ((bit & ServerSavingHooks) != 0)
                side = SpoHookSide.Server;
            if ((side & SpoHookSide.Client) != 0)
                client |= bit;
            if ((side & SpoHookSide.Server) != 0)
                server |= bit;
        }
        return (client, server);
    }

    /// <summary>The hooks of this class that run on <paramref name="side"/> (D-78): all of them for <see cref="SpoHookSide.Both"/>, the local mode.</summary>
    internal SpoHookMask HooksFor(SpoHookSide side) =>
        side == SpoHookSide.Both ? Metadata.Hooks : side == SpoHookSide.Client ? clientHooks : serverHooks;

    public EntityInfo(EntityMetadata metadata, SchemaTable table, SpoBaseObjectOptions baseObject, SpoNamingConvention convention)
        : this(metadata, table, baseObject, convention, null, null)
    {
    }

    private EntityInfo(EntityMetadata metadata, SchemaTable table, SpoBaseObjectOptions baseObject, SpoNamingConvention convention, EntityMetadata? root,
        StorageLevel[]? levels)
    {
        Metadata = metadata;
        (clientHooks, serverHooks) = SplitHooks(metadata);
        Table = table;
        Identity = root?.ClrName ?? metadata.ClrName;
        Levels = levels;
        if (levels is not null)
        {
            levelOfColumn = new int[table.Columns.Count];
            for (var l = 0; l < levels.Length; l++)
                foreach (var column in levels[l].Columns)
                    if (column >= 0 && (l == 0 || column != levels[0].KeyColumnOf))
                        levelOfColumn[column] = l;
        }
        HasAggregated = metadata.Associations.Any(static a => a.IsAggregated);
        // D-180, card P1.F5c.12: the references that keep their target in a field of the class, with the delegate that reads their stored key.
        FillReferences = !metadata.Associations.Any(static a => a.FillsAtLoad) ? [] : [.. metadata.Associations
            .Where(static a => a.FillsAtLoad && a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1)
            .Select(a => new FillReference(a, metadata.Properties.First(p => p.Number == a.ForeignKeyFieldNumbers[0]).GetValue!))];
        GlobalFilters = BuildGlobalFilters(metadata);
        // The schema names columns by the convention, so the property behind each column is found the same way.
        // Card P1.F2b.12: a column of a complex value type member has no property of its own; the member stands in for it.
        var memberColumns = MemberColumns(metadata, root ?? metadata, baseObject, convention);
        properties = table.Columns
            .Select(c => metadata.Properties.FirstOrDefault(p => PropertyColumns.Of(p, root ?? metadata, baseObject, convention) == c.Name)
                ?? (memberColumns.TryGetValue(c.Name, out var member) ? member.Property : null))
            .ToArray();
        // D-93, card P1.F16.4: the protected columns. A class with one is read and written on the boxed way, where the values pass the
        // protection step (HasRowAccess and HasHierarchyRows are off below).
        Protected = [.. Enumerable.Range(0, table.Columns.Count)
            .Where(i => properties[i] is { IsProtected: true, GetValue: not null })
            .Select(i => new ProtectedColumn(i, properties[i]!, metadata.ClrName, table.Name, table.Columns[i].Name,
                table.StoredTable?.Columns.FirstOrDefault(c => string.Equals(c.SearchOf, table.Columns[i].Name, StringComparison.Ordinal))?.Name))];
        // D-76, card P1.F5e.1: the delayed columns. Their value is not selected with the row (the select list has NULL in their place) and is loaded on the first read.
        Delayed = [.. Enumerable.Range(0, table.Columns.Count).Where(i => properties[i] is { IsDelayed: true, GetValue: not null, SetValue: not null })];
        DelayedColumnNames = Delayed.Length == 0 ? null : [.. Delayed.Select(i => table.Columns[i].Name)];
        ReadDelayedColumnNames = DelayedColumnNames;
        Aliases = metadata.Aliases;
        // D-130: the text columns with a declared length whose value can be read, for the check before a commit writes.
        BoundedColumns = [.. Enumerable.Range(0, table.Columns.Count)
            .Where(i => table.Columns[i] is { StorageType: SpoStorageType.String, MaxLength: not null } && properties[i] is { GetValue: not null } property
                // The "by" columns are stamped inside the commit and checked there (CheckByLengths).
                && property.Number is not (BaseFieldNumbers.CreatedBy or BaseFieldNumbers.ModifiedBy or BaseFieldNumbers.DeletedBy))
            .Select(i => (i, table.Columns[i].MaxLength!.Value))];
        // The text properties that can be read, for the Unicode check before a commit writes; a protected one too, whose column holds bytes.
        TextColumns = [.. Enumerable.Range(0, table.Columns.Count)
            .Where(i => properties[i] is { GetValue: not null } property && property.ClrType == typeof(string) && property.ReferencedType is null)];
        // D-84, card P1.F2b.4: a property that cannot be null in a nullable column (a parent-table class's) is checked on save instead.
        RequiredInNullable = levels is null ? [] : [.. Enumerable.Range(0, table.Columns.Count)
            // D-135: system nulls have their own semantics, and database-filled properties are checked after the write.
            .Where(i => table.Columns[i] is { IsNullable: true, IsDeleteMarker: false, IsLockCounter: false, IsLegacyAuditTime: false, IsDatabaseFilled: false }
                && properties[i] is { IsNullable: false, GetValue: not null })];
        // D-87: the sequential properties of the entity with their columns, for the assignment inside a commit.
        Sequentials = [.. Enumerable.Range(0, table.Columns.Count)
            .Where(i => properties[i] is { Sequential: not null, GetValue: not null, SetValue: not null })
            .Select(i => new SequentialColumn(i, properties[i]!,
                [.. properties[i]!.Sequential!.SeriesFieldNumbers.Select(number => System.Array.FindIndex(properties, p => p?.Number == number))]))];
        // The key columns in key order (D-60); a key column without a property leaves the entity unusable.
        KeyColumns = [.. table.PrimaryKey.Select(k => table.Columns.ToList().FindIndex(c => c.Name == k))];
        // ObjectSpaces share this metadata. Compute the answer before publishing it so the first callers cannot race.
        hasAccessors = KeyColumns.Count > 0 && KeyColumns.All(c => c >= 0)
            && properties.All(p => p is { GetValue: not null, SetValue: not null });
        // System columns exist only for an SPOObject<TKey> entity (D-110).
        // Found by field number, never by name (D-52); a switched-off feature has no column, so its index is -1.
        KeepsSuppliedAuditTimes = baseObject.KeepsSuppliedAuditTimes;
        CreatedColumn = ColumnOfNumber(BaseFieldNumbers.CreatedAt);
        ModifiedColumn = ColumnOfNumber(BaseFieldNumbers.ModifiedAt);
        IsDeletedColumn = ColumnOfNumber(BaseFieldNumbers.IsDeleted);
        DeletedAtColumn = ColumnOfNumber(BaseFieldNumbers.DeletedAt);
        VersionColumn = ColumnOfNumber(BaseFieldNumbers.Version);
        CreatedByColumn = ColumnOfNumber(BaseFieldNumbers.CreatedBy);
        ModifiedByColumn = ColumnOfNumber(BaseFieldNumbers.ModifiedBy);
        DeletedByColumn = ColumnOfNumber(BaseFieldNumbers.DeletedBy);
        CreatedByIdColumn = ColumnOfNumber(BaseFieldNumbers.CreatedById);
        ModifiedByIdColumn = ColumnOfNumber(BaseFieldNumbers.ModifiedById);
        DeletedByIdColumn = ColumnOfNumber(BaseFieldNumbers.DeletedById);
        // D-45: chosen once here, from the generated type; compared values are stored values, so an enum compares as its integer.
        comparers = properties.Select(p => p is null ? Equals : ComparerFor(p.EnumUnderlyingType ?? p.ClrType)).ToArray();
        // D-107: the generated metadata gives each property's slot, so the typed path needs no instance to bind the table.
        if (metadata.Rows is { } rows && rows.Slots.Count == metadata.Properties.Count)
            rowSlots = [.. properties.Select((p, i) => p is null ? -1
                : memberColumns.TryGetValue(table.Columns[i].Name, out var member) && ReferenceEquals(member.Property, p) ? member.Slot
                : rows.Slots[IndexOf(metadata.Properties, p)])];
        // D-84, card P1.F2b.4: a class of a hierarchy is written table by table on the boxed way; it reads typed rows (HasHierarchyRows).
        HasRowAccess = levels is null && Protected.Length == 0 && rowSlots is not null && KeyColumns.Count == 1 && KeyColumns[0] >= 0 && rowSlots[KeyColumns[0]] == 0 && rowSlots.All(s => s >= 0);
        if (HasRowAccess)
        {
            SlotCount = rowSlots!.Length == 0 ? 0 : rowSlots.Max() + 1;
            // D-88, card P1.F10.4b: in tenant mode the row table is bound to the stored table, and the hidden tenant column gets the
            // slot behind the entity's own: the row scope writes it on insert, and no generated code reads it.
            TenantSlot = table.StoredTable is { TenantColumn: not null } ? SlotCount : -1;
            // Card P1.F6.3: the hidden company column of a company-owned class gets the slot behind those, written on insert with the company
            // the ObjectSpace chose for the row (as the boxed way stamps it) and read by no generated code.
            CompanySlot = table.StoredTable is { CompanyColumn: not null } ? SlotCount + (TenantSlot >= 0 ? 1 : 0) : -1;
        }
        // Card P1.F2b.6b: a class of a hierarchy reads its rows through the generated row code too, dispatched per row on the type column; it
        // still writes on the boxed way. Card P1.F2b.10: in tenant mode too (the hidden column has no slot); a company-owned class stays boxed,
        // as outside a hierarchy.
        HasHierarchyRows = levels is not null && !HasLegacyTypeColumn(levels) && Protected.Length == 0 && table.CompanyColumn is null && table.ReadAs is not null && rowSlots is not null && KeyColumns.Count == 1
            && KeyColumns[0] >= 0 && rowSlots[KeyColumns[0]] == 0 && rowSlots.All(s => s >= 0);
        if (HasHierarchyRows)
            SlotCount = rowSlots!.Length == 0 ? 0 : rowSlots.Max() + 1;
    }

    /// <summary>
    /// The class of a hierarchy (D-84, card P1.F2b.4): <see cref="Table"/> is the class's view across its tables, one column per persistent
    /// property in level order, which no statement is sent for; each level is one real table, written by its own statement.
    /// </summary>
    /// <param name="metadata">The concrete class.</param>
    /// <param name="root">The root of its hierarchy, whose settings name the system columns.</param>
    /// <param name="levels">The class's tables root first (views without hidden columns) with the field numbers stored in each.</param>
    /// <param name="types">The entity ids a read of the class keeps (the class and its descendants), or null for a root, whose reads keep every row.</param>
    /// <param name="descendantTables">The own tables of the classes below this one that its chain does not have (card P1.F2b.6).</param>
    internal static EntityInfo ForHierarchy(EntityMetadata metadata, EntityMetadata root, IReadOnlyList<(SchemaTable Table, IReadOnlyList<int> Numbers)> levels,
        SpoBaseObjectOptions baseObject, SpoNamingConvention convention, IReadOnlyList<Guid>? types, IReadOnlyList<SchemaTable> descendantTables,
        SpoLegacyTypeIds? legacyTypes = null)
    {
        var combined = new List<SchemaColumn>();
        var memberColumns = MemberColumns(metadata, root, baseObject, convention);
        var built = new StorageLevel[levels.Count];
        var keyColumn = -1;
        for (var l = 0; l < levels.Count; l++)
        {
            var (table, numbers) = levels[l];
            var columns = new int[table.Columns.Count];
            var typeColumn = -1;
            for (var j = 0; j < columns.Length; j++)
            {
                columns[j] = -1;
                var column = table.Columns[j];
                if (l == 0 && (legacyTypes is null ? string.Equals(column.Name, SchemaBuilder.TypeColumn, StringComparison.Ordinal) : column.IsLegacyType))
                {
                    typeColumn = j;
                    continue;
                }
                // Another class's column of a shared table has no property of this class, and stays out.
                var property = metadata.Properties.FirstOrDefault(p => numbers.Contains(p.Number) && PropertyColumns.Of(p, root, baseObject, convention) == column.Name)
                    ?? (memberColumns.TryGetValue(column.Name, out var member) && numbers.Contains(member.Property.Number) ? member.Property : null);
                if (property is null)
                    continue;
                // The key of an own table repeats the root's: one column of the view, written with every level's row.
                if (l > 0 && property.Number == BaseFieldNumbers.Id)
                {
                    columns[j] = keyColumn;
                    continue;
                }
                if (l == 0 && property.Number == BaseFieldNumbers.Id)
                    keyColumn = combined.Count;
                columns[j] = combined.Count;
                combined.Add(column);
            }
            built[l] = new StorageLevel(table, columns, typeColumn, keyColumn, l == 0);
        }
        var rootTable = levels[0].Table;
        var view = new SchemaTable(rootTable.Name, combined, rootTable.PrimaryKey)
        {
            ForeignKeys = rootTable.ForeignKeys,
            UniqueKeys = rootTable.UniqueKeys,
            Indexes = rootTable.Indexes,
            CompanyColumn = rootTable.CompanyColumn,
            CompanyMode = rootTable.CompanyMode,
            // Card P1.F2b.5: reads go to the root's table with every column, and a derived class's reads keep its own rows only. Card
            // P1.F2b.6: with own tables in the chain or below it, to the root joined with them.
            ReadAs = ReadShape(rootTable, [.. levels.Skip(1).Select(static l => l.Table)], descendantTables) ?? rootTable,
            TypeFilter = types is null ? null
                : new SpoTypePredicate(rootTable.Columns[built[0].TypeColumn].Name, types) { Ids = legacyTypes },
        };
        return new EntityInfo(metadata, view, baseObject, convention, root, built) { LegacyTypes = legacyTypes };
    }

    // The table a read of the class goes to when own tables are involved: every column of the root (the type too), then each other table's
    // columns without its key, which repeats the root's. Null when the class and everything below it live in the root table alone.
    // Card P1.F2b.10: in tenant or company mode the read is a view like any entity table's: its stored table is the same join over the stored
    // tables, with the root's hidden columns (which the scope filters on) and each own table joined on its whole key ([tenant,] id).
    private static SchemaTable? ReadShape(SchemaTable root, IReadOnlyList<SchemaTable> chain, IReadOnlyList<SchemaTable> below)
    {
        if (chain.Count == 0 && below.Count == 0)
            return null;
        var view = Shape(root, chain, below, null);
        if (root.StoredTable is not { } storedRoot)
            return view;
        var stored = Shape(storedRoot, [.. chain.Select(static t => t.StoredTable ?? t)], [.. below.Select(static t => t.StoredTable ?? t)], storedRoot);
        return new SchemaTable(view.Name, view.Columns, view.PrimaryKey)
        {
            ForeignKeys = view.ForeignKeys,
            UniqueKeys = view.UniqueKeys,
            Indexes = view.Indexes,
            Shape = view.Shape,
            TenantColumn = storedRoot.TenantColumn,
            CompanyColumn = storedRoot.CompanyColumn,
            CompanyMode = storedRoot.CompanyMode,
            StoredTable = stored,
        };
    }

    // One read shape over the given tables; scoped: the stored root, whose hidden columns the shape keeps and carries, or null for a view.
    private static SchemaTable Shape(SchemaTable root, IReadOnlyList<SchemaTable> chain, IReadOnlyList<SchemaTable> below, SchemaTable? scoped)
    {
        var columns = new List<SchemaColumn>(root.Columns);
        var levelOf = new List<int>(Enumerable.Repeat(0, root.Columns.Count));
        var levels = new List<SchemaReadLevel> { new(root, Required: true) };
        foreach (var (table, required) in chain.Select(static t => (t, true)).Concat(below.Select(static t => (t, false))))
        {
            levels.Add(new SchemaReadLevel(table, required));
            foreach (var column in table.Columns)
                // An own table's hidden company column repeats the root's: its foreign key to the parent's unique key makes them equal.
                if (!table.PrimaryKey.Contains(column.Name, StringComparer.Ordinal) && !string.Equals(column.Name, table.CompanyColumn, StringComparison.Ordinal))
                {
                    columns.Add(column);
                    levelOf.Add(levels.Count - 1);
                }
        }
        return new SchemaTable(root.Name, columns, root.PrimaryKey)
        {
            ForeignKeys = root.ForeignKeys,
            UniqueKeys = root.UniqueKeys,
            Indexes = root.Indexes,
            Shape = new SchemaReadShape(levels, levelOf),
            TenantColumn = scoped?.TenantColumn,
            CompanyColumn = scoped?.CompanyColumn,
            CompanyMode = scoped?.CompanyMode ?? false,
        };
    }

    /// <summary>One real table of a hierarchy class (D-84): the table (a view without hidden columns), and per column of it the column of
    /// <see cref="Table"/> it takes its value from, or -1 for another class's column and for the type column.</summary>
    /// <param name="Table">The table.</param>
    /// <param name="Columns">Per column of <paramref name="Table"/>: the column of the class's view, or -1.</param>
    /// <param name="TypeColumn">The position of <c>spo_type</c> in a root table, or -1.</param>
    /// <param name="KeyColumnOf">The view's key column (the <c>Id</c>), which every level's key takes its value from.</param>
    /// <param name="IsRoot">Whether this is the root's table, which carries the system columns and the type.</param>
    internal sealed record StorageLevel(SchemaTable Table, int[] Columns, int TypeColumn, int KeyColumnOf, bool IsRoot);

    /// <summary>The tables of a class of a hierarchy, root first (D-84); null for a class outside a hierarchy, whose one table is <see cref="Table"/>.</summary>
    public IReadOnlyList<StorageLevel>? Levels { get; }

    private readonly int[]? levelOfColumn;

    /// <summary>The level of <see cref="Levels"/> that stores a column of <see cref="Table"/>; only for a class with levels.</summary>
    public int LevelOf(int column) => levelOfColumn![column];

    /// <summary>
    /// The name the identity map and the save order know the class's objects by: the root's for a class of a hierarchy, so an object has one
    /// identity whichever class of its chain it is asked for (D-84), and the class's own otherwise.
    /// </summary>
    public string Identity { get; }

    /// <summary>The named global query filters of the class, built once with the model (D-128, card P1.F10.7b), in declaration order.</summary>
    public IReadOnlyList<GlobalFilter> GlobalFilters { get; }

    /// <summary>One built global filter.</summary>
    internal sealed record GlobalFilter(string Name, bool CanIgnore, SpoFilter Filter);

    // A filter that cannot be built is an activation error (D-128): it returns nothing, throws, belongs to another class, or repeats a name.
    private static GlobalFilter[] BuildGlobalFilters(EntityMetadata metadata)
    {
        if (metadata.GlobalFilters.Count == 0)
            return [];
        var built = new List<GlobalFilter>(metadata.GlobalFilters.Count);
        foreach (var declared in metadata.GlobalFilters)
        {
            SpoFilter? filter;
            try
            {
                filter = declared.Create();
            }
            catch (Exception failure)
            {
                throw new SpoModelException(SpoModelException.GlobalFilterInvalid, CoreMessages.ModelGlobalFilterInvalid(metadata.ClrName, declared.Name), failure);
            }
            if (filter is null || !QueryFilterSeam.BuiltFor(filter, metadata.ClrName) || built.Exists(b => string.Equals(b.Name, declared.Name, StringComparison.Ordinal)))
                throw new SpoModelException(SpoModelException.GlobalFilterInvalid, CoreMessages.ModelGlobalFilterInvalid(metadata.ClrName, declared.Name));
            built.Add(new(declared.Name, declared.CanIgnore, filter));
        }
        return [.. built];
    }

    /// <summary>The slots of the entity's own columns (the view's), without the tenant and company slots; only for an entity with <see cref="HasRowAccess"/> or <see cref="HasHierarchyRows"/>.</summary>
    public int SlotCount { get; }

    /// <summary>The slot of the hidden tenant column in the bound row table, or -1 without tenant mode.</summary>
    public int TenantSlot { get; } = -1;

    /// <summary>The slot of the hidden company column of a company-owned class in the bound row table (card P1.F6.3), or -1 for any other class.</summary>
    public int CompanySlot { get; } = -1;

    // The slot of each column of the bound table: the stored table's when it has hidden columns, the tenant column at TenantSlot and the
    // company column at CompanySlot.
    internal int[] BoundSlots()
    {
        if (Table.StoredTable is not { } stored || (stored.TenantColumn is null && stored.CompanyColumn is null))
            return rowSlots!;
        var slots = new int[stored.Columns.Count];
        for (int i = 0, k = 0; i < slots.Length; i++)
            slots[i] = string.Equals(stored.Columns[i].Name, stored.TenantColumn, StringComparison.Ordinal) ? TenantSlot
                : string.Equals(stored.Columns[i].Name, stored.CompanyColumn, StringComparison.Ordinal) ? CompanySlot
                : rowSlots![k++];
        return slots;
    }

    // The columns of the complex value type members of the entity (card P1.F2b.12): per column name the property that stands in for the member
    // (named "Owner.Member", numbered by the snapshot's packed number, reading and writing through the owner's value) and the member's slot.
    private static Dictionary<string, (PropertyMetadata Property, int Slot)> MemberColumns(EntityMetadata metadata, EntityMetadata root, SpoBaseObjectOptions baseObject,
        SpoNamingConvention convention)
    {
        var result = new Dictionary<string, (PropertyMetadata, int)>(StringComparer.Ordinal);
        for (var i = 0; i < metadata.Properties.Count; i++)
        {
            var owner = metadata.Properties[i];
            if (owner.ValueType is not { } valueType)
                continue;
            var first = metadata.Rows is { } rows && rows.Slots.Count == metadata.Properties.Count ? rows.Slots[i] : -1;
            var index = 0;
            foreach (var (member, number, column) in PropertyColumns.MembersOf(owner, root, baseObject, convention))
            {
                result[column] = (StandIn(owner, valueType, member, index, number), first >= 0 ? first + index : -1);
                index++;
            }
        }
        return result;
    }

    // One member as the property of its column. Reading splits the owner's value; writing rebuilds the value with this member replaced, and a
    // nullable property whose members are all null is null (the rule of the column group).
    private static PropertyMetadata StandIn(PropertyMetadata owner, ValueTypeMetadata valueType, PropertyMetadata member, int index, int number)
    {
        Func<object, object?>? get = null;
        Action<object, object?>? set = null;
        if (owner.GetValue is { } ownerGet && owner.SetValue is { } ownerSet && valueType.Create is { } create && valueType.Split is { } split)
        {
            get = entity => ownerGet(entity) is { } value ? split(value)[index] : null;
            set = (entity, member) =>
            {
                var parts = ownerGet(entity) is { } current ? split(current) : new object?[valueType.Members.Count];
                parts[index] = member;
                ownerSet(entity, owner.IsNullable && Array.TrueForAll(parts, static part => part is null) ? null : create(parts));
            };
        }
        return new PropertyMetadata(number, owner.ClrName + "." + member.ClrName, member.ClrType, owner.IsNullable || member.IsNullable, member.EnumUnderlyingType, get, set,
            member.EnumMembers, member.ColumnName)
        {
            Precision = member.Precision,
            Scale = member.Scale,
            MaxLength = member.MaxLength,
            Collation = member.Collation,
            CollationIgnoresCase = member.CollationIgnoresCase,
            EnumFormat = member.EnumFormat,
            ExportExclude = owner.ExportExclude || member.ExportExclude,
            AuditTreatment = owner.AuditTreatment == SpoAuditTreatment.Exclude ? owner.AuditTreatment : member.AuditTreatment,
            GuardsReads = owner.GuardsReads, // a member is read through the getter of its value
        };
    }

    /// <summary>
    /// The complex value type property and the member index of the packed field number <paramref name="number"/> (card P1.F26.21), or null for any
    /// other number: the server apply sets all members of one value at once, since a value cannot be built from one member alone.
    /// </summary>
    public (PropertyMetadata Owner, ValueTypeMetadata ValueType, int Index)? ValueMemberOf(int number)
    {
        if (!ValueMemberNumbers.IsMember(number))
            return null;
        var (ownerNumber, memberNumber) = ValueMemberNumbers.Split(number);
        if (Metadata.Properties.FirstOrDefault(p => p.Number == ownerNumber) is not { ValueType: { } valueType } owner)
            return null;
        for (var i = 0; i < valueType.Members.Count; i++)
            if (valueType.Members[i].Number == memberNumber)
                return (owner, valueType, i);
        return null;
    }

    /// <summary>The columns of the members of the complex value type property <paramref name="propertyName"/>, in member order; null when it is no such property.</summary>
    public int[]? ValueTypeColumns(string propertyName)
    {
        var owner = Metadata.Properties.FirstOrDefault(p => p.ValueType is not null && p.ClrName == propertyName);
        if (owner is null)
            return null;
        var prefix = owner.ClrName + ".";
        var columns = new List<int>();
        for (var i = 0; i < properties.Length; i++)
            if (properties[i] is { } p && p.ClrName.StartsWith(prefix, StringComparison.Ordinal) && ValueMemberNumbers.IsMember(p.Number) && ValueMemberNumbers.Split(p.Number).Owner == owner.Number)
                columns.Add(i);
        return columns.Count == 0 ? null : [.. columns];
    }

    /// <summary>The value of a complex value type property as of load or the last commit (card P1.F2b.12), built from its members' original values.</summary>
    public object? OriginalValueOf(SPOLiteObject entity, string propertyName, int[] columns)
    {
        var owner = Metadata.Properties.First(p => p.ValueType is not null && p.ClrName == propertyName);
        var parts = new object?[columns.Length];
        var slots = Slots(entity);
        for (var i = 0; i < columns.Length; i++)
            parts[i] = slots[columns[i]] is var slot and >= 0 && entity.SpoIsChanged(slot) ? entity.SpoOldValue(slot) : Value(entity, columns[i]);
        return owner.IsNullable && Array.TrueForAll(parts, static part => part is null) ? null : owner.ValueType!.Create!(parts);
    }

    private static int IndexOf(IReadOnlyList<PropertyMetadata> list, PropertyMetadata item)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item))
                return i;
        return -1;
    }

    // The slot behind each column from the generated metadata; null for hand-written metadata.
    private readonly int[]? rowSlots;
    private sealed record TypedRowBinding(object Identity, SpoRowTable Rows);
    private volatile TypedRowBinding? boundRows;

    /// <summary>The protected columns of the entity (D-93, card P1.F16.4); empty for a class without protected fields.</summary>
    public ProtectedColumn[] Protected { get; private set; } = [];

    /// <summary>Whether the entity has a protected column.</summary>
    public bool HasProtected => Protected.Length > 0;

    internal int ProtectedFileNameColumn { get; set; } = -1;

    internal bool IsProtectedColumn(int column) =>
        column >= 0 && (column == ProtectedFileNameColumn || PropertyAt(column).IsProtected);

    /// <summary>The file properties whose file's content is encrypted (card P1.F5d.11), by the field number of the reference; null when there are none.</summary>
    public IReadOnlyDictionary<int, ProtectedFileProperty>? ProtectedFiles { get; private set; }

    /// <summary>Binds the file properties with encrypted content and the paths to their data subject the model resolved; false when there are none.</summary>
    internal bool BindProtectedFiles(IReadOnlyDictionary<(EntityId Entity, int Field), IReadOnlyList<int>> paths)
    {
        Dictionary<int, ProtectedFileProperty>? found = null;
        foreach (var association in Metadata.Associations)
            if (association.ContentProtection is { } protection && association.ForeignKeyFieldNumbers.Count == 1)
            {
                var number = association.ForeignKeyFieldNumbers[0];
                (found ??= [])[number] = new ProtectedFileProperty(association, protection, paths.GetValueOrDefault((Metadata.Id, number)));
            }
        ProtectedFiles = found;
        return found is not null;
    }

    /// <summary>Binds the paths to the data subject the model resolved: the path of a column is empty when the entity is the subject.</summary>
    internal void BindSubjectPaths(IReadOnlyDictionary<(EntityId Entity, int Field), IReadOnlyList<int>> paths)
    {
        foreach (var column in Protected)
            if (paths.TryGetValue((Metadata.Id, column.Property.Number), out var path))
                column.SubjectPath = path;
    }

    /// <summary>
    /// Whether the entity is read and written through its generated typed row code (D-107): the metadata binds it, the single key column is
    /// slot 0 (what the generated <c>ReadKey</c> reads), and every column has a slot.
    /// </summary>
    public bool HasRowAccess { get; }

    /// <summary>
    /// Whether the class of a hierarchy reads its rows through generated typed row code (card P1.F2b.6b): every class of its hierarchy is read
    /// by its own slots from one select list, after the row's type column has named the class. Writes stay boxed.
    /// </summary>
    public bool HasHierarchyRows { get; }

    /// <summary>The position of the type column in the select list of a read of this hierarchy class.</summary>
    public SpoLegacyTypeIds? LegacyTypes { get; private init; }

    /// <summary>What the type column of a row of this concrete class holds: its entity id, or the id the database's type table gives it (card P1.F20.7).</summary>
    public object TypeValue => LegacyTypes is { } ids ? ids.WriteId(Metadata.Id.Value) : Metadata.Id.Value;

    private static bool HasLegacyTypeColumn(IReadOnlyList<StorageLevel> levels) => levels[0].TypeColumn >= 0 && levels[0].Table.Columns[levels[0].TypeColumn].IsLegacyType;

    public int TypePosition => Levels![0].TypeColumn; // Safe: only asked for a class with levels; the read lists the root's columns first.

    private sealed record TypedHierarchyBinding(object Identity, SpoRowTable Query, SpoRowTable Keyed);
    private volatile TypedHierarchyBinding? boundHierarchyRows;

    /// <summary>
    /// The read of a hierarchy class bound for typed rows on connections of this kind, one slot per select list position (card P1.F2b.6b):
    /// <c>Query</c> for queries (the read table itself), <c>Keyed</c> for the read by key (with the class's type condition, as the boxed read).
    /// </summary>
    /// <remarks>Only for a class with <see cref="HasHierarchyRows"/>. The physical layout is part of the binding identity. The binding is immutable and published as one reference.</remarks>
    public (SpoRowTable Query, SpoRowTable Keyed) HierarchyRowsFor(ISpoRowConnection connection)
    {
        var identity = connection.RowBindingIdentity ?? connection.GetType();
        if (boundHierarchyRows is { } bound && ReferenceEquals(bound.Identity, identity))
            return (bound.Query, bound.Keyed);
        var view = Table.ReadAs!; // Safe: HasHierarchyRows requires it.
        // In tenant mode the statements go to the stored table, whose hidden tenant column is read into no slot (card P1.F2b.10).
        var read = view.StoredTable ?? view;
        var positions = read == view ? Enumerable.Range(0, view.Columns.Count).ToArray()
            : [.. read.Columns.Select(c => view.Columns.ToList().FindIndex(v => string.Equals(v.Name, c.Name, StringComparison.Ordinal)))];
        var query = connection.BindRows(read, positions);
        var keyed = Table.TypeFilter is { } filter ? connection.BindRows(RowScope.WithTypeFilter(read, filter), positions) : query;
        boundHierarchyRows = new TypedHierarchyBinding(identity, query, keyed);
        return (query, keyed);
    }

    /// <summary>The slot of the column; only for an entity with <see cref="HasRowAccess"/> or <see cref="HasRowSlots"/>.</summary>
    public int RowSlot(int column) => rowSlots![column];

    /// <summary>
    /// Whether the generated row code writes every column to a known slot, so a reader of values can use it (the filter evaluator,
    /// P1.F10.6b); unlike <see cref="HasRowAccess"/> it holds for a company-owned class and does not ask where the key is.
    /// </summary>
    public bool HasRowSlots => rowSlots is not null && Metadata.Rows is not null && Array.TrueForAll(rowSlots, static s => s >= 0);

    /// <summary>The table bound for typed row access on connections of this kind, bound on first use and then shared (D-107).</summary>
    /// <remarks>Only for an entity with <see cref="HasRowAccess"/>. The physical layout is part of the binding identity. The binding is immutable and published as one reference.</remarks>
    public SpoRowTable RowsFor(ISpoRowConnection connection)
    {
        var identity = connection.RowBindingIdentity ?? connection.GetType();
        if (boundRows is { } bound && ReferenceEquals(bound.Identity, identity))
            return bound.Rows;
        var rows = connection.BindRows(Table.StoredTable ?? Table, BoundSlots());
        boundRows = new TypedRowBinding(identity, rows);
        return rows;
    }

    private readonly Func<object?, object?, bool>[] comparers;

    /// <summary>The compiled <c>Select</c> projections of this entity, kept by shape (S-35).</summary>
    internal Query.ProjectionCache Projections { get; } = new();

    public EntityMetadata Metadata { get; }
    public SchemaTable Table { get; }
    /// <summary>The key columns in key order; empty when the table has no primary key.</summary>
    public IReadOnlyList<int> KeyColumns { get; }
    /// <summary>The audit, soft-delete and version columns, or -1 when the entity has none (an <c>SPOLiteObject&lt;TKey&gt;</c>, or a switched-off feature).</summary>
    public int CreatedColumn { get; }
    public int ModifiedColumn { get; }
    public int IsDeletedColumn { get; }
    public int DeletedAtColumn { get; }
    public int VersionColumn { get; }
    /// <summary>The "by" columns (at most <see cref="MaxByLength"/> characters), or -1 when absent; <see cref="DeletedByColumn"/> exists only with soft delete.</summary>
    public int CreatedByColumn { get; }
    public int ModifiedByColumn { get; }
    public int DeletedByColumn { get; }

    /// <summary>The Guid id columns next to the "by" columns (card P1.F14.2), or -1 when the model has none (no built-in security); <see cref="DeletedByIdColumn"/> exists only with soft delete.</summary>
    public int CreatedByIdColumn { get; }
    public int ModifiedByIdColumn { get; }
    public int DeletedByIdColumn { get; }

    /// <summary>The text columns with a declared length (<c>[SpoMaxLength]</c>, D-130): the column index and the length. Empty for most entities.</summary>
    public IReadOnlyList<(int Column, int MaxLength)> BoundedColumns { get; }

    /// <summary>The columns of a class of a hierarchy whose property cannot be null but whose column is nullable (D-84): checked on save. Empty for most entities.</summary>
    public IReadOnlyList<int> RequiredInNullable { get; }

    /// <summary>The columns that hold a text property.</summary>
    public int[] TextColumns { get; }

    /// <summary>The real table and column name of a column of <see cref="Table"/>: the level's for a class of a hierarchy, else the table's own.</summary>
    public (string Table, string Column) StoredName(int column)
    {
        var (table, name) = StoredColumn(column);
        return (table.Name, name);
    }

    /// <summary>The real table that stores a column of <see cref="Table"/> and the column's name there: the level's for a class of a hierarchy.</summary>
    public (SchemaTable Table, string Column) StoredColumn(int column)
    {
        if (Levels is not { } levels)
            return (Table, Table.Columns[column].Name);
        var level = levels[LevelOf(column)];
        return (level.Table, level.Table.Columns[Array.IndexOf(level.Columns, column)].Name);
    }

    /// <summary>
    /// The stored table of a sequential number (D-87) with its column and its series columns as that table names them: the level that holds
    /// the number for a class of a hierarchy (card P1.F2b.8b), whose view is read from its root's table; the entity's table otherwise.
    /// </summary>
    /// <remarks>A series field stored in another table of the class is named as the class names it, and the provider refuses the statement.</remarks>
    public (SchemaTable Table, string Number, string[] Series) NumberColumns(SequentialColumn sequential)
    {
        var (table, number) = StoredColumn(sequential.Column);
        var series = new string[sequential.SeriesColumns.Count];
        for (var i = 0; i < series.Length; i++)
        {
            var (seriesTable, name) = StoredColumn(sequential.SeriesColumns[i]);
            series[i] = ReferenceEquals(seriesTable, table) ? name : Table.Columns[sequential.SeriesColumns[i]].Name;
        }
        return (table, number, series);
    }

    /// <summary>The value of a column's property as the entity holds it now (boxed); only for a column with a readable property.</summary>
    public object? ValueOf(SPOLiteObject entity, int column) => properties[column]!.GetValue!(entity);

    /// <summary>The sequential properties (<c>[SpoSequential]</c>, D-87) with their column and the columns of their series fields; empty for most entities.</summary>
    public IReadOnlyList<SequentialColumn> Sequentials { get; }

    /// <summary>The columns of the delayed properties (card P1.F5e.1), in column order; empty for most entities.</summary>
    public int[] Delayed { get; }

    /// <summary>The names of <see cref="Delayed"/> columns, or null when the entity has none; they are selected as <c>NULL</c> unless a statement names them.</summary>
    public IReadOnlyList<string>? DelayedColumnNames { get; }

    /// <summary>
    /// The columns that load with the delayed <paramref name="column"/> (card P1.F5e.6): every delayed column of its group, in column order, or the
    /// column alone when it has none.
    /// </summary>
    public int[] DelayedGroupOf(int column) =>
        properties[column]?.DelayedGroup is { } group
            ? [.. Delayed.Where(other => string.Equals(properties[other]!.DelayedGroup, group, StringComparison.Ordinal))] // Safe: a delayed column has a property
            : [column];

    /// <summary>
    /// The delayed columns a read of whole rows of the class selects as <c>NULL</c> (card P1.F5e.5): <see cref="DelayedColumnNames"/>, and for a class of a hierarchy
    /// those of every class below it too, because one statement returns rows of each of them. Set once by the model; null when there is none.
    /// </summary>
    public IReadOnlyList<string>? ReadDelayedColumnNames { get; internal set; }

    private ulong[]? delayedBits;
    private System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<string>, IReadOnlyList<string>>? withheldWithDelayed;

    /// <summary>The columns a field access withholds and the delayed ones, as one list (card P1.F5e.1); the same instance for the same <paramref name="denied"/> list, because keyed tables are told apart by it.</summary>
    public IReadOnlyList<string> WithheldWithDelayed(IReadOnlyList<string> denied) =>
        LazyInitializer.EnsureInitialized(ref withheldWithDelayed)
            .GetValue(denied, d => [.. d.Concat(ReadDelayedColumnNames!.Where(name => !d.Contains(name, StringComparer.Ordinal)))]);

    /// <summary>The delayed slots as the bits <see cref="SPOLiteObject"/> keeps (card P1.F5e.1): shared by every object of the entity, never changed in place; null without a delayed column.</summary>
    public ulong[]? DelayedBitsOf(SPOLiteObject entity)
    {
        if (Delayed.Length == 0)
            return null;
        if (delayedBits is { } known)
            return known;
        var slots = Slots(entity);
        var bits = new ulong[(slots.Max() >> 6) + 1];
        foreach (var column in Delayed)
            if (slots[column] is var slot and >= 0)
                bits[slot >> 6] |= 1UL << (slot & 63);
        return delayedBits = bits;
    }

    private bool[]? delayedColumnFlags;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<bool[], bool[]> skippedColumns = new();

    /// <summary>The columns a boxed read does not apply (card P1.F5e.1): the delayed ones, and with <paramref name="denied"/> the ones the context may not read. Shared, never changed.</summary>
    public bool[] SkippedColumns(bool[]? denied)
    {
        var delayed = delayedColumnFlags;
        if (delayed is null)
        {
            delayed = new bool[Table.Columns.Count];
            foreach (var column in Delayed)
                delayed[column] = true;
            delayedColumnFlags = delayed;
        }
        if (denied is null)
            return delayed;
        return skippedColumns.GetValue(denied, d =>
        {
            var union = (bool[])d.Clone();
            for (var i = 0; i < union.Length && i < delayed.Length; i++)
                union[i] |= delayed[i];
            return union;
        });
    }

    private bool[]? delayedSlotFlags;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<bool[], bool[]> skippedSlots = new();

    /// <summary>
    /// The slots a typed read leaves unread (card P1.F5e.1): the delayed ones, and with <paramref name="denied"/> the ones the context may not read. Shared, never
    /// changed; only for an entity with <see cref="HasRowAccess"/>.
    /// </summary>
    public bool[] SkippedSlots(bool[]? denied)
    {
        var delayed = delayedSlotFlags;
        if (delayed is null)
        {
            delayed = new bool[SlotCount];
            foreach (var column in Delayed)
                if (RowSlot(column) is var slot and >= 0)
                    delayed[slot] = true;
            delayedSlotFlags = delayed;
        }
        if (denied is null)
            return delayed;
        return skippedSlots.GetValue(denied, d =>
        {
            var union = (bool[])d.Clone();
            for (var i = 0; i < union.Length && i < delayed.Length; i++)
                union[i] |= delayed[i];
            return union;
        });
    }

    /// <summary>The longest text a "by" column takes (P1.F2.11).</summary>
    public const int MaxByLength = SchemaBuilder.ByLength;

    /// <summary>Whether the entity keeps audit times (D-52).</summary>
    /// <summary>Whether the entity owns objects: an association of it is aggregated (D-83).</summary>
    public bool HasAggregated { get; }

    /// <summary>A class that holds the content of files (card P1.F5d.4): set once while the model is built.</summary>
    public bool IsContentStorage { get; set; }

    /// <summary>A reference that keeps its target in a field of the class (D-180), and the delegate that reads the key it stores (null for none).</summary>
    internal readonly record struct FillReference(AssociationMetadata Association, Func<object, object?> StoredKey);

    /// <summary>The references of this class whose field the ObjectSpace fills when an object of the class is loaded (D-180); empty for most classes.</summary>
    internal FillReference[] FillReferences { get; }

    /// <summary>
    /// Whether an object a read of this class returns can have a reference to fill at load (D-180): this class or a class below it has one.
    /// Set once by the model; false for every class of a model without such a reference, so a load of them looks at nothing more.
    /// </summary>
    internal bool FillsAtLoad { get; set; }

    public bool HasAuditTimes => CreatedColumn >= 0 && ModifiedColumn >= 0;

    /// <summary>Whether a supplied <c>CreatedAt</c>/<c>ModifiedAt</c> is kept on save instead of stamped (AUD-01, model option).</summary>
    public bool KeepsSuppliedAuditTimes { get; }

    /// <summary>Whether the entity keeps soft delete; without it, Delete removes the row (D-52).</summary>
    public bool HasSoftDelete => IsDeletedColumn >= 0;

    /// <summary>Whether the soft delete of the class is a legacy marker column (D-135, card P1.F20.3a).</summary>
    public bool HasDeleteMarker => IsDeletedColumn >= 0 && Table.Columns[IsDeletedColumn].IsDeleteMarker;

    /// <summary>Whether the version of the class is a legacy lock counter (D-135).</summary>
    public bool HasLockCounter => VersionColumn >= 0 && Table.Columns[VersionColumn].IsLockCounter;

    /// <summary>Whether a column of the class has a legacy form: its rows are written the boxed way, one by one (D-135).</summary>
    public bool HasLegacyColumn => HasDeleteMarker || HasLockCounter;

    /// <summary>The version an inserted row starts with: 0 for a legacy lock counter, else 1.</summary>
    public long FirstVersion => HasLockCounter ? 0 : 1;

    private int[]? databaseColumns;

    /// <summary>The columns the database fills (D-135), in table order; empty for a class without one.</summary>
    public int[] DatabaseColumns => databaseColumns ??= [.. Enumerable.Range(0, Table.Columns.Count).Where(i => Table.Columns[i].IsDatabaseFilled)];

    /// <summary>Whether a column of the class is read or written in a form only the boxed path knows: its rows go one by one (D-135).</summary>
    public bool WritesRowByRow => HasLegacyColumn || DatabaseColumns.Length > 0;

    /// <summary>The condition of a framework read for the deleted rows, or for the live ones: a legacy marker is tested for NULL.</summary>
    public Frelis.SPO.Abstractions.Query.SpoPredicate DeletedRows(bool deleted) => HasDeleteMarker
        ? new Frelis.SPO.Abstractions.Query.SpoNullCheckPredicate(Table.Columns[IsDeletedColumn].Name, !deleted)
        : new Frelis.SPO.Abstractions.Query.SpoComparisonPredicate(Table.Columns[IsDeletedColumn].Name, Frelis.SPO.Abstractions.Query.SpoComparisonOperator.Equal, deleted)
        {
            IsFixed = Table.Columns[IsDeletedColumn].ExistingStorage is null,
        };

    /// <summary>Whether the class is a <c>[SpoNonPersistent]</c> class: it is tracked and runs its hooks, and nothing of it is ever stored (card P1.F5b.4).</summary>
    public bool IsNonPersistent => !Metadata.IsPersistent;

    /// <summary>Whether the entity keeps a version and checks it on update and delete (D-31, D-52).</summary>
    public bool HasVersion => VersionColumn >= 0;

    /// <summary>
    /// Whether the changes on the object are all on <c>[SpoNotVersioned]</c> properties, and there is at least one (D-183 (2)): such an update
    /// neither checks nor raises the row version. False as soon as any other column carries a change bit.
    /// </summary>
    public bool OnlyNotVersionedChanged(SPOLiteObject entity)
    {
        var any = false;
        for (var column = 0; column < Table.Columns.Count; column++)
        {
            if (IsKeyColumn(column) || column == VersionColumn || !IsChanged(entity, column))
                continue;
            if (ColumnProperties[column] is not { IsNotVersioned: true })
                return false;
            any = true;
        }
        return any;
    }

    /// <summary>The generated row reader of a read-only view (card P1.F19.3); null for an entity.</summary>
    public Func<Frelis.SPO.Abstractions.Data.ISpoRowReader, object>? ViewRead { get; init; }

    /// <summary>Whether this metadata describes a read-only database view (card P1.F19.3).</summary>
    public bool IsView => ViewRead is not null;

    /// <summary>The <c>[SpoViewUnrestricted]</c> reason if this view opted out of row and field rules (card P1.F19.4), or null.</summary>
    public string? ViewUnrestrictedReason { get; init; }

    /// <summary>The source entities read by this view (direct, joined, and transitive through inner views; card P1.F19.4).</summary>
    public IReadOnlyList<EntityInfo>? ViewSourceEntities { get; init; }

    /// <summary>Per visible view column, the source entity fields it depends on for field-access grants (card P1.F19.4).</summary>
    public IReadOnlyList<IReadOnlyList<(EntityInfo Entity, PropertyMetadata Property)>>? ViewColumnDependencies { get; init; }

    /// <summary>The source entity fields used in the view's WHERE or HAVING clause (card P1.F19.4).</summary>
    public IReadOnlyList<(EntityInfo Entity, PropertyMetadata Property)>? ViewFilterDependencies { get; init; }

    /// <summary>Whether the ObjectSpace can create, read and write this entity.</summary>
    public bool IsUsable => !IsView && Metadata.CreateInstance is not null && hasAccessors;

    /// <summary>
    /// Whether the ObjectSpace can read and key this entity: a usable one, an abstract class of a hierarchy, whose rows are each
    /// created as the concrete class their stored type names (D-84, card P1.F2b.5), or a read-only view (card P1.F19.3).
    /// </summary>
    public bool IsReadable => IsView || ((Metadata.CreateInstance is not null || Levels is not null) && hasAccessors);

    /// <summary>Whether a single <see cref="string"/> key property of <paramref name="entity"/> is null or empty, which never identifies a row (KEY-01).</summary>
    public bool HasEmptyStringKey(object entity) =>
        KeyColumns.Count == 1 && properties[KeyColumns[0]] is { ClrType: var type, GetValue: { } get } && type == typeof(string)
        && string.IsNullOrEmpty((string?)get(entity));

    /// <summary>The key of the entity, read through the generated accessors.</summary>
    public SpoKeyValue KeyOf(object entity) =>
        // Safe: IsUsable requires every key column to have a property with a getter; key properties are non-nullable (D-110).
        KeyColumns.Count == 1
            ? new SpoKeyValue(properties[KeyColumns[0]]!.GetValue!(entity)!)
            : new SpoKeyValue([.. KeyColumns.Select(c => properties[c]!.GetValue!(entity)!)]);

    /// <summary>The key of a boxed row as the identity map holds it: no <see cref="SpoKeyValue"/> for a single key (card P1.F6.A11).</summary>
    public IdKey IdKeyOf(IReadOnlyList<object?> row) =>
        KeyColumns.Count == 1 ? IdKey.OfBoxed(row[KeyColumns[0]]!) : IdKey.From(KeyOf(row));

    /// <summary>The key of the entity for an identity-map lookup; false when a key value is null, which no tracked object can have.</summary>
    /// <remarks>An empty string is a key here: a row written outside FrankenSPO may have it, and the object loaded from it is tracked with it.</remarks>
    public bool TryKeyOf(object entity, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SpoKeyValue? key)
    {
        for (var i = 0; i < KeyColumns.Count; i++)
        {
            // Safe: IsUsable requires every key column to have a property with a getter.
            if (properties[KeyColumns[i]]!.GetValue!(entity) is null)
            {
                key = null;
                return false;
            }
        }

        key = KeyOf(entity);
        return true;
    }

    /// <summary>The key of a row read in schema column order.</summary>
    public SpoKeyValue KeyOf(IReadOnlyList<object?> row) =>
        // Safe: key columns are primary-key columns, which are never null.
        KeyColumns.Count == 1
            ? new SpoKeyValue(row[KeyColumns[0]]!)
            : new SpoKeyValue([.. KeyColumns.Select(c => row[c]!)]);

    /// <summary>Whether the key is a single <see cref="Guid"/> that CreateObject fills with a UUIDv7 when it is empty (D-35, D-110).</summary>
    public bool HasGuidKey => KeyColumns.Count == 1 && properties[KeyColumns[0]]?.ClrType == typeof(Guid);

    /// <summary>How the identity map reads this entity's single key from a typed row (card P1.F6.A11).</summary>
    /// <remarks>Only meaningful for an entity with generated row code, which has one key of the four supported types in slot 0.</remarks>
    public IdKind KeyKind => KeyColumns.Count == 1 && properties[KeyColumns[0]]?.ClrType is { } type
        ? type == typeof(Guid) ? IdKind.Guid : type == typeof(int) ? IdKind.Int32 : type == typeof(long) ? IdKind.Int64 : IdKind.Text
        : IdKind.Text;

    // Safe: only called when HasGuidKey, so the single key column has a property with a setter.
    public void SetKey(object entity, Guid key) => properties[KeyColumns[0]]!.SetValue!(entity, key);

    /// <summary>Whether <paramref name="key"/> has one value per key column, each of the key property's type.</summary>
    public bool Fits(SpoKeyValue key)
    {
        if (key.Count != KeyColumns.Count)
            return false;
        for (var i = 0; i < KeyColumns.Count; i++)
            if (key.ValueAt(i).GetType() != properties[KeyColumns[i]]?.ClrType)
                return false;
        return true;
    }

    public bool IsKeyColumn(int column) => KeyColumns.Contains(column);

    /// <summary>The column index of the persistent property with the field <paramref name="number"/>, or -1.</summary>
    public int FindColumnByNumber(int number) => ColumnOfNumber(number);

    private int ColumnOfNumber(int number) => Array.FindIndex(properties, p => p?.Number == number);

    public object?[] ReadValues(object entity)
    {
        var values = new object?[properties.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = ToStored(i, Value(entity, i));
        return values;
    }

    // A column's current value; null for a slot loaded without its value (card P1.F10.9), whose getter throws. Only the ORM reads it so.
    private object? Value(object entity, int column) =>
        entity is SPOLiteObject lite && Slots(lite)[column] is var slot and >= 0 && (lite.SpoIsNotGranted(slot) || lite.SpoIsDelayedUnloaded(slot)) ? null : properties[column]!.GetValue!(entity);

    /// <summary>A property value as the column stores it: an enum becomes its integer, anything else stays as it is.</summary>
    public object? ToStored(int column, object? value) =>
        value is null || properties[column]!.EnumUnderlyingType is null
            ? value
            : Table.Columns[column].StorageType == SpoStorageType.Int64
                ? Convert.ToInt64(value, CultureInfo.InvariantCulture)
                : (object)Convert.ToInt32(value, CultureInfo.InvariantCulture); // cast: a bare ternary would widen to long

    private int[]? slots;

    /// <summary>The change-tracking slot behind each column (D-106), or -1 for a column whose property has none.</summary>
    /// <param name="entity">Any instance of this entity: the slots come from its generated <c>SlotOf</c>, so they match the setters exactly.</param>
    /// <remarks>From the generated metadata when it gives slots; otherwise worked out once, from the first instance. A race only computes the same array twice.</remarks>
    public int[] Slots(SPOLiteObject entity) => slots ??= rowSlots ?? SlotsOf(entity);

    // Apart from Slots: a lambda that captures the entity there would allocate its closure on every call, also when the slots are known.
    private int[] SlotsOf(SPOLiteObject entity) => [.. properties.Select(p => p is null ? -1 : entity.SpoSlotOf(p.ClrName))];

    /// <summary>Whether the column's slot changed since load or the last commit; a column without a slot never counts as changed.</summary>
    public bool IsChanged(SPOLiteObject entity, int column) => Slots(entity)[column] is var slot and >= 0 && entity.SpoIsChanged(slot);

    /// <summary>The column's value as of load or the last commit, as stored: the kept old value when the slot changed, otherwise the current one.</summary>
    public object? OriginalValue(SPOLiteObject entity, int column)
    {
        var slot = Slots(entity)[column];
        return ToStored(column, slot >= 0 && entity.SpoIsChanged(slot) ? StoredOld(entity.SpoOldValue(slot)) : Value(entity, column));
    }

    /// <summary>Whether the column's value differs from the one of load or the last commit; a value set back to its original does not.</summary>
    public bool DiffersFromOriginal(SPOLiteObject entity, int column)
    {
        var slot = Slots(entity)[column];
        // Safe: only called for a column of a usable entity, which has a property with a getter.
        return slot >= 0 && entity.SpoIsChanged(slot) && !comparers[column](StoredOld(entity.SpoOldValue(slot)), properties[column]!.GetValue!(entity));
    }

    /// <summary>A kept old value as its column holds it: a reference keeps its old target object when that was known, and the column holds the target's key (D-83).</summary>
    internal static object? StoredOld(object? old) => old is SPOLiteObject target ? target.SpoKeyObject : old;

    /// <param name="entity">The object being loaded.</param>
    /// <param name="stored">One stored value per column.</param>
    /// <param name="skipped">Per column: not applied, because the context may not read it (card P1.F10.9); null applies every column.</param>
    public void WriteValues(object entity, IReadOnlyList<object?> stored, bool[]? skipped = null)
    {
        Dictionary<PropertyMetadata, (ValueTypeMetadata ValueType, object?[] Parts)>? members = null;
        for (var i = 0; i < properties.Length; i++)
        {
            if (skipped is not null && skipped[i])
                continue;
            var property = properties[i]!;
            var clr = ToClrValue(property, stored[i]);
            if (!CollectMember(entity, property, clr, ref members))
                property.SetValue!(entity, clr);
        }
        SetMembers(entity, members);
    }

    /// <summary>Converts a boxed row value to the same CLR value used to load a property.</summary>
    internal static object? ToClrValue(PropertyMetadata property, object? value)
    {
        // A protected value arrives opened (card P1.F16.4). An erased one reads as the empty value.
        if (value is ProtectedValue opened)
            value = opened.Value;
        // A nullable enum setter cannot unbox its integer (card P1.F18.6a).
        return value is null || property.EnumUnderlyingType is null
            ? value
            : Enum.ToObject(Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType,
                Convert.ChangeType(value, property.EnumUnderlyingType, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Collects the value of a member of a complex value type into <paramref name="members"/> and answers true; false for any other property. A
    /// value cannot be built from one member and empty others when a member cannot be null, so <see cref="SetMembers"/> sets each value once
    /// with all its members (card P1.F26.22: the remote row and the server apply set a value column by column).
    /// </summary>
    public bool CollectMember(object entity, PropertyMetadata property, object? value, ref Dictionary<PropertyMetadata, (ValueTypeMetadata ValueType, object?[] Parts)>? members)
    {
        if (!ValueMemberNumbers.IsMember(property.Number) || ValueMemberOf(property.Number) is not var (owner, valueType, index)
            || valueType is not { Create: not null, Split: not null } || owner is not { GetValue: { } get, SetValue: not null })
            return false;
        members ??= new(ReferenceEqualityComparer.Instance);
        if (!members.TryGetValue(owner, out var pending))
            members[owner] = pending = (valueType, get(entity) is { } current ? valueType.Split(current) : new object?[valueType.Members.Count]);
        pending.Parts[index] = value;
        return true;
    }

    /// <summary>Sets each complex value <see cref="CollectMember"/> collected; a nullable value whose members are all null is null (the rule of the column group).</summary>
    public static void SetMembers(object entity, Dictionary<PropertyMetadata, (ValueTypeMetadata ValueType, object?[] Parts)>? members)
    {
        if (members is null)
            return;
        foreach (var (owner, (valueType, parts)) in members)
            // Safe: CollectMember only collects for an owner with a setter and a value type with Create.
            owner.SetValue!(entity, owner.IsNullable && Array.TrueForAll(parts, static part => part is null) ? null : valueType.Create!(parts));
    }

    private Dictionary<string, System.Linq.Expressions.LambdaExpression>? aliases;

    /// <summary>
    /// The aliases a query over the class sees (card P1.F5e.5): its own and, for a class of a hierarchy, those of every class above it. Set once by the model;
    /// a class outside a hierarchy sees its own. An alias of a class below this one is not here: a row of this class need not be of that class.
    /// </summary>
    internal IReadOnlyList<AliasMetadata> Aliases { get; set; }

    /// <summary>Whether a query over the class sees an alias (<see cref="Aliases"/>).</summary>
    public bool HasAliases => Aliases.Count > 0;

    /// <summary>The expression of the alias property <paramref name="name"/> (card P1.F5e.2a), or null when the class sees no such alias; built once, from the generator's factory.</summary>
    public System.Linq.Expressions.LambdaExpression? Alias(string name)
    {
        if (Aliases.Count == 0)
            return null;
        var map = aliases;
        if (map is null)
        {
            map = new Dictionary<string, System.Linq.Expressions.LambdaExpression>(StringComparer.Ordinal);
            foreach (var alias in Aliases)
                map[alias.Name] = alias.Create();
            aliases = map;
        }
        return map.GetValueOrDefault(name);
    }

    /// <summary>The column index of the persistent property named <paramref name="propertyName"/>, or -1.</summary>
    /// <remarks>The key property of a reference (<c>[SpoKeyOf]</c>) names the reference's column: both read the same stored key (D-83).</remarks>
    public int FindColumn(string propertyName)
    {
        var column = Array.FindIndex(properties, p => p is not null && p.ClrName == propertyName);
        if (column >= 0 || Metadata.Associations.Count == 0)
            return column;
        foreach (var association in Metadata.Associations)
            if (association.KeyPropertyName == propertyName && association.Kind == AssociationKind.Reference)
                return Array.FindIndex(properties, p => p is not null && p.ClrName == association.Name);
        return -1;
    }

    // Safe: callers pass an index from FindColumn (>= 0), which only returns columns that have a property.
    public PropertyMetadata PropertyAt(int column) => properties[column]!;

    /// <summary>The persistent property of every column, in column order: the list <see cref="Slots"/> is aligned with.</summary>
    // Safe: only read for a usable entity, and IsUsable requires a property for every column.
    public IReadOnlyList<PropertyMetadata> ColumnProperties => properties!;

    public bool SameValue(int column, object? a, object? b) => comparers[column](a, b);

    /// <summary>The comparer for values of <paramref name="type"/> (D-30, D-45); null equals only null.</summary>
    internal static Func<object?, object?, bool> ComparerFor(Type type)
    {
        Func<object, object, bool> exact =
            type == typeof(decimal) ? (a, b) => (decimal)a == (decimal)b
            : type == typeof(DateTime) ? (a, b) => ((DateTime)a).Ticks == ((DateTime)b).Ticks && ((DateTime)a).Kind == ((DateTime)b).Kind
            : type == typeof(DateTimeOffset) ? (a, b) => ((DateTimeOffset)a).Ticks == ((DateTimeOffset)b).Ticks && ((DateTimeOffset)a).Offset == ((DateTimeOffset)b).Offset
            : type == typeof(byte[]) ? (a, b) => ((byte[])a).AsSpan().SequenceEqual((byte[])b)
            : type == typeof(string) ? (a, b) => string.Equals((string)a, (string)b, StringComparison.Ordinal)
            : (a, b) => a.Equals(b);
        return (a, b) => a is null || b is null ? a is null && b is null : exact(a, b);
    }
}

/// <summary>A sequential property of an entity: its column, its metadata and the columns of its series fields in declared order.</summary>
internal sealed record SequentialColumn(int Column, PropertyMetadata Property, IReadOnlyList<int> SeriesColumns);
