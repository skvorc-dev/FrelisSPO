using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>A query a server ObjectSpace runs for a remote client: already parsed and checked by the pipeline, addressed by entity id and field numbers (card P1.F26.6).</summary>
/// <param name="Entity">The entity id of the class read.</param>
/// <param name="Filter">The caller's filter, or null for every row the context may read.</param>
/// <param name="Sort">The sort paths by field number: one number for a field of the class, or the numbers of references and then of a field of the
/// last one (card P1.F26.17, joined as a local query joins them). With a sort or a skip the key is the last sort key, so a page is stable; without
/// either the query sends no order at all and rows come in database order (D-170).</param>
/// <param name="Skip">Rows to skip.</param>
/// <param name="Take">Rows to return, at most.</param>
/// <param name="IncludeDeleted">Soft-deleted rows join the live ones.</param>
/// <param name="OnlyDeleted">Only soft-deleted rows.</param>
/// <param name="Include">The include paths (association names), whose rows the answer carries per path.</param>
/// <param name="RowBudget">The most rows the answer may carry, its include rows counted with the query's own; past it the read fails with
/// <see cref="SpoServerRowLimitException"/>, never a shorter list. Null for no budget.</param>
/// <param name="Cursor">Set for a keyset page (<c>ToPageAfter</c>): <paramref name="Take"/> is the page size, the answer carries at most that many
/// rows and a signed continuation (card P1.F26.17).</param>
/// <param name="Select">The member paths of a projection (card P1.F26.18): the answer carries one value per path and row, in this order, and no
/// entities. A path is a field of the class or references and then a field, as in <paramref name="Sort"/>.</param>
/// <param name="SelectExpressions">Computed values parallel to the selected paths, or null for a projection of paths alone.</param>
/// <param name="SortExpressions">Computed expressions parallel to the sort entries, or null for plain field and built-in function sorts.</param>
internal sealed record ServerQuery(Guid Entity, SpoFilter? Filter, IReadOnlyList<SpoRemoteSort>? Sort, int? Skip, int? Take, bool IncludeDeleted, bool OnlyDeleted,
    IReadOnlyList<IReadOnlyList<string>>? Include = null, int? RowBudget = null, ServerCursor? Cursor = null, IReadOnlyList<IReadOnlyList<int>>? Select = null,
    IReadOnlyList<SpoValueExpression?>? SelectExpressions = null, IReadOnlyList<SpoValueExpression?>? SortExpressions = null);

/// <summary>The cursor side of a keyset page a server ObjectSpace answers (card P1.F26.17).</summary>
/// <param name="After">The cursor of the previous page, or null for the first page.</param>
/// <param name="Time">The clock that dates the cursors the server issues and checks.</param>
/// <param name="Lifetime">How long an issued cursor stays valid.</param>
internal sealed record ServerCursor(string? After, TimeProvider Time, TimeSpan Lifetime);

// Server reads (card P1.F26.6, D-164): the read entries a server ObjectSpace answers a remote client with. They work by entity id and field number
// through the same internal reads a local ObjectSpace uses, never through a generic method built at run time, so every row passes the caller's read
// filters, field grants, tenant and companies exactly as a local query does. A row the context may not read is simply not there: an owner it cannot
// see answers as a missing one, and nothing tells hidden from absent.
internal sealed partial class SpoObjectSpace
{
    // Card P1.F26.19: the rows a server answer may still carry while it loads related rows; null outside such a load, and always on a local
    // ObjectSpace. Each keyed statement then reads at most one row past what is left, so an answer over budget is seen, never cut short.
    private ServerRowBudget? serverRowBudget;

    private EntityInfo ServerEntity(Guid id) =>
        model.FindEntity(id) is { IsReadable: true } info ? info : throw Invalid();

    /// <summary>Get one row by key: the row, or none when it is missing or the context may not read it.</summary>
    internal async Task<SpoRemoteRows> ServerGetAsync(bool async, Guid entity, SpoWireValue key, bool includeDeleted, CancellationToken ct)
    {
        var info = ServerEntity(entity);
        if (info.KeyColumns.Count != 1)
            throw Invalid();
        var keyValue = key.ToClr(info.PropertyAt(info.KeyColumns[0])) ?? throw Invalid();
        return await ServerReadAsync(async, "ServerGet", info, async (token, rows) =>
        {
            // A plain keyed read can reuse the local typed statement on a fresh request space. The general keyed query still handles
            // included deletions, hierarchies, views, boxed rows and an ObjectSpace already holding instances.
            if (!includeDeleted && info.Levels is null && !info.IsView && !info.IsNonPersistent && map.Count == 0
                && parent is null && readOnlyRows is null && ReferenceEquals(KeyedLoad, KeyedLoadSeams.None) && TypedRowsOf(info) is not null)
            {
                var row = await ReadByKeyAsync(async, info, new SpoKeyValue(keyValue), token);
                if (row is not null)
                {
                    if (model.AuditReadTable is not null)
                        await RecordEntityListReadAuditAsync(async, info, "get-by-key", null, new[] { row }, token);
                    await AddRowsAsync(async, info, [row], rows, token);
                }
                return;
            }
            // Traced as the get by key it answers, as a local GetObjectByKey is (card P1.F26.24b).
            var found = await ReadByKeysAsync(async, info, info.Table.Columns[info.KeyColumns[0]].Name, [keyValue], hideDeleted: !includeDeleted, token, null,
                traceAs: Diagnostics.SpoTraceOperation.Get);
            await RecordEntityListReadAuditAsync(async, info, "get-by-key", null, found, token);
            await AddRowsAsync(async, info, found, rows, token);
        }, ct);
    }

    // The query of a request as the provider-neutral query: the caller's filter, the soft-delete rule, the order. <pageKey> orders a page cut by
    // Take alone by the key too, as the local translator orders every Skip or Take (a scalar over a page, card P1.F26.23).
    private SpoQuery BuildServerQuery(EntityInfo info, ServerQuery request, bool ordered, bool pageKey = false)
    {
        // Card P1.F26.17: a filter or a sort through references joins the targets like a local query does (LEFT JOIN, the target's filters on the join).
        List<SpoReferenceJoin> joins = [];
        SpoPredicate? where;
        try
        {
            where = request.Filter is null ? null : FilterPredicate(request.Filter, info, joins);
        }
        // Card P1.F26.24b: a comparison the local translator refuses names the class and field of its column, as a refused sort does, so the client
        // gives the local translator's message from its own model.
        catch (SpoQueryNotSupportedException refused) when (refused.FilterField is { } field && FilterTarget(info, field) is var (owner, at) && at >= 0)
        {
            var schema = owner.Table.Columns[at];
            throw SpoQueryNotSupportedException.ForColumn(schema.Name, QueryTranslator.TypeName(schema), owner.Metadata.Id.Value, owner.PropertyAt(at).Number);
        }
        if (info.HasSoftDelete && !request.IncludeDeleted)
        {
            var deleted = info.DeletedRows(request.OnlyDeleted);
            where = where is null ? deleted : new SpoAndPredicate(where, deleted);
        }
        else if (request.OnlyDeleted && !info.HasSoftDelete)
            throw Invalid();
        // Card P1.F26.24: a sort the local translator refuses is refused by the same rule with this provider's dialect, whatever the terminal (the
        // local translator refuses it at OrderBy), before anything is read; the refusal names the class and field of the column.
        var ordering = new List<SpoOrdering>();
        var sorts = request.Sort ?? [];
        if (request.SortExpressions is { } sortExpressions && sortExpressions.Count != sorts.Count)
            throw Invalid();
        for (var i = 0; i < sorts.Count; i++)
        {
            var sort = sorts[i];
            if (request.SortExpressions?[i] is { } computedSort)
            {
                if (request.Cursor is not null || sort.Path.Count != 0 || sort.Functions is not null
                    || computedSort is SpoCollectionValueExpression { Kind: SpoCollectionKind.Count })
                    throw Invalid();
                var bound = FilterRenderer.BindComputed(computedSort, info, Dialect, model.Provider.Name, model.FindEntity);
                if (bound is (RegisteredQueryFunctionExpression or SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered })
                    && !QueryTranslator.Orderable(Dialect, SqlRenderer.SchemaOfExpression(info.Table, bound)))
                    throw SpoQueryNotSupportedException.ForOperator(bound is RegisteredQueryFunctionExpression
                        ? "registered scalar function ordering" : "registered child aggregate ordering");
                if (ordered)
                    ordering.Add(new SpoOrdering("$expression:" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), sort.Descending) { Expression = bound });
                continue;
            }
            var (owner, at) = SortTarget(info, sort.Path);
            var schema = owner.Table.Columns[at];
            var output = schema;
            SpoValueExpression? expression = null;
            if (sort.Functions is { } functions)
            {
                if (sort.Path.Count != 1 || request.Cursor is not null || functions.Count is 0 or > ScalarFunctions.MaxChainLength)
                    throw Invalid();
                var property = owner.PropertyAt(at);
                if (property.IsProtected)
                    throw SpoQueryNotSupportedException.ForProtected(property.ClrName);
                expression = new SpoColumnValueExpression(schema.Name, schema.StorageType);
                foreach (var name in functions)
                {
                    if (!ScalarFunctions.TryParse(name, out var function)
                        || ScalarFunctions.ResultType(function, expression.StorageType) is not { } resultType)
                        throw Invalid();
                    expression = new SpoFunctionValueExpression(function, expression, resultType);
                }
                output = SqlRenderer.SchemaOfExpression(info.Table, expression);
            }
            if (!QueryTranslator.Orderable(Dialect, output))
                throw SpoQueryNotSupportedException.ForColumn(schema.Name, QueryTranslator.TypeName(output), owner.Metadata.Id.Value, owner.PropertyAt(at).Number);
            if (ordered)
                ordering.Add(expression is null
                    ? new SpoOrdering(SortColumn(info, sort.Path, joins), sort.Descending)
                    : new SpoOrdering("$function:" + schema.Name, sort.Descending) { Expression = expression });
        }
        if (ordered)
        {
            // D-170: a sort is made total by the key behind it, and a skip without a sort is ordered by the key, so a page is stable. A query
            // with neither (a plain list, First's Take = 1, an unpaged read) sends no ORDER BY, as a local query does. A keyset page always has the key.
            if ((ordering.Count > 0 || request.Skip is not null || request.Cursor is not null || (pageKey && request.Take is not null))
                && !ordering.Exists(o => string.Equals(o.Column, info.Table.PrimaryKey[0], StringComparison.Ordinal)))
                ordering.Add(new SpoOrdering(info.Table.PrimaryKey[0], false));
        }
        // A projection reads the columns of its paths only (card P1.F26.18). Over a class of a hierarchy the columns are those of the class's view,
        // read through its tables as a local Select reads them (card P1.F26.23): the renderer joins only the tables the columns need.
        List<string>? columns = null;
        List<SpoValueExpression?>? selectExpressions = null;
        if (request.Select is { } select)
        {
            columns = new List<string>(select.Count);
            if (request.SelectExpressions is { } computed)
            {
                if (computed.Count != select.Count)
                    throw Invalid();
                selectExpressions = new List<SpoValueExpression?>(computed.Count);
            }
            for (var i = 0; i < select.Count; i++)
            {
                if (request.SelectExpressions?[i] is { } expression)
                {
                    var bound = FilterRenderer.BindComputed(expression, info, Dialect, model.Provider.Name, model.FindEntity);
                    columns.Add("$function:" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    selectExpressions!.Add(bound);
                }
                else
                {
                    // As the local translator: a projection has no key to open a protected value with, so its stored form never leaves the server.
                    var (owner, selected) = SortTarget(info, select[i]);
                    if (owner.IsProtectedColumn(selected))
                        throw SpoQueryNotSupportedException.ForProtected(owner.PropertyAt(selected).ClrName);
                    columns.Add(SortColumn(info, select[i], joins));
                    selectExpressions?.Add(null);
                }
            }
        }
        var query = new SpoQuery(info.Table, where, ordering, ordered ? request.Skip : null, ordered ? request.Take : null, columns)
        {
            SelectExpressions = selectExpressions,
        };
        if (joins.Count > 0)
            query = query with { Alias = QueryTranslator.PathAlias, References = [.. joins] };
        // A sort or a filter over a field the context may not read is the field-access error, before anything runs (card P1.F10.9); for a column
        // read through a reference it is the target's grants that count.
        rowScope.Grants?.Refuse(query);
        return query;
    }

    // The column a sort path names: a field of the class, or a field of the class its references lead to (the joins are added to <joins>).
    private string SortColumn(EntityInfo info, IReadOnlyList<int> path, List<SpoReferenceJoin> joins)
    {
        var (current, column) = SortTarget(info, path);
        if (path.Count == 1)
            return info.Table.Columns[column].Name;
        var references = new List<string>(path.Count - 1);
        var hopInfo = info;
        for (var hop = 0; hop < path.Count - 1; hop++)
        {
            var property = hopInfo.PropertyAt(hopInfo.FindColumnByNumber(path[hop])); // Safe: SortTarget walked the same path.
            references.Add(property.ClrName);
            hopInfo = model.FindEntity(property.ReferencedType!)!;
        }
        return ReferencePaths.Resolve(info, references, current.PropertyAt(column).ClrName, model.FindEntity, joins).Column.Name;
    }

    // The class and column of a filter field: a field of the class, or a dotted path through its references; column -1 when there is none.
    private (EntityInfo Owner, int Column) FilterTarget(EntityInfo info, string field)
    {
        var current = info;
        var parts = field.Split('.');
        for (var hop = 0; hop < parts.Length - 1; hop++)
        {
            var at = current.FindColumn(parts[hop]);
            if (at < 0 || current.PropertyAt(at).ReferencedType is not { } type || model.FindEntity(type) is not { } target)
                return (info, -1);
            current = target;
        }
        return (current, current.FindColumn(parts[^1]));
    }

    // The class and column a member path ends in: the class itself, or the class its references lead to.
    private (EntityInfo Owner, int Column) SortTarget(EntityInfo info, IReadOnlyList<int> path)
    {
        var current = info;
        for (var hop = 0; hop < path.Count - 1; hop++)
        {
            var at = current.FindColumnByNumber(path[hop]);
            if (at < 0 || current.PropertyAt(at).ReferencedType is not { } type || model.FindEntity(type) is not { } target)
                throw Invalid();
            current = target;
        }
        var column = current.FindColumnByNumber(path[^1]);
        return column < 0 ? throw Invalid() : (current, column);
    }

    /// <summary>Run a query by entity id and field numbers: the rows the context may read, in the order asked, and the rows of its include paths.</summary>
    internal async Task<SpoRemoteRows> ServerQueryAsync(bool async, ServerQuery request, CancellationToken ct)
    {
        var info = ServerEntity(request.Entity);
        if (request.Cursor is not null)
            return await ServerPageAfterAsync(async, info, request, ct);
        if (request.Select is not null)
            return await ServerProjectAsync(async, info, request, ct);
        return await ServerReadAsync(async, "ServerQuery", info, async (token, rows) =>
        {
            var query = BuildServerListQuery(info, request);
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            var found = await LoadEntitiesAsync(async, info, query, token);
            if (request.RowBudget is { } budget && found.Count > budget)
                throw new SpoServerRowLimitException();
            await RecordEntityListReadAuditAsync(async, info, request.Skip is not null || request.Take is not null ? "page" : "query", query.Where, found, token);
            await AddRowsAsync(async, info, found, rows, token);
            if (request.Include is { Count: > 0 } include && found.Count > 0)
                await WithRowBudgetAsync(request.RowBudget - found.Count, () =>
                    AddIncludesAsync(async, RemoteIncludeTree(info, include), found.OfType<object>().ToList(), [], request.IncludeDeleted, rows, token));
        }, ct);
    }

    // The query of a list read. It is built inside the read call, after the read grant is checked: building asks the field access about the fields
    // the request names, so a caller without the grant for the class must be refused before it. The same holds for a scalar.
    private SpoQuery BuildServerListQuery(EntityInfo info, ServerQuery request)
    {
        var query = BuildServerQuery(info, request, ordered: true);
        // Unlike a requested page size, the server's look-ahead limit does not change the read audit access kind.
        return request.Take is null && request.RowBudget is { } limit ? query with { Take = limit + 1 } : query;
    }

    // Card P1.F26.18: a projection of member paths. The values are read from the database like a local Select reads them (the caller's row filters,
    // the joins' filters and the field grants all apply, a denied field is SPO1169 before anything runs), and travel as wire values; the client builds the result
    // objects. The list is bounded like rows: past the budget the read fails, it is never a short list.
    private async Task<SpoRemoteRows> ServerProjectAsync(bool async, EntityInfo info, ServerQuery request, CancellationToken ct) =>
        await ServerReadAsync(async, "ServerProject", info, async (token, rows) =>
        {
            var query = BuildServerListQuery(info, request);
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            var scoped = rowScope.Query(query);
            var companies = AddProjectionCompanies(info, null, ref scoped);
            var found = async ? await connection.QueryAsync(scoped, token) : connection.Query(scoped);
            if (request.RowBudget is { } budget && found.Count > budget)
                throw new SpoServerRowLimitException();
            if (companies is not null)
                found = [.. found.Select(row =>
                {
                    var values = companies.Read(row);
                    companies.Count(row);
                    return values;
                })];
            if (found.Count > 0)
                await RecordProjectionReadAuditAsync(async, info, null, query, "projection", found.Count, null, token, companies);
            rows.Values = [.. found.Select(row => (IReadOnlyList<SpoWireValue>)[.. row.Select(static cell => SpoWireValue.From(cell))])];
        }, ct);

    // Runs related loads under a row budget (null for none), and leaves no budget behind whatever happens.
    private async Task WithRowBudgetAsync(int? remaining, Func<Task> load)
    {
        serverRowBudget = remaining is { } rows ? new ServerRowBudget(rows) : null;
        try
        {
            await load();
        }
        finally
        {
            serverRowBudget = null;
        }
    }

    /// <summary>The rows a server answer may still carry (card P1.F26.19).</summary>
    private sealed class ServerRowBudget(int remaining)
    {
        public int Remaining { get; private set; } = remaining;

        /// <summary>The page size of the next statement: one row past what is left.</summary>
        public int Take => Remaining + 1;

        /// <exception cref="SpoServerRowLimitException">The rows read pass the budget.</exception>
        public void Spend(int rows)
        {
            Remaining -= rows;
            if (Remaining < 0)
                throw new SpoServerRowLimitException();
        }
    }

    // Every node of the include tree: the targets of its association for the rows above it, read under the caller's filters like any load.
    private async Task AddIncludesAsync(bool async, List<IncludeNode> nodes, List<object> roots, string[] prefix, bool includeDeleted, ServerRowsBuilder rows, CancellationToken ct)
    {
        foreach (var node in nodes)
        {
            string[] path = [.. prefix, node.Association.Name];
            var loaded = await LoadAssociationAsync(async, node.OwnerInfo, node.Association, node.TargetInfo, roots, includeDeleted, ct, cacheRender: true);
            var level = new ServerRowsBuilder();
            await RecordEntityListReadAuditAsync(async, node.TargetInfo, "load", null, loaded, ct);
            await AddRowsAsync(async, node.TargetInfo, loaded, level, ct);
            rows.Included.Add(new SpoRemoteIncluded
            {
                Path = path,
                Rows = level.Rows,
                Links = node.Association.Kind == AssociationKind.Collection && node.Association.ForeignKeyFieldNumbers.Count == 0 ? LinkPairs(node.OwnerInfo, node.Association, roots) : null,
            });
            await AddIncludesAsync(async, node.Children, loaded, path, includeDeleted, rows, ct);
        }
    }

    private List<IReadOnlyList<SpoWireValue>> LinkPairs(EntityInfo ownerInfo, AssociationMetadata association, IEnumerable<object> owners)
    {
        var pairs = new List<IReadOnlyList<SpoWireValue>>();
        foreach (var owner in owners)
        {
            if (association.GetValue(owner) is not IEnumerable members)
                continue;
            var ownerKey = SpoWireValue.From(ownerInfo.KeyOf(owner).ValueAt(0));
            foreach (var member in members)
                if (member is SPOLiteObject linked)
                    pairs.Add([ownerKey, SpoWireValue.From(InfoFor(linked.GetType()).KeyOf(linked).ValueAt(0))]);
        }
        return pairs;
    }

    /// <summary>Count, any and the aggregates of a query by entity id and field number; the answer is the plain CLR value the terminal gives.</summary>
    /// <remarks>
    /// Card P1.F26.23: after <c>Skip</c> or <c>Take</c> the scalar is over the page, ordered as the local translator orders it (the sort, then the
    /// key); without either the order is left out, as it changes nothing. An aggregate over a column the local translator refuses is refused by
    /// the same rule (<see cref="QueryTranslator.Aggregatable"/> with this provider's dialect), before anything is read.
    /// </remarks>
    internal async Task<object?> ServerScalarAsync(bool async, ServerQuery request, SpoRemoteTerminal terminal, int? field, CancellationToken ct)
    {
        var info = ServerEntity(request.Entity);
        var paged = request.Skip is not null || request.Take is not null;
        object? result = null;
        await ServerReadAsync(async, "ServerScalar", info, async (token, _) =>
        {
            // Without a page the order changes nothing and is not sent, but a local query refuses a sort over a withheld field at OrderBy,
            // whatever follows: build the ordered query once for that refusal only.
            if (!paged && request.Sort is { Count: > 0 })
                BuildServerQuery(info, request, ordered: true);
            var query = BuildServerQuery(info, request, ordered: paged, pageKey: paged);
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            switch (terminal)
            {
                case SpoRemoteTerminal.Count or SpoRemoteTerminal.LongCount:
                    var count = async ? await connection.CountAsync(rowScope.Query(query), token) : connection.Count(rowScope.Query(query));
                    await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, token);
                    result = terminal == SpoRemoteTerminal.Count ? (object)checked((int)count) : count;
                    break;
                case SpoRemoteTerminal.Any:
                    result = async ? await connection.AnyAsync(rowScope.Query(query), token) : connection.Any(rowScope.Query(query));
                    await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, token);
                    break;
                case SpoRemoteTerminal.Sum or SpoRemoteTerminal.Min or SpoRemoteTerminal.Max or SpoRemoteTerminal.Average:
                    var column = info.FindColumnByNumber(field ?? throw Invalid());
                    if (column < 0)
                        throw Invalid();
                    var name = info.Table.Columns[column].Name;
                    var local = terminal switch
                    {
                        SpoRemoteTerminal.Sum => QueryTerminal.Sum,
                        SpoRemoteTerminal.Min => QueryTerminal.Min,
                        SpoRemoteTerminal.Max => QueryTerminal.Max,
                        _ => QueryTerminal.Average,
                    };
                    // The local translator's rule with this provider's dialect: a column whose stored form does not compare in SQL is SPO1013.
                    if (!QueryTranslator.Aggregatable(Dialect, local, info.Table.Columns[column], info.PropertyAt(column)))
                        throw SpoQueryNotSupportedException.ForColumn(name, QueryTranslator.TypeName(info.Table.Columns[column]), info.Metadata.Id.Value, info.PropertyAt(column).Number);
                    rowScope.Grants?.Refuse(info, name); // an aggregate would probe a withheld value (card P1.F10.9)
                    var kind = terminal switch
                    {
                        SpoRemoteTerminal.Sum => SpoAggregate.Sum,
                        SpoRemoteTerminal.Min => SpoAggregate.Min,
                        SpoRemoteTerminal.Max => SpoAggregate.Max,
                        _ => SpoAggregate.Average,
                    };
                    var stored = async ? await connection.AggregateAsync(rowScope.Query(query), kind, name, token) : connection.Aggregate(rowScope.Query(query), kind, name);
                    await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, token);
                    // Card P1.F26.12a: nothing to aggregate travels as null and an integer sum as the long the database gave (D-171 (7)); the client
                    // applies LINQ's rules to both (0 for a sum of nothing, an error or null for the others, OverflowException for an int sum
                    // that does not fit), as it does for every answer, so the server never fails the request for them.
                    var property = info.PropertyAt(column);
                    result = stored is null or DBNull
                        ? null
                        : terminal == SpoRemoteTerminal.Sum && (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) is var sumType
                            && (sumType == typeof(int) || sumType == typeof(long))
                            ? Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture)
                            : Aggregated(property, local, stored);
                    break;
                default:
                    throw Invalid(); // a list terminal is a read, never a scalar
            }
        }, ct);
        return result;
    }

    /// <summary>
    /// Load an association for owners named by key. Each owner is read under the caller's read filter first, deleted ones included (a cascade reads
    /// a deleted owner's children); an owner that is missing or hidden has no children in the answer. A many-to-many load also answers the
    /// <c>[ownerKey, targetKey]</c> pairs.
    /// </summary>
    internal Task<SpoRemoteRows> ServerLoadAsync(bool async, SpoRemoteLoad load, CancellationToken ct) => ServerLoadAsync(async, load, null, ct);

    /// <summary>As <see cref="ServerLoadAsync(bool, SpoRemoteLoad, CancellationToken)"/>, with at most <paramref name="rowBudget"/> loaded rows.</summary>
    /// <exception cref="SpoServerRowLimitException">The owners have more related rows than the budget.</exception>
    internal async Task<SpoRemoteRows> ServerLoadAsync(bool async, SpoRemoteLoad load, int? rowBudget, CancellationToken ct)
    {
        var ownerInfo = ServerEntity(load.Entity);
        if (ownerInfo.KeyColumns.Count != 1)
            throw Invalid();
        var association = ownerInfo.Metadata.Associations.FirstOrDefault(a => string.Equals(a.Name, load.Association, StringComparison.Ordinal)) ?? throw Invalid();
        var target = model.FindEntity(association.TargetEntityId.Value) ?? throw Invalid();
        if (!target.IsReadable)
            throw Invalid();
        var ownerKeyProperty = ownerInfo.PropertyAt(ownerInfo.KeyColumns[0]);
        var ownerKeys = new List<object>(load.OwnerKeys.Count);
        foreach (var key in load.OwnerKeys)
            ownerKeys.Add(key.ToClr(ownerKeyProperty) ?? throw Invalid());
        return await ServerReadAsync(async, "ServerLoad", ownerInfo, async (token, rows) =>
        {
            // The owner check: only an owner this context may read has anything loaded for it.
            var owners = (await ReadByKeysAsync(async, ownerInfo, ownerInfo.Table.Columns[ownerInfo.KeyColumns[0]].Name, ownerKeys.Distinct().ToList(), hideDeleted: false, token, null))
                .OfType<object>().ToList();
            if (owners.Count == 0)
                return;
            List<object> items = [];
            await WithRowBudgetAsync(rowBudget, async () => items = await LoadAssociationAsync(async, ownerInfo, association, target, owners, load.IncludeDeleted, token));
            // The caller can ask directly for these rows, without a prior read of the owner; record the targets actually returned.
            await RecordEntityListReadAuditAsync(async, target, "load", null, items, token);
            await AddRowsAsync(async, target, items, rows, token);
            if (association.Kind == AssociationKind.Collection && association.ForeignKeyFieldNumbers.Count == 0)
                rows.Links = LinkPairs(ownerInfo, association, owners);
        }, ct);
    }

    /// <summary>Read the current rows of keys, soft-deleted ones as rows; a key whose row is missing or hidden comes back in <see cref="SpoRemoteRows.Gone"/>, the two not told apart.</summary>
    /// <remarks><paramref name="auditRead"/> is true only for the public refresh route, which also answers get-by-keys. Commit-internal refreshes do not record a separate read.</remarks>
    internal async Task<SpoRemoteRows> ServerRefreshAsync(bool async, SpoRemoteRefresh refresh, CancellationToken ct, bool auditRead = false)
    {
        var info = ServerEntity(refresh.Entity);
        if (info.KeyColumns.Count != 1)
            throw Invalid();
        var keyProperty = info.PropertyAt(info.KeyColumns[0]);
        var keys = new List<object>(refresh.Keys.Count);
        foreach (var key in refresh.Keys)
            keys.Add(key.ToClr(keyProperty) ?? throw Invalid());
        var result = await ServerReadAsync(async, "ServerRefresh", info, async (token, rows) =>
        {
            var found = await ReadByKeysAsync(async, info, info.Table.Columns[info.KeyColumns[0]].Name, keys.Distinct().ToList(), hideDeleted: false, token, null);
            if (auditRead)
                await RecordEntityListReadAuditAsync(async, info, "refresh", null, found, token);
            await AddRowsAsync(async, info, found, rows, token);
            var seen = found.OfType<SPOLiteObject>().Select(e => InfoFor(e.GetType()).KeyOf(e).ValueAt(0)).ToHashSet();
            rows.Gone = [.. refresh.Keys.Where(k => !seen.Contains(k.ToClr(keyProperty)!))];
        }, ct);
        return result;
    }

    // One read call of a server ObjectSpace (<info> is the class it reads, for the read-grant check): the entry/exit and cancellation scope of any read, the row builder, the typed lock error.
    private async Task<SpoRemoteRows> ServerReadAsync(bool async, string call, EntityInfo info, Func<CancellationToken, ServerRowsBuilder, Task> read, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, call);
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, call + "Async").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            CheckReadGranted(info); // D-178 (1): a class with no read grant is refused before any statement, as a local read is (card P1.F14.6b)
            var rows = new ServerRowsBuilder();
            await read(ct, rows);
            return rows.Build();
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private sealed class ServerRowsBuilder
    {
        public List<SpoRemoteRow> Rows { get; } = [];

        public IReadOnlyList<IReadOnlyList<SpoWireValue>>? Links { get; set; }

        public IReadOnlyList<SpoWireValue>? Gone { get; set; }

        public List<SpoRemoteIncluded> Included { get; } = [];

        public string? Continuation { get; set; }

        public IReadOnlyList<IReadOnlyList<SpoWireValue>>? Values { get; set; }

        public SpoRemoteRows Build() => new() { Rows = Rows, Links = Links, Gone = Gone, Included = Included.Count == 0 ? null : Included, Continuation = Continuation, Values = Values };
    }

    private async Task AddRowsAsync(bool async, EntityInfo asked, IEnumerable<object?> entities, ServerRowsBuilder rows, CancellationToken ct)
    {
        var list = entities as IReadOnlyList<object?> ?? [.. entities];
        if (model.CompanyMode)
            await ReadCompaniesAsync(async, list, ct);
        foreach (var item in list)
            if (item is SPOLiteObject entity)
                rows.Rows.Add(await ServerRowOfAsync(async, asked, entity, ct, stored: true));
    }

    /// <summary>
    /// The companies of the saved company-owned rows of an answer, read together: one keyed statement per class and chunk of keys, instead of one
    /// per row when each row's company is asked (card P1.F26.19). Each company is remembered for its object, as a single read remembers it.
    /// </summary>
    /// <remarks>A row whose company is not found here (it left the active companies meanwhile) is read alone later, as before.</remarks>
    private async Task ReadCompaniesAsync(bool async, IReadOnlyList<object?> entities, CancellationToken ct)
    {
        Dictionary<EntityInfo, Dictionary<SpoKeyValue, SPOLiteObject>>? wanted = null;
        foreach (var item in entities)
        {
            if (item is not SPOLiteObject entity || TryGetCompany(entity, out _))
                continue;
            var info = InfoFor(entity.GetType());
            if (info.Table.CompanyColumn is null || info.KeyColumns.Count != 1 || !TryTracked(entity, out var tracked) || tracked.IsNew)
                continue;
            wanted ??= [];
            if (!wanted.TryGetValue(info, out var byKey))
                wanted[info] = byKey = [];
            byKey[tracked.Key] = entity;
        }
        if (wanted is null)
            return;
        foreach (var (info, byKey) in wanted)
        {
            var keyColumn = info.Table.Columns[info.KeyColumns[0]].Name;
            var company = info.Table.CompanyColumn!; // Safe: only classes with a company column are wanted.
            var keys = byKey.Keys.Select(static k => k.ValueAt(0)).ToList();
            var perBatch = KeysPerStatement(new SpoQuery(info.Table, null, [], null, null));
            for (var start = 0; start < keys.Count; start += Math.Min(perBatch, keys.Count))
            {
                Checkpoint(ct); // a statement boundary (D-81)
                var query = new SpoQuery(info.Table,
                    new SpoKeyInPredicate([keyColumn], [.. keys.Skip(start).Take(perBatch).Select(static k => (IReadOnlyList<object>)[k])]), [], null, null, [keyColumn, company]);
                TraceAs(Diagnostics.SpoTraceOperation.Query, info);
                var found = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
                foreach (var row in found)
                    if (row[0] is { } key && row[1] is Guid id && byKey.TryGetValue(new SpoKeyValue(key), out var entity))
                        CompaniesW.AddOrUpdate(entity, id);
            }
        }
    }

    /// <summary>
    /// A row as the wire carries it: key, version, the concrete class where it differs from the one asked, the company of a company-owned row, and every field
    /// the context may read. A field it may not read is absent and listed as withheld, which tells the client to withhold it (SPO1169), never a default value.
    /// </summary>
    internal async ValueTask<SpoRemoteRow> ServerRowOfAsync(bool async, EntityInfo asked, SPOLiteObject entity, CancellationToken ct, bool stored = false)
    {
        var info = InfoFor(entity.GetType());
        var grants = IsSystem ? null : rowScope.Grants?.Of(info);
        var slots = info.Slots(entity);
        var fields = new List<SpoWireField>(info.ColumnProperties.Count);
        List<int>? withheld = null;
        for (var column = 0; column < info.ColumnProperties.Count; column++)
        {
            if (info.ColumnProperties[column] is not { } property || info.IsKeyColumn(column) || column == info.VersionColumn)
                continue;
            if ((grants is not null && grants.ReadDenied[column]) || (slots[column] is var slot and >= 0 && (entity.SpoIsNotGranted(slot) || entity.SpoIsDelayedUnloaded(slot))))
            {
                // Listed as well as absent, so the row says the same where it answers a commit entry (card P1.F26.21).
                (withheld ??= []).Add(property.Number);
                continue;
            }
            fields.Add(new SpoWireField(property.Number, stored ? StoredWireValueOf(info, entity, column) : WireValueOf(info, entity, column)));
        }
        Guid? company = null;
        if (model.CompanyMode && info.Table.CompanyColumn is not null)
            company = await CompanyOfAsync(async, info, entity, 0, ct);
        return new SpoRemoteRow
        {
            Entity = ReferenceEquals(info, asked) ? null : info.Metadata.Id.Value,
            Key = SpoWireValue.From(info.KeyOf(entity).ValueAt(0)),
            Version = info.HasVersion ? entity.SystemVersion : null,
            Company = company,
            Fields = fields,
            Withheld = withheld,
        };
    }
}
