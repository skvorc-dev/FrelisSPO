using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The one pipeline that scopes the statements of an ObjectSpace to its rows (D-88, card P1.F10.4): in tenant mode every statement on
/// an entity table carries the ObjectSpace's tenant, as the first condition of a filter, as a part of a key, or as the stamped value of
/// an insert. The company scope (card P1.F10.5a-2) and the query-filter seam (card P1.F10.7) join here; later cards add global filters.
/// </summary>
/// <remarks>
/// The ObjectSpace works with a view of an entity table that has no tenant column (<see cref="SchemaTable.StoredTable"/>); this type
/// maps it to the stored table, so every statement for it passes here. The renderer refuses a query on a tenant table without the scope
/// and a keyed statement or insert without the tenant column (SPO1153), on every provider, so a path that skips the pipeline cannot run.
/// The tenant is a typed <see cref="Guid"/> parameter, never text. Without a tenant (a system ObjectSpace) a tenant table is refused.
/// A link table of a many-to-many association and the counter table of the sequential numbers have no view: they are stored tables
/// with the tenant column, and their statements pass here too (card P1.F10.4b): a link row is stamped and deleted by its key with
/// the tenant, and a counter statement carries the tenant for its counter row and for the <c>MAX</c> over the entity's rows.
/// <para>
/// In company mode (card P1.F10.5a-2, D-157) a company-owned table also has a hidden company column, which the view leaves out too. A
/// query on it gets the active companies as its next condition, behind the tenant's; a keyed statement on an entity row, whose key is its
/// <c>Id</c> alone (D-156), gets them as a condition behind the key, so a row of a company that is not active is not found; a link row
/// carries its company in its key. An insert is stamped with the company the ObjectSpace chose for the row. The companies are typed
/// <see cref="Guid"/> parameters; an empty set renders false. The counters of the sequential numbers carry the company of the series too
/// (card P1.F10.5a-3, <see cref="Numbers"/>): a counter row of a company-owned class is the company's, one of any other class has the
/// empty company.
/// </para>
/// <para>
/// The query filters of the data layer (card P1.F10.7, <see cref="QueryFilterSeam"/>) come last: a query gets the read filter of each
/// entity table it reads behind its own filter (soft delete included), inside the parentheses that follow the tenant and company scope;
/// a keyed statement gets the filter of its operation (read, update or delete) as a condition behind the key and the companies. The
/// named global filters of a class (card P1.F10.7b) are the first part of that read filter, in front of the seam's own filters, and
/// restrict reads only; <see cref="Ignoring"/> leaves out the ones one query ignores, and never the tenant, the company or the seam. Not filtered, because they need
/// every row of the tenant and return no row data: the counter statements and the series queries of the numbers, the probes of the
/// delete guard (<see cref="Unfiltered"/>), and the reference update that completes an insert.
/// </para>
/// <para>
/// A keyed write of an object of a hierarchy (card P1.F2b.13) is several statements, one per table: the first carries the filters of its
/// operation of the object's class and of every class above it (see <see cref="KeyedWriteTable"/>), the others the tenant and company scope.
/// </para>
/// </remarks>
internal sealed class RowScope
{
    private readonly Guid? tenant;
    private readonly Guid[]? companies;
    // A system ObjectSpace in company mode without chosen companies (card P1.F10.10): every company of the tenant, no company condition.
    private readonly bool allCompanies;
    // The read-only system ObjectSpace across tenants (card P1.F10.10): queries select every tenant; keyed statements and inserts are refused.
    private readonly bool allTenants;
    private readonly Guid? currentCompany;
    private readonly QueryFilterSeam? seam;
    private readonly FieldGrants? grants;
    // The global filters one query leaves out (IgnoreFilter): sorted names, for the rows of one stored table.
    private SchemaTable? ignoredTable;
    private IReadOnlyList<string>? ignoredNames;
    // The stored tables for keyed statements with the active companies of a company-owned class and the query filter of the operation,
    // one copy per table, operation and scope, so a provider that keeps the last statement per table (D-107) keeps it for this scope.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(SchemaTable Table, SpoOperation? Operation, SpoPredicate? Restriction, IReadOnlyList<string>? Withheld), SchemaTable> keyed = new(KeyedComparer.Instance);
    // The keyed tables of a derived class of a hierarchy (card P1.F2b.5): one per stored table copy and type condition, each built once.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(SchemaTable Table, SpoPredicate Type), SchemaTable> typed = new(TypedComparer.Instance);

    private sealed class TypedComparer : IEqualityComparer<(SchemaTable Table, SpoPredicate Type)>
    {
        public static readonly TypedComparer Instance = new();

        public bool Equals((SchemaTable Table, SpoPredicate Type) x, (SchemaTable Table, SpoPredicate Type) y) =>
            ReferenceEquals(x.Table, y.Table) && ReferenceEquals(x.Type, y.Type);

        public int GetHashCode((SchemaTable Table, SpoPredicate Type) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Table), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Type));
    }

    private RowScope(Guid? tenant, IEnumerable<Guid>? companies = null, Guid? currentCompany = null, QueryFilterSeam? seam = null, FieldGrants? grants = null,
        bool allCompanies = false, bool allTenants = false)
    {
        this.tenant = tenant;
        this.allTenants = allTenants;
        this.seam = seam;
        this.grants = grants;
        this.allCompanies = allCompanies;
        if (companies is null)
            return;
        // Sorted, so the parameters of a statement do not depend on the order of a set.
        this.companies = [.. companies.Order()];
        this.currentCompany = currentCompany;
    }

    // The model the scope belongs to, to find the link table of a many-to-many collection (card P1.F18.11); null for the golden scopes.
    private SpoModel? model;

    /// <summary>The scope of a model without tenant mode: statements pass unchanged.</summary>
    public static RowScope None { get; } = new(null);

    /// <summary>A scope for one tenant without a model: for the golden SQL of the scoped statements.</summary>
    internal static RowScope ForTenant(Guid tenant) => new(tenant);

    /// <summary>A scope for a tenant (or none) and a set of active companies without a model: for the golden SQL of the company scope.</summary>
    internal static RowScope ForCompanies(Guid? tenant, IEnumerable<Guid> companies, Guid? currentCompany = null) => new(tenant, companies, currentCompany);

    /// <summary>The tenant of the ObjectSpace, or null.</summary>
    public Guid? Tenant => tenant;

    /// <summary>The company new top-level company-owned rows get (the context's current company), or null without company mode.</summary>
    public Guid? CurrentCompany => currentCompany;

    /// <summary>The sorted active companies of this scope, or null without company mode / when all companies are in scope.</summary>
    public IReadOnlyList<Guid>? ActiveCompanies => companies;

    /// <summary>Whether a query on a company-owned table may return rows from more than one company.</summary>
    public bool MayReturnMultipleCompanies => allCompanies || (companies is { Length: > 1 });

    /// <summary>The sole active company when this scope is restricted to exactly one company, or null otherwise.</summary>
    public Guid? SingleActiveCompany => !allCompanies && companies is [var only] ? only : null;

    /// <summary>Whether <paramref name="company"/> is one of the ObjectSpace's active companies; false without company mode.</summary>
    public bool IsActive(Guid company) => allCompanies || (companies is not null && Array.BinarySearch(companies, company) >= 0);

    /// <summary>
    /// The scope of an ObjectSpace of <paramref name="model"/> for its checked context: the tenant in tenant mode (null for a system
    /// ObjectSpace) and, in company mode, the active and the current company.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <param name="context">The context the ObjectSpace has checked already; null for a system ObjectSpace.</param>
    /// <param name="seam">The query filters of the ObjectSpace's data layer, or null without any.</param>
    /// <param name="grants">The answers of the data layer's field accesses (card P1.F10.9), or null without any.</param>
    public static RowScope For(SpoModel model, ISpoExecutionContext? context, QueryFilterSeam? seam = null, FieldGrants? grants = null)
    {
        var scope = ForCore(model, context, seam, grants);
        if (ReferenceEquals(scope, None))
            scope = new RowScope(null);
        scope.model = model;
        return scope;
    }

    /// <summary>The scope used while compiling a view definition (card P1.F19.4): all tenants and all companies so joins carry tenant equality and stored tables are resolved without per-request filters.</summary>
    public static RowScope ForViewDefinition(SpoModel model)
    {
        var scope = new RowScope(null, allCompanies: model.CompanyMode, allTenants: model.TenantMode);
        scope.model = model;
        scope.ViewDefinition = true;
        return scope;
    }

    // The definition of a view is fixed SQL that cannot name the reader's companies, so a condition over company-owned children needs a
    // company-owned owner: the foreign key keeps both in one company, and the view is restricted by the owner's.
    private bool ViewDefinition { get; set; }

    private static RowScope ForCore(SpoModel model, ISpoExecutionContext? context, QueryFilterSeam? seam, FieldGrants? grants)
    {
        var tenant = model.TenantMode ? context?.TenantId : null;
        var allTenants = model.TenantMode && context is SpoExecutionContext { IsSystem: true, AllTenants: true };
        // A system ObjectSpace without chosen companies sees every company of its tenant (card P1.F10.10).
        if (model.CompanyMode && context is { IsSystem: true, ActiveCompanyIds.Count: 0 })
            return new(tenant, seam: seam, grants: grants, allCompanies: true, allTenants: allTenants);
        if (model.CompanyMode)
            return new(tenant, (IEnumerable<Guid>?)context?.ActiveCompanyIds ?? [], context?.CurrentCompanyId, seam, grants);
        return model.TenantMode || seam is not null || grants is not null ? new(tenant, seam: seam, grants: grants, allTenants: allTenants) : None;
    }

    /// <summary>
    /// The shape of this scope for a plan cache key (card P1.F10.11b): which restrictions a read of <paramref name="info"/> carries, never
    /// a value. A plan made under one shape is never used under another, so no scope can ever take over a statement another one shaped.
    /// </summary>
    public string PlanShape(EntityInfo info)
    {
        var companyBucket = allCompanies ? "A" : companies is null ? "-" : companies.Length switch { 0 => "0", 1 => "1", _ => "n" };
        return $"{(tenant is null ? '-' : allTenants ? 'A' : 'T')}{companyBucket}{(seam?.Restricts(info) == true ? 'F' : '-')}{(seam is not null && FiltersReads(info) ? 'R' : '-')}";
    }

    /// <summary>
    /// Writes the fingerprint of this scope's filter pipeline for <paramref name="info"/> into a statement shape key (card P1.F6b.1): the
    /// tenant and company scope as a shape (never their values; the company list as a bucket), the query-filter seam's restriction and the
    /// global filters with their constants lifted and their folded booleans kept, and the field-access mask of the entity.
    /// </summary>
    /// <param name="builder">The key being built; an unknown filter node marks it uncacheable.</param>
    /// <param name="info">The entity whose statement is keyed.</param>
    public void WriteShape(Sql.StatementShapeKeyBuilder builder, EntityInfo info)
    {
        builder.Text(PlanShape(info)).Filters(Where(info.Table, null)).FieldMask(grants?.Of(info)?.ReadDenied);
    }

    /// <summary>
    /// A small number for the parts of this scope that shape a statement: whether there is a tenant, the all-tenants view, the company state and the
    /// exact length of the company list (card P1.F6b.2). Two scopes with the same code give the same statement text for the same entity.
    /// </summary>
    public int ShapeCode => (tenant is null ? 0 : allTenants ? 2 : 1) | ((allCompanies ? 1 : companies is null ? 0 : 2 + companies.Length) << 2);

    /// <summary>The answers of the field accesses (card P1.F10.9), or null without any.</summary>
    public FieldGrants? Grants => grants;

    /// <summary>
    /// This scope for one query that leaves out the global filters <paramref name="names"/> of <paramref name="info"/>'s own rows (card
    /// P1.F10.7b): a copy that shares the seam, so everything else is the same pipeline; other entities keep every filter.
    /// </summary>
    /// <param name="info">The entity the query reads.</param>
    /// <param name="names">The validated names of the filters to leave out.</param>
    public RowScope Ignoring(EntityInfo info, IEnumerable<string> names)
    {
        var copy = (RowScope)MemberwiseClone();
        copy.ignoredTable = info.Table.ReadAs is null ? Stored(info.Table) : info.Table;
        copy.ignoredNames = [.. names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return copy;
    }

    /// <summary>Whether a query filter restricts <paramref name="info"/>: such a class is read and written without typed row access, whose keyed statements take no condition.</summary>
    public bool Filters(EntityInfo info) => seam?.Restricts(info) ?? false;

    /// <summary>The query filters of the ObjectSpace's data layer and the global filters of its classes, or null without any (card P1.F10.8 reads them).</summary>
    public QueryFilterSeam? Seam => seam;

    /// <summary>Whether a query filter restricts the reads of <paramref name="info"/>.</summary>
    public bool FiltersReads(EntityInfo info) => seam?.For(info, SpoOperation.Read) is not null;

    /// <summary>Whether a query filter restricts the updates or the deletes (a soft delete is one) of <paramref name="info"/>: its keyed write statement carries a condition behind the key (card P1.F6.3c).</summary>
    public bool RestrictsWrites(EntityInfo info, SpoWriteOperation? exactWrite) => exactWrite switch
    {
        SpoWriteOperation.Restore => seam?.For(info, SpoOperation.Update, exactWrite: exactWrite) is not null,
        SpoWriteOperation.Purge => seam?.For(info, SpoOperation.Delete, exactWrite: exactWrite) is not null,
        _ => seam is not null && (seam.For(info, SpoOperation.Update) is not null || seam.For(info, SpoOperation.Delete) is not null),
    };

    /// <summary>
    /// The view of an entity table without the hidden tenant and company columns and the hidden keyed-hash columns of searchable protected fields (card
    /// P1.F16.5), or <paramref name="table"/> when it has none.
    /// </summary>
    public static SchemaTable View(SchemaTable table)
    {
        if (table.TenantColumn is null && table.CompanyColumn is null && table.JoinedCompanyColumns is null && !HasSearchColumns(table))
            return table;
        return new SchemaTable(table.Name, table.Columns.Where(c => !IsHidden(table, c.Name)), table.PrimaryKey.Where(k => !IsHidden(table, k)))
        {
            ForeignKeys = table.ForeignKeys,
            UniqueKeys = table.UniqueKeys,
            Indexes = table.Indexes,
            TenantColumn = table.TenantColumn,
            CompanyColumn = table.CompanyColumn,
            JoinedCompanyColumns = table.JoinedCompanyColumns,
            CompanyMode = table.CompanyMode,
            StoredTable = table,
        };
    }

    private static bool Is(string column, string tenant) => string.Equals(column, tenant, StringComparison.Ordinal);

    private static bool IsHidden(SchemaTable table, string column) =>
        (table.TenantColumn is { } tenant && Is(column, tenant))
        || (table.CompanyColumn is { } company && Is(column, company))
        || (table.JoinedCompanyColumns is { } joined && joined.Contains(column, StringComparer.Ordinal))
        || IsSearch(table, column);

    // The hash columns come last in a table (SchemaBuilder), so the view's columns and the tenant and company columns keep their places.
    private static bool IsSearch(SchemaTable table, string column) =>
        HasSearchColumns(table) && table.Columns.Any(c => c.SearchOf is not null && Is(c.Name, column));

    private static bool HasSearchColumns(SchemaTable table)
    {
        // An indexed loop: an enumerator of the interface would allocate on every query.
        var columns = table.Columns;
        for (var i = 0; i < columns.Count; i++)
            if (columns[i].SearchOf is not null)
                return true;
        return false;
    }

    // The schema positions of the hidden tenant and company columns of a stored table, ascending.
    private static int[] HiddenPositions(SchemaTable stored)
    {
        var positions = new List<int>(2);
        for (var i = 0; i < stored.Columns.Count; i++)
            if (IsHidden(stored, stored.Columns[i].Name) && stored.Columns[i].SearchOf is null)
                positions.Add(i);
        return [.. positions];
    }

    // The schema positions of the hash columns of a stored table, ascending.
    private static int[] SearchPositions(SchemaTable stored)
    {
        var positions = new List<int>(2);
        for (var i = 0; i < stored.Columns.Count; i++)
            if (stored.Columns[i].SearchOf is not null)
                positions.Add(i);
        return [.. positions];
    }

    // The stored table a keyed statement is sent for: with the active companies when the table is company-owned and its key is the Id
    // alone, and with the query filter of the operation (card P1.F10.7); null operation: a system write that is not filtered.
    internal SchemaTable KeyedTable(SchemaTable table, SpoOperation? operation = SpoOperation.Read, SpoWriteOperation? exactWrite = null,
        bool includeDelayed = false)
    {
        // D-84, card P1.F2b.5: a hierarchy class's view is read by key from its root's table, with the class's type condition beside the rest.
        // Card P1.F2b.10: the restriction is the class's (its view's), with the classes above and below it, not its root's.
        var restriction = operation is { } op ? seam?.For(table, op, exactWrite: exactWrite) : null;
        // Card P1.F18.11: a keyed statement has no alias for the children's correlation; such a filter is SPO1013, never a half-scoped statement.
        if (CollectionConditions.Contains(restriction))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(CollectionName(restriction) ?? "collection");
        // Card P1.F18.25: nor is a subtype condition scoped for a keyed statement: refused, never sent without the subtype's own rules.
        if (SubtypeConditions.Contains(restriction))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(SubtypeConditions.NameOf(restriction) ?? "is");
        // Only the read by key selects columns; the columns not granted to the context are selected as NULL there (card P1.F10.9).
        var withheld = operation == SpoOperation.Read ? WithheldOf(table, includeDelayed) : null;
        if (table.ReadAs is { } read)
        {
            var inner = Keyed(read, operation, restriction, withheld);
            return table.TypeFilter is not { } type ? inner : typed.GetOrAdd((inner, type), static key => WithTypeFilter(key.Table, key.Type));
        }
        return Keyed(table, operation, restriction, withheld);
    }

    // The columns a read of whole rows of the table selects as NULL: the ones the context may not read (card P1.F10.9) and the delayed ones, which are loaded
    // when they are read (card P1.F5e.1). The list is the same instance every time, because the keyed tables below are told apart by it.
    private IReadOnlyList<string>? WithheldOf(SchemaTable table, bool includeDelayed = false)
    {
        var denied = grants?.Withheld(table);
        if (includeDelayed || model?.EntityOfTable(table) is not { ReadDelayedColumnNames: { } delayed } info)
            return denied;
        return denied is null ? delayed : info.WithheldWithDelayed(denied);
    }

    private SchemaTable Keyed(SchemaTable table, SpoOperation? operation, SpoPredicate? restriction, IReadOnlyList<string>? withheld)
    {
        var stored = Stored(table);
        var scoped = (stored.CompanyColumn is { } company && !stored.PrimaryKey.Contains(company, StringComparer.Ordinal))
            || stored.JoinedCompanyColumns is { Count: > 0 };
        if (!scoped && restriction is null && withheld is null)
            return stored;
        if (scoped && companies is null && !allCompanies)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(stored.Name));
        // One copy without a filter (the company scope alone) and one per filtered operation, restriction and withheld columns: the
        // classes of a hierarchy share their stored table, and the seam and the grants keep one answer per class (card P1.F2b.10).
        return keyed.GetOrAdd((stored, restriction is null && withheld is null ? null : operation, restriction, withheld),
            static (key, state) => Copy(key.Table, state.Companies, state.Restriction, state.Withheld, state.All),
            (Companies: scoped ? companies : null, Restriction: restriction, Withheld: withheld, All: scoped && allCompanies));
    }

    /// <summary>A keyed table with a hierarchy class's type condition in front of its row filter (card P1.F2b.5); also the typed read's (P1.F2b.6b).</summary>
    internal static SchemaTable WithTypeFilter(SchemaTable table, SpoPredicate type) =>
        Copy(table, table.CompanyScope, table.RowFilter is null ? type : new SpoAndPredicate(type, table.RowFilter), table.Withheld, table.AllCompanies);

    private static SchemaTable Copy(SchemaTable s, IReadOnlyList<Guid>? companies, SpoPredicate? restriction, IReadOnlyList<string>? withheld,
        bool allCompanies = false) => new(s.Name, s.Columns, s.PrimaryKey)
    {
        ForeignKeys = s.ForeignKeys,
        UniqueKeys = s.UniqueKeys,
        Indexes = s.Indexes,
        TenantColumn = s.TenantColumn,
        CompanyColumn = s.CompanyColumn,
        JoinedCompanyColumns = s.JoinedCompanyColumns,
        CompanyMode = s.CompanyMode,
        CompanyScope = companies,
        RowFilter = restriction,
        Withheld = withheld,
        AllCompanies = allCompanies,
        Shape = s.Shape, // card P1.F2b.6: a keyed read of a hierarchy class joins the same tables as its query
    };

    // The restriction of the first keyed write statement of a hierarchy object, one instance per class, operation and form (card P1.F2b.13).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(EntityInfo Info, SpoOperation Operation, bool Plain, SpoWriteOperation? ExactWrite), SpoPredicate?> writeChecks = new();

    /// <summary>
    /// The stored table of the first keyed write statement of an object of the hierarchy class <paramref name="checkedAs"/> (card P1.F2b.13):
    /// besides the key and the scope it carries the filters of <paramref name="operation"/> of the class and of every class above it, and the
    /// class's type condition. A row they hide is not matched, so the write finds no row.
    /// </summary>
    /// <remarks>
    /// Only the first statement carries it: it runs while every table of the object still has its row and nothing of the object is written
    /// yet, so the filter sees the row as it was. The later statements of the same object (same transaction, same key) carry the scope alone.
    /// When the statement writes the root table and the filters read only columns of it (or the hierarchy has one table) the filter is a plain
    /// condition; otherwise it is an <c>EXISTS</c> over the class's joined tables that selects the one row by the statement's own key.
    /// </remarks>
    internal SchemaTable KeyedWriteTable(SchemaTable table, SpoOperation operation, EntityInfo checkedAs, SpoWriteOperation? exactWrite = null)
    {
        var restriction = WriteRestriction(table, operation, checkedAs, exactWrite);
        return restriction is null ? KeyedTable(table, null) : Keyed(table, operation, restriction, null);
    }

    private SpoPredicate? WriteRestriction(SchemaTable table, SpoOperation operation, EntityInfo info, SpoWriteOperation? exactWrite)
    {
        if (seam is null || seam.ForKeyedWrite(info, operation, exactWrite) is not { } chain)
            return null;
        if (CollectionConditions.Contains(chain))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(CollectionName(chain) ?? "collection");
        if (SubtypeConditions.Contains(chain))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(SubtypeConditions.NameOf(chain) ?? "is");
        var read = info.Table.ReadAs!; // Safe: every class with levels reads through its root's table or a read shape.
        var storedRead = read.StoredTable ?? read;
        var typed = info.Table.TypeFilter is { } type ? new SpoAndPredicate(type, chain) : chain;
        var plain = storedRead.Shape is null
            || (ReferenceEquals(table, info.Levels![0].Table) && HierarchyBulk.ColumnsOf(typed).All(c => ReadLevel(storedRead, c) == 0)); // Safe: a class with a read has levels.
        return writeChecks.GetOrAdd((info, operation, plain, exactWrite), static (key, state) => key.Plain
            ? state.Typed
            : new SpoKeyedExistsPredicate(state.StoredRead, state.Scope.Where(state.Info.Table, state.Typed, filtered: false)),
            (Typed: typed, StoredRead: storedRead, Scope: this, Info: info));
    }

    private static int ReadLevel(SchemaTable storedRead, string column)
    {
        for (var i = 0; i < storedRead.Columns.Count; i++)
            if (string.Equals(storedRead.Columns[i].Name, column, StringComparison.Ordinal))
                return storedRead.Shape!.LevelOfColumn[i]; // Safe: only asked for a table with a read shape.
        throw new ArgumentException(column, nameof(column));
    }

    private sealed class KeyedComparer : IEqualityComparer<(SchemaTable Table, SpoOperation? Operation, SpoPredicate? Restriction, IReadOnlyList<string>? Withheld)>
    {
        public static readonly KeyedComparer Instance = new();

        // The restriction and the withheld columns by reference: one answer per class and operation, and a hierarchy shares its stored table.
        public bool Equals((SchemaTable Table, SpoOperation? Operation, SpoPredicate? Restriction, IReadOnlyList<string>? Withheld) x, (SchemaTable Table, SpoOperation? Operation, SpoPredicate? Restriction, IReadOnlyList<string>? Withheld) y) =>
            ReferenceEquals(x.Table, y.Table) && x.Operation == y.Operation && ReferenceEquals(x.Restriction, y.Restriction) && ReferenceEquals(x.Withheld, y.Withheld);

        public int GetHashCode((SchemaTable Table, SpoOperation? Operation, SpoPredicate? Restriction, IReadOnlyList<string>? Withheld) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Table), obj.Operation,
                obj.Restriction is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Restriction),
                obj.Withheld is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Withheld));
    }

    // D-84, card P1.F2b.5: the view of a hierarchy class is read from its root's table.
    private static SchemaTable Stored(SchemaTable table) => table.ReadAs is { } read ? read.StoredTable ?? read : table.StoredTable ?? table;

    /// <summary>The table a statement for <paramref name="table"/> goes to: the real table, with the tenant and company columns a view leaves out (card P1.F6.9b).</summary>
    public static SchemaTable StoredOf(SchemaTable table) => Stored(table);

    // A query of a hierarchy class's view as a query of its root's table: every column of it, behind the class's type condition.
    private static SpoQuery ReadAs(SpoQuery query) =>
        query.Table.ReadAs is not { } read ? query : query with
        {
            Table = read,
            Where = query.Table.TypeFilter is not { } type ? query.Where : query.Where is null ? type : new SpoAndPredicate(type, query.Where),
        };

    /// <summary>The query for the stored table: the scope first in its filter and in its join's, and the view's columns when it names none.</summary>
    public SpoQuery Query(SpoQuery query) => Query(query, viewColumns: true, only: null, filtered: true);

    /// <summary>
    /// Like <see cref="Query(SpoQuery)"/>, appending the hidden company column as the trailing selected column when the table is company-owned.
    /// Used when multi-company read auditing needs each loaded row's company without running another statement.
    /// </summary>
    public SpoQuery QueryWithCompany(SpoQuery query)
    {
        var scoped = Query(query, viewColumns: true, only: null, filtered: true);
        if (scoped.Table.CompanyColumn is not { } companyCol || scoped.Grouping is not null)
            return scoped;
        var cols = scoped.Columns ?? [.. scoped.Table.Columns.Select(c => c.Name)];
        return scoped with { Columns = [.. cols, companyCol] };
    }

    /// <summary>
    /// Like <see cref="Query(SpoQuery)"/> without the query filters (card P1.F10.7): for the delete guard, which needs every referrer of
    /// the tenant and the active companies to decide, and returns no row data the context could not read.
    /// </summary>
    public SpoQuery Unfiltered(SpoQuery query) => Query(query, viewColumns: true, only: null, filtered: false);

    /// <summary>
    /// The query of typed row access (D-107) for the stored table: like <see cref="Query(SpoQuery)"/>, but a query that names no columns
    /// selects every stored column, the tenant's too, in schema order, as the row table bound to the stored table reads them.
    /// </summary>
    public SpoQuery Rows(SpoQuery query) => Query(query, viewColumns: false, only: null, filtered: true);

    // only: the one company a series query is scoped to, instead of the active companies (see Series); filtered: with the query filters.
    private SpoQuery Query(SpoQuery query, bool viewColumns, Guid? only, bool filtered)
    {
        // Card P1.F2b.10: the filters are the ones of the class read, so they are taken from its view, not from its root's table.
        var view = query.Table;
        // Field access (card P1.F10.9): a query that probes a column not granted to the context is refused before the scope joins it;
        // the columns themselves are selected as NULL. Asked of the view too, so a hierarchy class's own grants count (card P1.F2b.10).
        grants?.Refuse(query);
        grants?.RefuseCollections(query.Where);
        // A query that names its columns reads a delayed column when it names it (card P1.F5e.1); one that reads whole rows leaves it out.
        var withheld = query.Columns is null && query.Grouping is null ? WithheldOf(view) : grants?.Withheld(view);
        query = ReadAs(query);
        var stored = Stored(query.Table);
        var childTotals = query.OrderBy.Any(static order => CollectionConditions.ContainsValue(order.Expression))
            || query.SelectExpressions?.Any(CollectionConditions.ContainsValue) == true;
        var collections = CollectionConditions.Contains(query.Where) || childTotals;
        // Card P1.F18.11: a condition over children runs through the whole pipeline, so the delete guard and the series queries, which are not filtered, never carry one.
        if (collections && !filtered)
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(CollectionName(query.Where) ?? "collection");
        // Card P1.F18.25: a subtype condition too: its probe is scoped here, and only a filtered query takes one.
        var subtypes = SubtypeConditions.Contains(query.Where);
        if (subtypes && !filtered)
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(SubtypeConditions.NameOf(query.Where) ?? "is");
        if (stored.TenantColumn is null && stored.CompanyColumn is null && stored.JoinedCompanyColumns is null && !HasSearchColumns(stored) && query.Join is null && query.References is null && (seam is null || !filtered) && !collections && !subtypes)
            return withheld is null ? query : query with { Withheld = withheld };
        var scopedWhere = Where(view, query.Where, only, filtered);
        return query with
        {
            Table = stored,
            Withheld = withheld,
            // The children's conditions correlate to the owner's alias: the owner's own read filter may bring one in as well.
            Alias = query.Alias ?? (CollectionConditions.Contains(scopedWhere) || childTotals ? "t" : null),
            Where = scopedWhere,
            OrderBy = childTotals
                ? [.. query.OrderBy.Select(order => order with { Expression = ScopeOptionalCollectionValue(order.Expression) })]
                : query.OrderBy,
            SelectExpressions = childTotals && query.SelectExpressions is { } expressions
                ? [.. expressions.Select(ScopeOptionalCollectionValue)] : query.SelectExpressions,
            // A view selects its own columns, so a row keeps the view's column order.
            Columns = query.Columns ?? (viewColumns && query.Grouping is null && query.Table.StoredTable is not null ? [.. query.Table.Columns.Select(c => c.Name)] : null),
            // Card P1.F18.29: every joined side is scoped exactly as a query of its class: tenant, companies, read filters and field access.
            Join = query.Join is { } join ? join with { Inner = Query(join.Inner, viewColumns: true, only: null, filtered) } : null,
            MoreJoins = query.MoreJoins is { } more ? [.. more.Select(j => j with { Inner = Query(j.Inner, viewColumns: true, only: null, filtered) })] : null,
            // Card P1.F18.2 and P1.F18.10: the table a reference path joins is read like any table of the context: its tenant, companies and
            // read filters are the join's ON (the renderer refuses a scoped table without the first two). A row the context cannot read
            // therefore does not match: the path reads null, the base row stays. An unfiltered query (the delete guard) takes no paths.
            References = query.References is { } references
                ? [.. references.Select(r => r with { Table = Stored(r.Table), On = JoinWhere(r, filtered), Scoped = true })]
                : null,
        };
    }

    // The ON of a reference path's join: the scope and, behind it, the table's read filter exactly as the keyed load applies it (so "visible
    // through a path" is "loads non-null"). Never the query's own leaving out of global filters (IgnoreFilter) and never soft delete: a
    // soft-deleted target stays readable through every reference to it (D-83). Fail closed (SPO1013, the path named) on a target the join cannot
    // express: a filter node outside the supported column forms.
    private SpoPredicate? JoinWhere(SpoReferenceJoin join, bool filtered)
    {
        if (!filtered && seam is not null)
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForFilteredPath(join.Path);
        if (join.HierarchyTarget is null && (join.Table.ReadAs is not null || join.Table.Shape is not null))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForFilteredPath(join.Path);
        var restriction = seam?.For(join.HierarchyTarget ?? join.Table, SpoOperation.Read);
        if (restriction is not null && !JoinExpressible(restriction))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForFilteredPath(join.Path);
        var where = join.On;
        if (restriction is not null)
            where = where is null ? restriction : new SpoAndPredicate(where, restriction);
        if (join.HierarchyTarget?.TypeFilter is { } type)
            where = where is null ? type : new SpoAndPredicate(where, type);
        return Where(join.Table, where, filtered: false);
    }

    private static bool JoinExpressible(SpoPredicate p) => p switch
    {
        SpoTypePredicate or SpoConstantPredicate or SpoNullCheckPredicate or SpoComparisonPredicate or SpoColumnComparisonPredicate or SpoStringMatchPredicate or SpoKeyInPredicate => true,
        SpoAndPredicate a => JoinExpressible(a.Left) && JoinExpressible(a.Right),
        SpoOrPredicate o => JoinExpressible(o.Left) && JoinExpressible(o.Right),
        SpoNotPredicate n => JoinExpressible(n.Operand),
        _ => false,
    };

    /// <summary>
    /// The filter of one table reference with the scope as its first conjuncts: the tenant, then the active companies of a company-owned
    /// table; a part the scope cannot give is left out, and the renderer refuses the statement. With <paramref name="filtered"/> the read
    /// filter of the table's entity (card P1.F10.7) is ANDed behind <paramref name="where"/>.
    /// </summary>
    public SpoPredicate? Where(SchemaTable table, SpoPredicate? where, Guid? only = null, bool filtered = true) => WhereAt(table, where, only, filtered, 1);

    // depth: how deep the subtype probes and conditions over children that this filter sits in are nested (cards P1.F18.11, P1.F18.25).
    private SpoPredicate? WhereAt(SchemaTable table, SpoPredicate? where, Guid? only, bool filtered, int depth)
    {
        var stored = Stored(table);
        where = ScopeCollections(where, depth);
        if (filtered && seam?.For(table, SpoOperation.Read, IsIgnored(table, stored) ? ignoredNames : null) is { } restriction)
        {
            restriction = ScopeCollections(restriction, depth)!; // Safe: not null in, not null out
            where = where is null ? restriction : new SpoAndPredicate(where, restriction);
        }
        if (stored.JoinedCompanyColumns is { Count: > 0 } joinedCompanies)
        {
            for (var i = joinedCompanies.Count - 1; i >= 0; i--)
            {
                var joinedCol = joinedCompanies[i];
                if (only is null && allCompanies)
                {
                    var everyCompany = new SpoCompanyScopePredicate(joinedCol, []) { AllCompanies = true, AllowNull = true };
                    where = where is null ? everyCompany : new SpoAndPredicate(everyCompany, where);
                }
                else if (only is not null || companies is not null)
                {
                    var companyScope = new SpoCompanyScopePredicate(joinedCol, only is { } one ? [one] : companies!) { AllowNull = true };
                    where = where is null ? companyScope : new SpoAndPredicate(companyScope, where);
                }
            }
        }
        if (stored.CompanyColumn is { } all && only is null && allCompanies)
        {
            var everyCompany = new SpoCompanyScopePredicate(all, []) { AllCompanies = true };
            where = where is null ? everyCompany : new SpoAndPredicate(everyCompany, where);
        }
        else if (stored.CompanyColumn is { } company && (only is not null || companies is not null))
        {
            var companyScope = new SpoCompanyScopePredicate(company, only is { } one ? [one] : companies!); // Safe: companies is not null when only is null
            where = where is null ? companyScope : new SpoAndPredicate(companyScope, where);
        }
        if (stored.TenantColumn is not { } column)
            return where;
        SpoScopePredicate scope;
        if (allTenants)
            scope = new SpoScopePredicate(column, Guid.Empty) { AllTenants = true };
        else if (tenant is { } value)
            scope = new SpoScopePredicate(column, value);
        else
            return where;
        return where is null ? scope : new SpoAndPredicate(scope, where);
    }

    private static string? CollectionName(SpoPredicate? p) => p switch
    {
        SpoCollectionPredicate c => c.Name,
        SpoAndPredicate a => CollectionName(a.Left) ?? CollectionName(a.Right),
        SpoOrPredicate o => CollectionName(o.Left) ?? CollectionName(o.Right),
        SpoNotPredicate n => CollectionName(n.Operand),
        _ => null,
    };

    /// <summary>
    /// Scopes every condition over children in <paramref name="predicate"/> (card P1.F18.11): the child's tenant and company, soft delete and
    /// read filters (global filters and the query-filter seam, never left out by the query's <c>IgnoreFilter</c>), and for a many-to-many
    /// collection the link row's scope. A hidden child is therefore no child: it never makes an owner match, changes a count, or breaks an
    /// <c>All</c>. Nesting deeper than <see cref="CollectionConditions.MaxDepth"/>, the seam's levels included, is refused.
    /// </summary>
    internal SpoPredicate? ScopeCollections(SpoPredicate? predicate, int depth)
    {
        if (!CollectionConditions.Contains(predicate) && !SubtypeConditions.Contains(predicate))
            return predicate;
        return predicate switch
        {
            SpoAndPredicate a => new SpoAndPredicate(ScopeCollections(a.Left, depth)!, ScopeCollections(a.Right, depth)!),
            SpoOrPredicate o => new SpoOrPredicate(ScopeCollections(o.Left, depth)!, ScopeCollections(o.Right, depth)!),
            SpoNotPredicate n => new SpoNotPredicate(ScopeCollections(n.Operand, depth)!),
            SpoCollectionPredicate c => ScopeCollection(c, depth),
            SpoSubtypePredicate t => ScopeSubtype(t, depth),
            SpoExpressionComparisonPredicate comparison => comparison with
            {
                Left = ScopeCollectionValue(comparison.Left, depth),
                Right = ScopeCollectionValue(comparison.Right, depth),
            },
            SpoExpressionNullCheckPredicate check => check with { Expression = ScopeCollectionValue(check.Expression, depth) },
            _ => predicate,
        };
    }

    /// <summary>The deepest nesting of subtype probes: one inside the read filter of the class another one probes; one more is SPO1013.</summary>
    internal const int MaxSubtypeDepth = 2;

    /// <summary>
    /// Scopes a subtype condition (card P1.F18.25): <c>key IN (SELECT key FROM the subtype's read WHERE tenant AND companies AND (type condition
    /// AND condition AND the subtype's read filters))</c>. The read filters are those a query of the subtype gets (its global filters and the
    /// query-filter seam's answers for it and the classes above it), so a row the subtype's rules hide never makes the condition true, and the
    /// condition's fields were checked against the subtype's field grants (<see cref="FieldGrants.RefuseCollections"/>). A context without any
    /// read grant for the subtype is refused as a direct read of it is; the all-tenants scope, whose keys may repeat across tenants, is SPO1013.
    /// </summary>
    private SpoSubqueryPredicate ScopeSubtype(SpoSubtypePredicate node, int depth)
    {
        var target = node.Target;
        var read = target.ReadAs ?? target;
        var stored = read.StoredTable ?? read;
        if (depth > MaxSubtypeDepth || (allTenants && stored.TenantColumn is not null))
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(node.Name);
        if (seam is not null && model?.EntityOfTable(target) is { } info && !seam.GrantsRead(info))
            throw new SpoAccessDeniedException(info.Metadata.ClrName);
        var where = node.Condition;
        if (target.TypeFilter is { } type)
            where = where is null ? type : new SpoAndPredicate(type, where);
        return new SpoSubqueryPredicate(node.Column, stored, read.PrimaryKey.Single(), WhereAt(target, where, null, filtered: true, depth + 1));
    }

    private SpoValueExpression? ScopeOptionalCollectionValue(SpoValueExpression? expression) =>
        expression is null ? null : ScopeCollectionValue(expression, depth: 0);

    private SpoValueExpression ScopeCollectionValue(SpoValueExpression expression, int depth)
    {
        if (!CollectionConditions.ContainsValue(expression))
            return expression;
        return expression switch
        {
            SpoCollectionValueExpression total => total with
            {
                Binding = ScopeCollection(total.Binding
                    ?? throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(total.Collection), depth),
            },
            SpoArithmeticValueExpression arithmetic => arithmetic with
            {
                Left = ScopeCollectionValue(arithmetic.Left, depth),
                Right = ScopeCollectionValue(arithmetic.Right, depth),
            },
            SpoCoalesceValueExpression coalesce => coalesce with
            {
                Left = ScopeCollectionValue(coalesce.Left, depth),
                Right = ScopeCollectionValue(coalesce.Right, depth),
            },
            SpoNegateValueExpression negate => negate with { Operand = ScopeCollectionValue(negate.Operand, depth) },
            SpoFunctionValueExpression function => function with { Operand = ScopeCollectionValue(function.Operand, depth) },
            SpoConditionalValueExpression choice => choice with
            {
                Condition = ScopeCollections(choice.Condition, depth)!,
                WhenTrue = ScopeCollectionValue(choice.WhenTrue, depth),
                WhenFalse = ScopeCollectionValue(choice.WhenFalse, depth),
            },
            _ => throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator("child alias"),
        };
    }

    private SpoCollectionPredicate ScopeCollection(SpoCollectionPredicate node, int depth)
    {
        if (node.Scoped)
            return node;
        if (depth > CollectionConditions.MaxDepth || node.Child.ReadAs is not null || node.Child.Shape is not null || node.Child.TypeFilter is not null)
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(node.Name);
        var child = node.Child;
        var rows = node.Rows;
        // The child's read filter exactly as a load of the child applies it; never the query's own leaving out of global filters, which is
        // about the queried class (a self-referencing child keeps its filters).
        if (seam?.For(child, SpoOperation.Read) is { } restriction)
        {
            if (!ChildExpressible(restriction))
                throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(node.Name);
            rows = rows is null ? restriction : new SpoAndPredicate(rows, restriction);
        }
        var scoped = node with
        {
            Child = Stored(child),
            Condition = ScopeCollections(node.Condition, depth + 1),
            Rows = null,
            Where = Where(child, ScopeCollections(rows, depth + 1), filtered: false),
            Scoped = true,
            NeedsCompanyOwner = ViewDefinition && model?.CompanyMode == true,
        };
        if (node.ChildColumn is not null)
            return scoped;
        // A many-to-many collection: through the link table, whose rows are scoped like any table's (it has no entity, so no filter).
        var owner = model?.FindEntity(node.OwnerEntity);
        var association = owner?.Metadata.Associations.FirstOrDefault(a => a.Name == node.Name);
        var link = owner is null || association is null ? null : model!.FindLink(owner, association);
        if (link is null)
            throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(node.Name);
        return scoped with
        {
            Link = link.Link.Table,
            LinkOwnerColumn = link.OwnerColumn,
            LinkItemColumn = link.ItemColumn,
            ChildKey = child.PrimaryKey[0],
            LinkWhere = Where(link.Link.Table, null, filtered: false),
        };
    }

    private static bool ChildExpressible(SpoPredicate p) => p switch
    {
        SpoCollectionPredicate => true,
        SpoAndPredicate a => ChildExpressible(a.Left) && ChildExpressible(a.Right),
        SpoOrPredicate o => ChildExpressible(o.Left) && ChildExpressible(o.Right),
        SpoNotPredicate n => ChildExpressible(n.Operand),
        _ => JoinExpressible(p),
    };

    // A class of a hierarchy shares its stored table with the other classes, so the query's leaving out is matched on the class's view.
    private bool IsIgnored(SchemaTable table, SchemaTable stored) =>
        ignoredTable is not null && (ReferenceEquals(table, ignoredTable) || (ignoredTable.ReadAs is null && table.ReadAs is null && ReferenceEquals(stored, ignoredTable)));

    /// <summary>The probes of the delete guard, each on its stored table with the scope.</summary>
    public IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> Probes(IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes) =>
        [.. probes.Select(p => (Stored(p.Table), Where(p.Table, p.Where, filtered: false)!))];

    /// <summary>
    /// The key of the stored table: the tenant takes its place in the primary key, and so does <paramref name="company"/> where the
    /// key has a company column (a link row between company-owned classes). An entity row's key stays its <c>Id</c>.
    /// </summary>
    public SpoKeyValue Key(SchemaTable table, SpoKeyValue key, Guid? company = null)
    {
        var stored = Stored(table);
        if (stored.TenantColumn is null && stored.CompanyColumn is null)
            return key;
        var tenantAt = stored.TenantColumn is { } t ? IndexOf(stored.PrimaryKey, t, required: false) : -1;
        var companyAt = stored.CompanyColumn is { } c ? IndexOf(stored.PrimaryKey, c, required: false) : -1;
        var missing = (tenantAt >= 0 ? 1 : 0) + (companyAt >= 0 ? 1 : 0);
        if (missing == 0 || key.Count == stored.PrimaryKey.Count)
            return key;
        var values = new object[key.Count + missing];
        for (int i = 0, k = 0; i < values.Length; i++)
            values[i] = i == tenantAt ? Required(stored) : i == companyAt ? Company(stored, company) : key.Values[k++];
        return new SpoKeyValue(values);
    }

    /// <summary>
    /// The values of an insert for the stored table: the tenant and the company (<paramref name="company"/>, chosen by the ObjectSpace) are
    /// stamped at their columns, system values the application never sets.
    /// </summary>
    public IReadOnlyList<object?> Stamp(SchemaTable table, IReadOnlyList<object?> values, Guid? company = null)
    {
        var stored = Stored(table);
        if ((stored.TenantColumn is null && stored.CompanyColumn is null && !HasSearchColumns(stored)) || values.Count == stored.Columns.Count)
            return values;
        var hidden = HiddenPositions(stored);
        var search = SearchPositions(stored);
        // The values are the view's columns, then optionally one value per hash column of a searchable protected field (card P1.F16.5); without them the hashes are null.
        var viewCount = stored.Columns.Count - hidden.Length - search.Length;
        var stamped = new object?[stored.Columns.Count];
        for (int i = 0, k = 0, h = 0, s = 0; i < stamped.Length; i++)
        {
            if (h < hidden.Length && hidden[h] == i)
            {
                h++;
                stamped[i] = stored.TenantColumn is { } t && Is(stored.Columns[i].Name, t) ? Required(stored) : Company(stored, company);
            }
            else if (s < search.Length && search[s] == i)
            {
                stamped[i] = values.Count > viewCount ? values[viewCount + s] : null;
                s++;
            }
            else
                stamped[i] = values[k++];
        }
        return stamped;
    }

    /// <summary>A row of the stored table as a row of the view: the tenant, company and hash columns are left out.</summary>
    public static IReadOnlyList<object?>? Row(SchemaTable table, IReadOnlyList<object?>? row)
    {
        table = table.ReadAs ?? table; // a hierarchy class's row is its root table's row (card P1.F2b.5)
        if (row is null || table.StoredTable is not { } stored || row.Count != stored.Columns.Count)
            return row;
        var hidden = HiddenPositions(stored);
        var search = SearchPositions(stored);
        if (hidden.Length == 0 && search.Length == 0)
            return row;
        var view = new object?[row.Count - hidden.Length - search.Length];
        for (int i = 0, k = 0; i < row.Count; i++)
            if (Array.IndexOf(hidden, i) < 0 && Array.IndexOf(search, i) < 0)
                view[k++] = row[i];
        return view;
    }

    /// <summary>Reads the hidden company value from a raw stored row before <see cref="Row"/> strips hidden columns.</summary>
    public static Guid? ExtractCompany(SchemaTable table, IReadOnlyList<object?>? rawRow)
    {
        table = table.ReadAs ?? table;
        if (rawRow is null || table.StoredTable is not { CompanyColumn: { } companyCol } stored || rawRow.Count != stored.Columns.Count)
            return null;
        for (var i = 0; i < stored.Columns.Count; i++)
            if (Is(stored.Columns[i].Name, companyCol))
                return rawRow[i] as Guid?;
        return null;
    }

    public IReadOnlyList<object?>? ReadRow(ISpoConnection connection, SchemaTable table, SpoKeyValue key, bool includeDelayed = false) =>
        Row(table, connection.ReadRow(KeyedTable(table, includeDelayed: includeDelayed), Key(table, key)));

    public (IReadOnlyList<object?>? Row, Guid? Company) ReadRowWithCompany(ISpoConnection connection, SchemaTable table, SpoKeyValue key)
    {
        var raw = connection.ReadRow(KeyedTable(table), Key(table, key));
        return (Row(table, raw), ExtractCompany(table, raw));
    }

    public async Task<IReadOnlyList<object?>?> ReadRowAsync(ISpoConnection connection, SchemaTable table, SpoKeyValue key, CancellationToken ct,
        bool includeDelayed = false) =>
        Row(table, await connection.ReadRowAsync(KeyedTable(table, includeDelayed: includeDelayed), Key(table, key), ct).ConfigureAwait(false));

    public async Task<(IReadOnlyList<object?>? Row, Guid? Company)> ReadRowWithCompanyAsync(ISpoConnection connection, SchemaTable table, SpoKeyValue key, CancellationToken ct)
    {
        var raw = await connection.ReadRowAsync(KeyedTable(table), Key(table, key), ct).ConfigureAwait(false);
        return (Row(table, raw), ExtractCompany(table, raw));
    }

    public async ValueTask<IReadOnlyList<object?>?> ReadSubjectRowLockedAsync(bool async, IRowLockConnection connection,
        SchemaTable table, SpoKeyValue key, IReadOnlySet<string> columns, SpoLockMode mode, SpoLockWait wait, CancellationToken ct)
    {
        var keyed = KeyedTable(table, operation: null);
        var withheld = keyed.Columns.Where(column => !columns.Contains(column.Name)).Select(column => column.Name).ToArray();
        var projection = Copy(keyed, keyed.CompanyScope, keyed.RowFilter, withheld, keyed.AllCompanies);
        var scopedKey = Key(table, key);
        return Row(table, async
            ? await connection.ReadRowLockedAsync(projection, scopedKey, mode, wait, ct).ConfigureAwait(false)
            : connection.ReadRowLocked(projection, scopedKey, mode, wait));
    }

    public IReadOnlyList<object?>? ReadRowLocked(IRowLockConnection connection, SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait) =>
        Row(table, connection.ReadRowLocked(KeyedTable(table), Key(table, key), mode, wait));

    public (IReadOnlyList<object?>? Row, Guid? Company) ReadRowLockedWithCompany(IRowLockConnection connection, SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait)
    {
        var raw = connection.ReadRowLocked(KeyedTable(table), Key(table, key), mode, wait);
        return (Row(table, raw), ExtractCompany(table, raw));
    }

    public async Task<IReadOnlyList<object?>?> ReadRowLockedAsync(IRowLockConnection connection, SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait,
        CancellationToken ct) =>
        Row(table, await connection.ReadRowLockedAsync(KeyedTable(table), Key(table, key), mode, wait, ct).ConfigureAwait(false));

    public async Task<(IReadOnlyList<object?>? Row, Guid? Company)> ReadRowLockedWithCompanyAsync(IRowLockConnection connection, SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait,
        CancellationToken ct)
    {
        var raw = await connection.ReadRowLockedAsync(KeyedTable(table), Key(table, key), mode, wait, ct).ConfigureAwait(false);
        return (Row(table, raw), ExtractCompany(table, raw));
    }

    /// <summary>
    /// Locks the row of an own table of a hierarchy class by its key (card P1.F2b.10), after the read of the class locked the root row: the
    /// tenant and company scope apply, the seams do not (they were applied to the class's read, and their filters may read other tables).
    /// </summary>
    public async Task LockLevelRowAsync(bool async, IRowLockConnection connection, SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait,
        CancellationToken ct)
    {
        var keyed = KeyedTable(table, null);
        if (async)
            await connection.ReadRowLockedAsync(keyed, Key(table, key), mode, wait, ct).ConfigureAwait(false);
        else
            connection.ReadRowLocked(keyed, Key(table, key), mode, wait);
    }

    public IReadOnlyList<object?> Insert(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, Guid? company = null) =>
        Row(table, connection.Insert(transaction, Stored(table), Stamp(table, values, company)))!;

    public async Task<IReadOnlyList<object?>> InsertAsync(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values,
        Guid? company, CancellationToken ct) =>
        Row(table, await connection.InsertAsync(transaction, Stored(table), Stamp(table, values, company), ct).ConfigureAwait(false))!;

    /// <param name="operation">The operation whose query filter applies: an update, or a delete for the update of a soft delete; null for
    /// the system write that completes an insert, which is not filtered.</param>
    /// <param name="checkedAs">For the first statement of the write of a hierarchy object (card P1.F2b.13), its class: the statement carries the
    /// filters of that class and its ancestors; <paramref name="operation"/> then names the operation. Null for any other statement.</param>
    public int Update(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes,
        string? versionColumn, long? expectedVersion, SpoOperation? operation = SpoOperation.Update, EntityInfo? checkedAs = null,
        SpoWriteOperation? exactWrite = null, SpoPredicate? referenceCheck = null) =>
        connection.Update(transaction, KeyedFor(table, operation, checkedAs, exactWrite, referenceCheck), Key(table, key), changes, versionColumn, expectedVersion);

    public Task<int> UpdateAsync(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes,
        string? versionColumn, long? expectedVersion, CancellationToken ct, SpoOperation? operation = SpoOperation.Update, EntityInfo? checkedAs = null,
        SpoWriteOperation? exactWrite = null, SpoPredicate? referenceCheck = null) =>
        connection.UpdateAsync(transaction, KeyedFor(table, operation, checkedAs, exactWrite, referenceCheck), Key(table, key), changes, versionColumn, expectedVersion, ct);

    public int Delete(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null,
        Guid? company = null, EntityInfo? checkedAs = null, bool scopeOnly = false, SpoWriteOperation? exactWrite = null) =>
        connection.Delete(transaction, scopeOnly ? KeyedTable(table, null) : KeyedFor(table, SpoOperation.Delete, checkedAs, exactWrite), Key(table, key, company), versionColumn, expectedVersion);

    public Task<int> DeleteAsync(ISpoConnection connection, ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion,
        CancellationToken ct, Guid? company = null, EntityInfo? checkedAs = null, bool scopeOnly = false, SpoWriteOperation? exactWrite = null) =>
        connection.DeleteAsync(transaction, scopeOnly ? KeyedTable(table, null) : KeyedFor(table, SpoOperation.Delete, checkedAs, exactWrite), Key(table, key, company), versionColumn, expectedVersion, ct);

    // A statement of a hierarchy object that is not its first carries the scope alone (card P1.F2b.13); without a class the table's own answer.
    private SchemaTable KeyedFor(SchemaTable table, SpoOperation? operation, EntityInfo? checkedAs, SpoWriteOperation? exactWrite,
        SpoPredicate? referenceCheck = null)
    {
        var keyed = checkedAs is null ? KeyedTable(table, operation, exactWrite)
            : operation is { } op ? KeyedWriteTable(table, op, checkedAs, exactWrite) : KeyedTable(table, null);
        return referenceCheck is null ? keyed : WithTypeFilter(keyed, referenceCheck);
    }

    /// <summary>
    /// The counter request of a sequential number for the stored tables (D-87): the tenant goes with it, so the counter row is the
    /// tenant's and the seeding <c>MAX</c> reads only the tenant's rows of the entity's table. In company mode (D-157, card P1.F10.5a-3) the
    /// company of the series goes with it too: the counter row is the company's, and for a company-owned class the <c>MAX</c> reads only
    /// the company's rows.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="company">The company of the series, chosen by the ObjectSpace; null for a class that is not company-owned, which takes
    /// <see cref="NoCompany"/>. A company-owned class without one is refused (SPO1153).</param>
    public SpoNumberRequest Numbers(SpoNumberRequest request, Guid? company = null)
    {
        var stored = Stored(request.Table);
        var counters = request.Counters;
        if (stored.TenantColumn is null && counters.TenantColumn is null && stored.CompanyColumn is null && counters.CompanyColumn is null)
            return request;
        return request with
        {
            Table = stored,
            Tenant = stored.TenantColumn is null && counters.TenantColumn is null ? null : Required(stored.TenantColumn is null ? counters : stored),
            Company = counters.CompanyColumn is null && stored.CompanyColumn is null ? null : stored.CompanyColumn is null ? company ?? NoCompany : Company(stored, company),
        };
    }

    /// <summary>The company of the counters of a class that is not company-owned in company mode: the counter's company column is part of its key, so it is never null.</summary>
    public static Guid NoCompany => Guid.Empty;

    /// <summary>
    /// A query on the counter table or on the entity table of one series, for the administrative calls of the numbers (D-87): like
    /// <see cref="Query(SpoQuery)"/>, but the company scope is <paramref name="company"/> alone, not every active company, so one series
    /// never reads the numbers of another company. Without a company it is <see cref="Query(SpoQuery)"/>.
    /// </summary>
    /// <remarks>Not filtered by the query filters (card P1.F10.7): the numbers of a series need every row of the tenant.</remarks>
    public SpoQuery Series(SpoQuery query, Guid? company) => Query(query, viewColumns: true, company, filtered: false);

    /// <summary>The schema positions of view columns in the stored table, for typed row access to the stored table (D-107).</summary>
    /// <remarks>The hidden tenant and company columns move the positions; any other stored table returns <paramref name="columns"/> itself.</remarks>
    public static IReadOnlyList<int> StoredColumns(SchemaTable table, IReadOnlyList<int> columns)
    {
        if (table.StoredTable is not { } stored || (stored.TenantColumn is null && stored.CompanyColumn is null))
            return columns;
        // The k-th column of the view is the k-th stored column that is not hidden (the tenant's, and the company's of a company-owned class, card P1.F6.3).
        var mapped = new int[columns.Count];
        for (var i = 0; i < mapped.Length; i++)
        {
            var position = columns[i];
            for (var s = 0; s <= position; s++)
                if (IsHidden(stored, stored.Columns[s].Name))
                    position++;
            mapped[i] = position;
        }
        return mapped;
    }

    private Guid Required(SchemaTable stored) =>
        allTenants ? throw SpoObjectSpaceException.AllTenantsReadOnlyError()
            : tenant ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(stored.Name));

    /// <summary>Whether this is the read-only scope across tenants (card P1.F10.10).</summary>
    public bool AllTenants => allTenants;

    /// <summary>Whether rows of every company are in scope, as in a system ObjectSpace that chose no companies.</summary>
    public bool AllCompanies => allCompanies;

    // The company of a stamped row or of a link row's key: always chosen by the ObjectSpace, never left to a default.
    private static Guid Company(SchemaTable stored, Guid? company) =>
        company ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(stored.Name));

    private static int IndexOf(IReadOnlyList<string> names, string column, bool required = true)
    {
        for (var i = 0; i < names.Count; i++)
            if (Is(names[i], column))
                return i;
        return required ? throw new ArgumentException(column, nameof(column)) : -1;
    }
}
