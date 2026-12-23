using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>The provider-neutral schema of one migration stream at one point in time (D-68, MG-02).</summary>
/// <remarks>
/// Names have no application table prefix (D-56): the prefix is a deployment setting. Entities and fields are identified by their
/// stable IDs and field numbers (D-37), never by name, so a rename is recognised exactly. Entity and field order here is the order
/// the model produced; <see cref="StreamSnapshotCodec"/> writes them in a canonical order.
/// </remarks>
internal sealed class StreamSnapshot
{
    public StreamSnapshot(string stream, IEnumerable<EntitySnapshot> entities, IEnumerable<LinkSnapshot>? links = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentNullException.ThrowIfNull(entities);
        Stream = stream;
        Entities = entities.ToArray();
        Links = (links ?? []).ToArray();
    }

    /// <summary>The stream ID, set once and never changed (migrations.md).</summary>
    public string Stream { get; }

    /// <summary>The entities of the stream.</summary>
    public IReadOnlyList<EntitySnapshot> Entities { get; }

    /// <summary>The link tables of the many-to-many associations between entities of the stream, each named by its association (D-83).</summary>
    public IReadOnlyList<LinkSnapshot> Links { get; }

    /// <summary>Whether the model is in tenant mode (D-88, P1.F10.3a).</summary>
    /// <remarks>
    /// The entities and links are described without the hidden tenant column: it follows from this flag. The flag is written only when
    /// it is on, so the snapshot, and its hash, of a model without tenant mode is what it was before.
    /// </remarks>
    public bool TenantMode { get; init; }

    /// <summary>Whether the model is in company mode (D-88, D-157, card P1.F10.5b).</summary>
    /// <remarks>
    /// Company mode gives FrankenSPO's counter table a hidden company column even when no class is company-owned, so the scaffolder needs
    /// the mode, not only the owned classes, to see a migration that turns it on or off. Written only when on, so the snapshot, and its
    /// hash, of a model without company mode is what it was before.
    /// </remarks>
    public bool CompanyMode { get; init; }

    /// <summary>The read-only database views of the stream (card P1.F19.5a, D-100); empty when none.</summary>
    public IReadOnlyList<ViewSnapshot> Views { get; init; } = [];
}

/// <summary>One view in a stream snapshot: its ID, unprefixed name, canonical definition hash, columns, and dependencies (card P1.F19.5a).</summary>
internal sealed record ViewSnapshot(Guid Id, string Name, string DefinitionHash, IReadOnlyList<ViewColumnSnapshot> Columns,
    IReadOnlyList<string> SourceTables, IReadOnlyList<string> DependsOn);

/// <summary>One column of a view snapshot: its name and storage type (card P1.F19.5a).</summary>
internal sealed record ViewColumnSnapshot(string Name, string StorageType);

/// <summary>One entity: its ID, its table name without the application prefix, its key, fields and constraints.</summary>
internal sealed class EntitySnapshot
{
    public EntitySnapshot(Guid id, string table, IEnumerable<int> primaryKey, IEnumerable<FieldSnapshot> fields,
        IEnumerable<ForeignKeySnapshot> foreignKeys, IEnumerable<IEnumerable<int>> uniqueKeys, IEnumerable<IEnumerable<int>>? indexes = null,
        IEnumerable<IndexSnapshot>? indexDefinitions = null)
    {
        IndexDefinitions = (indexDefinitions ?? []).ToArray();
        Indexes = (indexes ?? []).Select(index => (IReadOnlyList<int>)index.ToArray()).ToArray();
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        Id = id;
        Table = table;
        PrimaryKey = primaryKey.ToArray();
        Fields = fields.ToArray();
        ForeignKeys = foreignKeys.ToArray();
        UniqueKeys = uniqueKeys.Select(key => (IReadOnlyList<int>)key.ToArray()).ToArray();
    }

    /// <summary>The stable entity ID (D-37).</summary>
    public Guid Id { get; }

    /// <summary>The table name without the application prefix.</summary>
    public string Table { get; }

    /// <summary>The field numbers of the primary key, in key order.</summary>
    public IReadOnlyList<int> PrimaryKey { get; }

    /// <summary>The fields, one per column.</summary>
    public IReadOnlyList<FieldSnapshot> Fields { get; }

    /// <summary>The references, including those whose generated foreign-key constraint is suppressed.</summary>
    public IReadOnlyList<ForeignKeySnapshot> ForeignKeys { get; }

    /// <summary>The field sets of the unique indexes that cover every row and have the name of the convention (one-to-one references, D-66), each in declared order.</summary>
    public IReadOnlyList<IReadOnlyList<int>> UniqueKeys { get; }

    /// <summary>The field sets of the plain indexes that have the name of the convention: one per reference without a unique key (D-83), each in declared order.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Indexes { get; }

    /// <summary>Every other index: one with a condition or with a name of its own (D-130).</summary>
    /// <remarks>
    /// Kept apart from <see cref="UniqueKeys"/> and <see cref="Indexes"/> so that the snapshot, and its hash, of a model without
    /// such an index is what it was before indexes had a shape.
    /// </remarks>
    public IReadOnlyList<IndexSnapshot> IndexDefinitions { get; }

    /// <summary>The sequential properties (D-87): each with its number field, its series fields in order and the name of its unique index.</summary>
    /// <remarks>
    /// The index itself is one of the indexes above. This entry says that the number is assigned from a counter and by which
    /// series, so adding, changing or removing <c>[SpoSequential]</c> changes the snapshot also where an equal index stays.
    /// </remarks>
    public IReadOnlyList<SequentialSnapshot> Sequentials { get; init; } = [];

    /// <summary>Whether the database generates the key of the table (<c>[SpoDatabaseKey]</c>, D-135, card P1.F20.1).</summary>
    /// <remarks>Written only when true, so the snapshot, and its hash, of a model without a generated key is what it was before.</remarks>
    public bool KeyGenerated { get; init; }

    /// <summary>Whether the entity is company-owned in a model in company mode (D-156, card P1.F10.5a-1).</summary>
    /// <remarks>
    /// The fields are described without the hidden company column: it follows from this flag. Written only when true, so the snapshot,
    /// and its hash, of a model without company mode is what it was before. A class whose flag changes between two snapshots is switched
    /// with <c>MarkCompanyOwned</c> or <c>UnmarkCompanyOwned</c> (D-159).
    /// </remarks>
    public bool CompanyOwned { get; init; }
}

/// <summary>A sequential property: the field of the number, the series fields in <c>SeriesBy</c> order, and the name of the unique index (no application prefix).</summary>
internal sealed record SequentialSnapshot(int Number, IReadOnlyList<int> SeriesFields, string Index);

/// <summary>An index with a shape of its own: its fields in order, whether it is unique, the rows it covers, and its name when that is not the convention's.</summary>
/// <param name="Name">The declared name without any application prefix, or null for the name of the convention (which depends on the provider's name length).</param>
/// <param name="Fields">The field numbers of the indexed columns, in order.</param>
/// <param name="Unique">Whether the index is unique.</param>
/// <param name="Condition">The terms of the condition, all of which must hold; empty for every row.</param>
internal sealed record IndexSnapshot(string? Name, IReadOnlyList<int> Fields, bool Unique, IReadOnlyList<IndexTermSnapshot> Condition);

/// <summary>One term of an index condition: the field, the operator by name, and the constant (a <see cref="bool"/>, a <see cref="long"/>, or null).</summary>
internal sealed record IndexTermSnapshot(int Field, string Operator, object? Value);

/// <summary>One field: its number, column, storage type and format, and the decimal precision and scale when declared (D-67).</summary>
/// <param name="Number">The stable field number (D-37); a base column uses its reserved number (D-43).</param>
/// <param name="Column">The column name without any application prefix (the naming convention and explicit names are already applied).</param>
/// <param name="StorageType">The neutral storage type, by name.</param>
/// <param name="Nullable">Whether the column accepts null.</param>
/// <param name="Format">The storage format that applies to the type (GUID, date-time, offset, decimal, or text enum); null when none applies.</param>
/// <param name="Precision">The declared decimal precision, or null.</param>
/// <param name="Scale">The declared decimal scale, or null.</param>
/// <param name="EnumMembers">The stored names and values of a text enum, or null for any other field.</param>
internal sealed record FieldSnapshot(int Number, string Column, string StorageType, bool Nullable, string? Format, int? Precision, int? Scale,
    IReadOnlyList<SpoEnumMember>? EnumMembers)
{
    /// <summary>The declared length of a text field, or null when it has none (D-130).</summary>
    public int? MaxLength { get; init; }

    /// <summary>The collation of a text field (<c>unicode</c> or a culture name), or null for the provider's default (D-154).</summary>
    public string? Collation { get; init; }

    /// <summary>Whether <see cref="Collation"/> ignores case (D-154); false without a collation.</summary>
    public bool CollationIgnoresCase { get; init; }

    public SpoColumnDefaultExpressions? ColumnDefault { get; init; }
}

/// <summary>A foreign key: the referring fields, the target entity by ID, and the target's key fields in the same order (D-63).</summary>
/// <summary>
/// The link table of a many-to-many association: identified by the association name, never by its table name, so a rename of the
/// table is seen as a rename. Each column holds the <c>Id</c> of one end and takes its type from that entity's key.
/// </summary>
internal sealed record LinkSnapshot(string Association, string Table, Guid First, string FirstColumn, Guid Second, string SecondColumn);

internal sealed record ForeignKeySnapshot(IReadOnlyList<int> Fields, Guid References, IReadOnlyList<int> ReferencedFields)
{
    internal bool GenerateConstraint { get; init; } = true;
}

/// <summary>Builds the snapshot of a stream from the compiled model, through the same schema the database would get (D-34).</summary>
internal static class StreamSnapshotBuilder
{
    /// <summary>Builds the snapshot of <paramref name="model"/>'s entities as the stream <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream ID.</param>
    /// <param name="model">The compiled model whose entities belong to the stream.</param>
    /// <param name="convention">The naming convention of the model (D-48).</param>
    /// <param name="formats">The storage formats of the model (D-50, D-67).</param>
    /// <param name="baseObject">The base-object switches of the model (D-52).</param>
    /// <param name="tenantMode">Whether the model is in tenant mode (D-88); the schema is described without the tenant column.</param>
    /// <param name="companyMode">Whether the model is in company mode (D-156); a company-owned entity is marked, and described without the company column.</param>
    public static StreamSnapshot Build(string stream, CompiledModel model, SpoNamingConvention convention, SpoStorageFormats formats, SpoBaseObjectOptions baseObject,
        bool tenantMode = false, bool companyMode = false, string? databaseSchema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentNullException.ThrowIfNull(baseObject);

        // No application prefix: the schema is built without one, so every name is the model's own (D-56).
        var omitted = new List<(string Table, SchemaForeignKey Key)>();
        var schema = SchemaBuilder.Build(model, out var links, convention, formats, baseObject, schema: databaseSchema, omittedForeignKeys: omitted);
        var omittedByTable = omitted.ToLookup(static pair => pair.Table, static pair => pair.Key, StringComparer.Ordinal);
        var entities = model.Entities;

        // Field number of each column, and the entity behind each table. SchemaBuilder emits one table per root and per own-table class, in order;
        // the parent-table classes of a hierarchy add their columns to the table of an ancestor (D-84, card P1.F2b.2). Card P1.F2b.3 gives a
        // derived class's columns to the stream of the derived class; until then the table's owner describes all of them.
        var map = SchemaBuilder.TableMap.Of(entities);
        var numbersByTable = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var entityByTable = new Dictionary<string, EntityMetadata>(StringComparer.Ordinal);
        var membersByTable = new List<int>[entities.Count == 0 ? 0 : map.Own.Max() + 1]; // entity indexes
        for (var i = 0; i < entities.Count; i++)
            (membersByTable[map.Own[i]] ??= []).Add(i);
        // The entity tables come first; the link tables behind them are described by their association.
        for (var t = 0; t < membersByTable.Length; t++)
        {
            var table = schema.Tables[t];
            var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
            // A switched-off base column has no column, so two properties can only share a name in hand-written metadata; the first one wins.
            foreach (var member in membersByTable[t])
                foreach (var property in entities[member].Properties.Where(p => SchemaBuilder.IsOwn(entities[member], p) || (p.Number == BaseFieldNumbers.Id && p.ClrName == "Id")))
                {
                    var root = entities[map.RootEntity[member]];
                    // Card P1.F2b.11: a complex value type has no column; its members are identified by (owner field number, member field number).
                    if (property.ValueType is not null)
                        foreach (var (_, number, column) in PropertyColumns.MembersOf(property, root, baseObject, convention))
                            numbers.TryAdd(column, number);
                    else
                        numbers.TryAdd(PropertyColumns.Of(property, root, baseObject, convention), property.Number);
                }
            if (table.Columns.Any(c => c.Name == SchemaBuilder.TypeColumn))
                numbers[SchemaBuilder.TypeColumn] = BaseFieldNumbers.SpoType;
            // Card P1.F20.7: the application's own type column stands where spo_type would.
            foreach (var column in table.Columns.Where(static c => c.IsLegacyType))
                numbers[column.Name] = BaseFieldNumbers.SpoType;
            // Card P1.F16.5: the hidden hash column of a searchable protected field is identified by a number derived from its field's.
            foreach (var column in table.Columns)
                if (column.SearchOf is { } protectedColumn && numbers.TryGetValue(protectedColumn, out var protectedNumber))
                    numbers[column.Name] = SearchNumbers.Of(protectedNumber);
            numbersByTable[table.Name] = numbers;
            entityByTable[table.Name] = entities[OwnerOf(entities, membersByTable[t])];
        }

        var snapshots = new List<EntitySnapshot>(membersByTable.Length);
        for (var t = 0; t < membersByTable.Length; t++)
        {
            var table = schema.Tables[t];
            var owner = entities[OwnerOf(entities, membersByTable[t])];
            var numbers = numbersByTable[table.Name];
            var fields = table.Columns.Select(column => new FieldSnapshot(
                numbers[column.Name],
                column.Name,
                column.StorageType.ToString(),
                column.IsNullable,
                FormatOf(column),
                column.StorageType == SpoStorageType.Decimal ? column.Precision : null,
                column.StorageType == SpoStorageType.Decimal ? column.Scale : null,
                column.EnumFormat.IsText() && column.EnumMembers is not null ? column.EnumMembers.ToArray() : null)
            {
                MaxLength = column.StorageType is SpoStorageType.String or SpoStorageType.Binary ? column.MaxLength : null,
                Collation = column.StorageType == SpoStorageType.String ? column.Collation : null,
                CollationIgnoresCase = column.StorageType == SpoStorageType.String && column.Collation is not null && column.CollationIgnoresCase,
                ColumnDefault = column.DeclaredDefault,
            });

            ForeignKeySnapshot Reference(SchemaForeignKey key, bool generateConstraint) =>
                new(key.Columns.Select(column => numbers[column]).ToArray(),
                    entityByTable[key.ReferencedTable].Id.Value,
                    key.ReferencedColumns.Select(column => numbersByTable[key.ReferencedTable][column]).ToArray())
                { GenerateConstraint = generateConstraint };

            var foreignKeys = table.ForeignKeys.Select(key => Reference(key, true))
                .Concat(omittedByTable[table.Name].Select(key => Reference(key, false)));

            var primaryKey = table.PrimaryKey.Select(column => numbers[column]);
            var uniqueKeys = new List<IEnumerable<int>>();
            var indexes = new List<IEnumerable<int>>();
            var definitions = new List<IndexSnapshot>();
            foreach (var index in table.Indexes)
            {
                var indexFields = index.Columns.Select(column => numbers[column]).ToArray();
                var conventional = index.Name == SchemaNames.Index(table.Name, index.Columns, model.MaxIdentifierLength, index.IsUnique);
                if (conventional && index.Condition is null)
                    (index.IsUnique ? uniqueKeys : indexes).Add(indexFields);
                else
                    definitions.Add(new IndexSnapshot(conventional ? null : index.Name, indexFields, index.IsUnique,
                        (index.Condition?.Terms ?? []).Select(term => new IndexTermSnapshot(numbers[term.Column], term.Operator.ToString(), term.Value)).ToArray()));
            }
            var sequentials = new List<SequentialSnapshot>();
            foreach (var property in membersByTable[t].SelectMany(member => entities[member].Properties.Where(p => SchemaBuilder.IsOwn(entities[member], p))))
            {
                if (property.Sequential is not { } sequential)
                    continue;
                var byNumber = numbers.ToDictionary(pair => pair.Value, pair => pair.Key);
                var columns = sequential.SeriesFieldNumbers.Append(property.Number).Select(number => byNumber[number]).ToArray();
                sequentials.Add(new SequentialSnapshot(property.Number, sequential.SeriesFieldNumbers.ToArray(),
                    SchemaNames.Index(table.Name, columns, model.MaxIdentifierLength, unique: true)));
            }
            snapshots.Add(new EntitySnapshot(owner.Id.Value, table.Name, primaryKey, fields, foreignKeys, uniqueKeys, indexes, definitions) 
            {
                Sequentials = sequentials, CompanyOwned = companyMode && owner.CompanyOwned, KeyGenerated = table.Columns.Any(static c => c.IsGenerated),
            });
        }
        return new StreamSnapshot(stream, snapshots, links.Select(static link =>
            new LinkSnapshot(link.AssociationName, link.Table.Name, link.First.Id.Value, link.FirstColumn, link.Second.Id.Value, link.SecondColumn)))
        {
            TenantMode = tenantMode,
            CompanyMode = companyMode,
        };
    }

    // The class that has the table (a root or an own-table class), not one of the parent-table classes that add columns to it (D-84).
    private static int OwnerOf(IReadOnlyList<EntityMetadata> entities, List<int> members) =>
        members.First(i => entities[i].Hierarchy is not { Mode: SpoInheritance.ParentTable });

    // The format that applies to the column's type; a format of another type is not part of the snapshot, so it never changes the hash.
    private static string? FormatOf(SchemaColumn column)
    {
        if (column.EnumFormat.IsText())
            return column.EnumFormat.ToString();
        return column.StorageType switch
        {
            SpoStorageType.Guid => column.GuidFormat.ToString(),
            SpoStorageType.DateTime => column.DateTimeFormat.ToString(),
            SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat.ToString(),
            SpoStorageType.Decimal => column.DecimalFormat.ToString(),
            _ => null,
        };
    }
}
