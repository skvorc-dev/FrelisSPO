using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>One table of a <see cref="SchemaModel"/>.</summary>
/// <remarks>
/// Immutable; the lists are copied. It describes foreign keys and unique constraints for creation only: CheckOnly neither requires
/// nor checks them (D-63, D-83). Its <see cref="Indexes"/> are created and checked (D-130).
/// </remarks>
public sealed class SchemaTable
{
    /// <summary>Creates the table description.</summary>
    /// <param name="name">The table name.</param>
    /// <param name="columns">The columns in order.</param>
    /// <param name="primaryKey">The names of the primary-key columns; empty when there is none yet.</param>
    public SchemaTable(string name, IEnumerable<SchemaColumn> columns, IEnumerable<string>? primaryKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(columns);
        Name = name;
        Columns = new ReadOnlyCollection<SchemaColumn>(columns.ToArray());
        PrimaryKey = new ReadOnlyCollection<string>(primaryKey?.ToArray() ?? []);
    }

    /// <summary>The table name; for a table in a named schema the key <c>schema.table</c>, as every statement and migration names it (D-135).</summary>
    public string Name { get; }

    /// <summary>The named schema of the table, or null for the provider's default schema (D-135).</summary>
    public string? Schema => QualifiedName.SchemaOf(Name);

    /// <summary>The columns in order.</summary>
    public IReadOnlyList<SchemaColumn> Columns { get; }

    /// <summary>The primary-key column names; empty when there is none.</summary>
    public IReadOnlyList<string> PrimaryKey { get; }

    /// <summary>The foreign keys a created table declares, without an <c>ON DELETE</c> action; empty when there are none.</summary>
    public IReadOnlyList<SchemaForeignKey> ForeignKeys
    {
        get => foreignKeys;
        init => foreignKeys = new ReadOnlyCollection<SchemaForeignKey>((value ?? throw new ArgumentNullException(nameof(value))).ToArray());
    }

    /// <summary>The column sets a created table declares <c>UNIQUE</c>, besides the primary key; empty when there are none.</summary>
    /// <remarks>
    /// A table built from the model has none: the unique key of a one-to-one reference is a unique <see cref="SchemaIndex"/> in
    /// <see cref="Indexes"/>. Only a table a migration creates with <c>uniqueKeys</c> carries them.
    /// </remarks>
    public IReadOnlyList<IReadOnlyList<string>> UniqueKeys
    {
        get => uniqueKeys;
        init => uniqueKeys = new ReadOnlyCollection<IReadOnlyList<string>>(
            (value ?? throw new ArgumentNullException(nameof(value))).Select(k => (IReadOnlyList<string>)new ReadOnlyCollection<string>(k.ToArray())).ToArray());
    }

    /// <summary>The indexes of the table; empty when there are none.</summary>
    /// <remarks>
    /// One per reference column that has a foreign key (D-83), so the rows that refer to a target are found without a scan; unique
    /// for a one-to-one reference, and then only over rows that are not soft-deleted when the class has soft delete.
    /// </remarks>
    public IReadOnlyList<SchemaIndex> Indexes
    {
        get => indexes;
        init => indexes = new ReadOnlyCollection<SchemaIndex>((value ?? throw new ArgumentNullException(nameof(value))).ToArray());
    }

    /// <summary>
    /// The hidden tenant column this table starts with in tenant mode (D-88, card P1.F10.3a), or null. A provider reads it for limits
    /// that depend on it: on SQL Server a key string without a declared length is 442 characters instead of 450, so the key with the
    /// tenant column stays inside 900 bytes. Internal until card P1.F10.4.
    /// </summary>
    internal string? TenantColumn { get; init; }

    /// <summary>A generated many-to-many link table, whose database rows represent only pairs of keys.</summary>
    internal bool IsGeneratedLinkTable { get; init; }

    internal AuditTableKind AuditKind { get; init; }

    /// <summary>
    /// The hidden company column of a company-owned table (D-88, D-156, card P1.F10.5a-1), or null. It follows the tenant column, and
    /// <see cref="UniqueKeys"/> holds ([tenant,] company, <c>Id</c>), the target of every reference to the table.
    /// </summary>
    internal string? CompanyColumn { get; init; }

    /// <summary>
    /// The hidden company columns of joined company-owned sources in a view (card P1.F19.4, D-100), or null. Filtered at query time as
    /// <c>(col IS NULL OR col IN (...))</c> so a LEFT JOIN that matched nothing keeps the row while an inactive company's match drops it.
    /// </summary>
    internal IReadOnlyList<string>? JoinedCompanyColumns { get; init; }

    /// <summary>
    /// Whether the table belongs to a model in company mode (card P1.F10.5a-1), company-owned or not. On SQL Server a key string without
    /// a declared length is then 434 characters with tenant mode (442 without), the same in every table, so a reference column has the
    /// length of the key it refers to and a key with the tenant and the company column stays inside 900 bytes.
    /// </summary>
    internal bool CompanyMode { get; init; }

    /// <summary>
    /// For the ObjectSpace's view of an entity table in tenant mode (card P1.F10.4): the stored table, with the hidden tenant column.
    /// The view has no tenant column and its key is the entity's own; only Core's row scope sends statements, always for the stored table.
    /// </summary>
    internal SchemaTable? StoredTable { get; init; }

    /// <summary>
    /// D-84, card P1.F2b.5: for the view of a class of a hierarchy across its tables, the real table its reads go to (the root's table, a view
    /// without hidden columns): every column, the type column included, so each row names the class it is an object of.
    /// </summary>
    internal SchemaTable? ReadAs { get; init; }

    /// <summary>The type condition every read of such a view carries: null for a root, the class and its descendants for a derived class.</summary>
    internal Query.SpoPredicate? TypeFilter { get; init; }

    /// <summary>The joined tables of a read of a hierarchy class with own tables (card P1.F2b.6); null for a table read alone.</summary>
    internal SchemaReadShape? Shape { get; init; }

    /// <summary>
    /// For a keyed statement on a company-owned table (card P1.F10.5a-2): the active companies of the ObjectSpace, which the renderer adds
    /// to the key as a condition, so a row of a company that is not active is not found, as in a filtered query (D-157 (1)). Null on every
    /// table of the model; only Core's row scope sets it, on its own copy of the stored table.
    /// </summary>
    internal IReadOnlyList<Guid>? CompanyScope { get; init; }

    /// <summary>A keyed statement of a system ObjectSpace that sees every company of its tenant (card P1.F10.10): no company condition, on purpose.</summary>
    internal bool AllCompanies { get; init; }

    /// <summary>
    /// For a keyed statement (card P1.F10.7): the query filter of its operation, which the renderer adds behind the key and the companies,
    /// so a row the filter hides is not read, changed or deleted. Null on every table of the model; only Core's row scope sets it, on its
    /// own copy of the stored table.
    /// </summary>
    internal Query.SpoPredicate? RowFilter { get; init; }

    /// <summary>The columns the read by key selects as <c>NULL</c>: not granted to the context (card P1.F10.9); null for none.</summary>
    internal IReadOnlyList<string>? Withheld { get; init; }

    /// <summary>
    /// The same table with its legacy delete marker read as the integer it is (D-135), also in the table a statement of this view goes to,
    /// and with everything else a scoped statement reads of it.
    /// </summary>
    internal SchemaTable WithRawDeleteMarker() => new(Name, Columns.Select(static c => c.IsDeleteMarker ? c with { IsDeleteMarker = false } : c), PrimaryKey)
    {
        ForeignKeys = ForeignKeys, UniqueKeys = UniqueKeys, Indexes = Indexes, TenantColumn = TenantColumn, CompanyColumn = CompanyColumn,
        CompanyMode = CompanyMode, StoredTable = StoredTable?.WithRawDeleteMarker(), ReadAs = ReadAs?.WithRawDeleteMarker(), TypeFilter = TypeFilter,
        Shape = Shape, JoinedCompanyColumns = JoinedCompanyColumns, CompanyScope = CompanyScope, AllCompanies = AllCompanies, RowFilter = RowFilter,
        Withheld = Withheld,
    };

    private IReadOnlyList<SchemaIndex> indexes = [];
    private IReadOnlyList<SchemaForeignKey> foreignKeys = [];
    private IReadOnlyList<IReadOnlyList<string>> uniqueKeys = [];
}
