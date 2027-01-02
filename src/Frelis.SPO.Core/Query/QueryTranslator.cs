using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Core.Query;

/// <summary>Turns the recorded expression into a neutral <see cref="SpoQuery"/> (D-32, D-45, D-46).</summary>
/// <remarks>
/// Columns come from the entity's metadata only; captured variables are evaluated to values that become parameters.
/// Anything outside the subset throws <see cref="SpoQueryNotSupportedException"/>. Null comparisons follow C# semantics.
/// </remarks>
internal sealed partial class QueryTranslator(EntityInfo info, ISqlDialect? dialect = null, Func<Type, EntityInfo>? infoFor = null, object? space = null,
    Func<Type, EntityInfo?>? findEntity = null)
{
    // The class the query reads: the queried class, or a class below it after OfType<T>() (card P1.F2b.7, D-84).
    private EntityInfo info = info;

    // The alias of the outer side of a join; each joined side is j1, j2, …; a join always qualifies its columns (A-03).
    private const string OuterAlias = "j0";

    private readonly List<IncludeNode> includes = [];
    private IncludeNode? lastInclude;
    private SpoPredicate? where;
    private readonly List<SpoOrdering> ordering = [];
    private int skip;
    private int? take;
    private bool includeDeleted;
    private bool onlyDeleted;
    private bool readOnly;
    private List<string>? ignoredFilters; // IgnoreFilter(name): validated against the entity, in the order written (card P1.F10.7b)
    private bool paged;
    private bool reverseOrder;
    private bool distinct;       // Select(...).Distinct(): SELECT DISTINCT over the projected columns (card P1.F18.11)
    private bool entityDistinct; // Distinct() on entities: unique keys make it a no-op, but a Select after it would not be distinct
    private QueryTerminal terminal = QueryTerminal.List;
    private Projection? projection;
    private int? aggregateColumn;
    private SpoValueExpression? aggregateExpression;
    private GroupPlan? group;
    private Func<Expression, ParameterExpression, ColumnRef?>? resolver;
    private List<FindSlot>? slots; // set when the translation may become a cached plan: every value the predicate takes, in the order it is read (P1.F5.1b)
    private bool verifyCache; // verify a query plan without using a nested filter plan
    private ValueTape? tape; // the values the shape scan already read: a value is evaluated once, and a read the scan did not make is known (card P1.F6.5)
    private OrderingCollations? collations; // the model's, to refuse a culture it does not declare; null leaves the refusal to the renderer
    private bool pathsJoined; // FindObject hands the translator a join list (card P1.F18.27): a path is joined as Where joins it, and its plan is not cached
    private bool inAlias;     // true while translating the body of a [SpoAlias] (card P1.F5e.2b): ad-hoc arithmetic in user Where stays refused (SPO1013)
    private readonly List<SpoReferenceJoin> references = []; // card P1.F18.2: one LEFT JOIN per reference path the query reads, parents first

    // The alias of the queried table when the query reads reference paths: each path's join qualifies its columns, so ours must be too.
    internal const string PathAlias = "t";

    /// <summary>Translates one predicate for <c>FindObject</c> and records its value slots, so the result can serve as a cached plan.</summary>
    internal static SpoPredicate TranslatePredicate(LambdaExpression lambda, EntityInfo info, ISqlDialect? dialect, List<FindSlot> slots,
        Func<Type, EntityInfo?>? findEntity = null, ValueTape? tape = null, List<SpoReferenceJoin>? joins = null, object? space = null)
    {
        var translator = new QueryTranslator(info, dialect, space: space, findEntity: findEntity) { slots = slots, tape = tape, pathsJoined = joins is not null };
        var predicate = translator.Predicate(lambda, lambda.Parameters[0]);
        joins?.AddRange(translator.references); // the LEFT JOINs of the reference paths the predicate reads, as Where adds them (card P1.F18.27)
        return predicate;
    }

    /// <summary>Translates the expression; for an aggregate terminal, <c>AggregateColumn</c> is the index of the column it aggregates.</summary>
    /// <remarks><c>Target</c> is the class whose rows the query reads and whose objects it returns: the queried class, or the class an
    /// <c>OfType&lt;T&gt;()</c> narrowed it to (card P1.F2b.7).</remarks>
    public static (SpoQuery Query, QueryTerminal Terminal, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project, int? AggregateColumn, IReadOnlyList<IncludeNode> Includes, bool IncludeDeleted, bool ReadOnly, IReadOnlyList<string> IgnoredFilters, EntityInfo Target) Translate(
        Expression expression, EntityInfo info, ISqlDialect? dialect = null, Func<Type, EntityInfo>? infoFor = null, object? space = null,
        Func<Type, EntityInfo?>? findEntity = null, OrderingCollations? collations = null, List<FindSlot>? slots = null, ValueTape? tape = null, bool verifyCache = false)
    {
        ObjectSpace.SpoObjectSpace.RefuseNonPersistentStatement(info);
        var translator = new QueryTranslator(info, dialect, infoFor, space, findEntity) { collations = collations, slots = slots, tape = tape, pathsJoined = true, verifyCache = verifyCache };
        translator.Visit(expression);
        translator.group?.Validate(translator.terminal);
        var shaping = translator.projection ?? translator.join?.Projection;
        Func<IReadOnlyList<object?>, object?>? project = shaping is null ? translator.group?.Shape?.Build : shaping.Build;
        return (translator.Build(), translator.terminal, shaping, project, translator.aggregateColumn, translator.includes, translator.includeDeleted || translator.onlyDeleted, translator.readOnly, (IReadOnlyList<string>?)translator.ignoredFilters ?? [], translator.info);
    }

    // True while a view definition is translated (card P1.F19.2): a grouped Select is read for its outputs only, and may build a combined key.
    private bool viewDefinition;

    /// <summary>
    /// Translates the definition of a view (card P1.F19.2): the one query and, for each member of the view's initializer, the indexes in the
    /// query's select list that it reads (one, or the parts of a combined key).
    /// </summary>
    /// <remarks>
    /// The translator is the one that serves every other query; a definition is refused when it is not a plain read: no ordering, paging, join,
    /// terminal, include, distinct, read-only, ignored filter or deleted-only read. Every refusal is SPO1013 naming the operator or column;
    /// the compiler turns it into the activation error of the view.
    /// </remarks>
    internal static (SpoQuery Query, EntityInfo Target, IReadOnlyDictionary<string, IReadOnlyList<int>> Members) TranslateView(
        Expression expression, EntityInfo info, ISqlDialect dialect, Func<Type, EntityInfo>? infoFor, object space, Func<Type, EntityInfo?> findEntity,
        OrderingCollations? collations)
    {
        var translator = new QueryTranslator(info, dialect, infoFor, space, findEntity) { collations = collations, viewDefinition = true };
        translator.Visit(expression);
        translator.group?.Validate(translator.terminal);
        if (translator.terminal != QueryTerminal.List || translator.ordering.Count > 0 || translator.paged || translator.join is not null
            || translator.includes.Count > 0 || translator.distinct || translator.entityDistinct || translator.readOnly || translator.onlyDeleted
            || translator.ignoredFilters is { Count: > 0 })
            throw SpoQueryNotSupportedException.ForOperator(translator.terminal != QueryTerminal.List ? translator.terminal.ToString() : nameof(Queryable.Select));
        var query = translator.Build();
        var members = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        if (translator.group is { Shape: { } shape })
        {
            var names = query.Grouping!.Outputs.Select(static output => output.Name).ToList();
            int IndexOf(GroupValue value) => value.DecimalAverage
                ? throw SpoQueryNotSupportedException.ForColumn(value.Schema.Name, "decimal average")
                : names.IndexOf(value.Output.Name);
            foreach (var (member, value) in shape.Members)
                members[member] = [IndexOf(value)];
            foreach (var (member, parts) in shape.KeyParts)
                members[member] = [.. parts.Select(IndexOf)];
        }
        else if (translator.projection is { } projection)
        {
            foreach (var (member, column) in projection.MemberColumns)
                members[member] = column is null ? throw SpoQueryNotSupportedException.ForOperator(member) : [projection.Columns.ToList().IndexOf(column)];
        }
        if (members.Count == 0)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
        return (query, translator.info, members);
    }

    // The one way the translator reads a captured value or a folded part of the query (card P1.F6.5): from the tape the shape scan filled, or evaluated.
    private object? Value(Expression e) => ValueTape.Read(tape, e);

    private SpoQuery Build()
    {
        var predicate = where;
        // Only an entity that keeps soft delete filters deleted rows (D-50, D-52). OnlyDeleted() turns the filter round (P1.F5.6);
        // IncludeDeleted() drops it.
        if (info.HasSoftDelete && (onlyDeleted || !includeDeleted))
        {
            var filter = info.DeletedRows(onlyDeleted);
            predicate = predicate is null ? filter : new SpoAndPredicate(predicate, filter);
        }

        if (group is not null)
            return BuildGrouped(predicate);

        // The primary key as the last key makes Skip/Take and the order the caller asked for deterministic. A query without Skip, Take or
        // OrderBy gets no order at all (as in EF Core): its rows come in database order.
        // A condition over children correlates to the queried table's alias, which an explicit join already renames.
        if (join is not null && CollectionConditions.Contains(predicate))
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Join));
        var key = info.Table.PrimaryKey[0];
        // A distinct projection cannot be ordered by a column it does not select (PostgreSQL and SQL Server refuse it, and the rows would be
        // another set), and its page needs an order of its own; the primary key is not appended, it would make every row distinct.
        if (distinct && (ordering.Any(o => !projection!.Columns.Contains(o.Column)) || (paged && ordering.Count == 0)))
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Distinct));
        IReadOnlyList<SpoOrdering> keys = distinct || ordering.Any(o => o.Column == key) || (!paged && ordering.Count == 0 && includes.Count == 0) ? ordering : [.. ordering, new SpoOrdering(key, false)];
        if (reverseOrder)
            keys = keys.Select(static order => order with { Descending = !order.Descending }).ToArray();
        // Counts ignore the projection, except a distinct one, which counts its distinct rows; everything else reads only the projected columns.
        var columns = projection is not null && (distinct || terminal is not (QueryTerminal.Count or QueryTerminal.LongCount or QueryTerminal.Any))
            ? projection.Columns
            : null;
        var selectExpressions = columns is not null ? projection?.Expressions : null;
        var query = new SpoQuery(info.Table, predicate, keys, skip > 0 ? skip : null, take, columns)
        {
            Distinct = distinct,
            SelectExpressions = selectExpressions,
            AggregateExpression = aggregateExpression,
        };
        if (references.Count > 0)
        {
            // Card P1.F18.2: an explicit Join keeps its own aliases; a path beside it is not supported yet.
            if (join is not null)
                throw SpoQueryNotSupportedException.ForOperator(references[0].Path);
            return query with { Alias = PathAlias, References = [.. references] };
        }
        return join is null ? query : BuildJoined(query);
    }

    private void Visit(Expression expression)
    {
        switch (expression)
        {
            case ConstantExpression root:
                // The root's own restriction (Query(parent, collection)) comes first; every Where is ANDed to it.
                if (root.Value is ISpoQueryRoot { Restriction: { } restriction })
                    where = restriction;
                return;
            case MethodCallExpression call when call.Arguments.Count > 0:
                Visit(call.Arguments[0]);
                Apply(call);
                return;
            default:
                throw SpoQueryNotSupportedException.ForOperator(expression.NodeType.ToString());
        }
    }

    private static readonly Dictionary<string, QueryTerminal> Terminals = new()
    {
        [nameof(Queryable.First)] = QueryTerminal.First,
        [nameof(Queryable.Last)] = QueryTerminal.First,
        [nameof(Queryable.LastOrDefault)] = QueryTerminal.FirstOrDefault,
        [nameof(Queryable.FirstOrDefault)] = QueryTerminal.FirstOrDefault,
        [nameof(Queryable.Single)] = QueryTerminal.Single,
        [nameof(Queryable.SingleOrDefault)] = QueryTerminal.SingleOrDefault,
        [nameof(Queryable.Count)] = QueryTerminal.Count,
        [nameof(Queryable.LongCount)] = QueryTerminal.LongCount,
        [nameof(Queryable.Any)] = QueryTerminal.Any,
    };

    private static readonly Dictionary<string, QueryTerminal> AggregateTerminals = new()
    {
        [nameof(Queryable.Sum)] = QueryTerminal.Sum,
        [nameof(Queryable.Min)] = QueryTerminal.Min,
        [nameof(Queryable.Max)] = QueryTerminal.Max,
        [nameof(Queryable.Average)] = QueryTerminal.Average,
    };

    private void IgnoreFilter(string? filterName)
    {
        var declared = info.GlobalFilters.FirstOrDefault(f => string.Equals(f.Name, filterName, StringComparison.Ordinal));
        if (declared is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.GlobalFilterUnknown, CoreMessages.GlobalFilterUnknown(info.Metadata.ClrName, filterName ?? string.Empty));
        if (!declared.CanIgnore)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.GlobalFilterNotIgnorable, CoreMessages.GlobalFilterNotIgnorable(info.Metadata.ClrName, declared.Name));
        ignoredFilters ??= [];
        if (!ignoredFilters.Contains(declared.Name, StringComparer.Ordinal))
            ignoredFilters.Add(declared.Name);
    }

    // The selector must be one column, read as it is: a conversion would change the type of the result (S-05b1).
    private void Aggregate(MethodCallExpression call, QueryTerminal terminal)
    {
        if (call.Arguments.Count != 2 || projection is not null)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var lambda = Selector(call, 1, 1);
        if (IsAliasMember(lambda.Body, lambda.Parameters[0], out var aliasName, out var aliasTree))
        {
            var expr = ExpandValueAlias(aliasName, aliasTree, lambda.Parameters[0]);
            if (CollectionConditions.ContainsValue(expr))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            var exprSchema = SqlRenderer.SchemaOfExpression(info.Table, expr);
            var exprClr = Nullable.GetUnderlyingType(aliasTree.ReturnType) ?? aliasTree.ReturnType;
            if (exprClr.IsEnum || !(dialect?.IsComparable(exprSchema) ?? DefaultIsComparable(exprSchema)))
                throw SpoQueryNotSupportedException.ForColumn(aliasName, TypeName(exprSchema));
            var number = exprSchema.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double;
            var date = exprSchema.StorageType is SpoStorageType.DateTime or SpoStorageType.DateTimeOffset or SpoStorageType.DateOnly or SpoStorageType.TimeOnly;
            var dec = exprSchema.StorageType == SpoStorageType.Decimal;
            var ok = terminal is QueryTerminal.Sum or QueryTerminal.Average ? number || dec : number || date || dec;
            if (!ok)
                throw SpoQueryNotSupportedException.ForColumn(aliasName, TypeName(exprSchema));
            this.terminal = terminal;
            aggregateColumn = -1;
            aggregateExpression = expr;
            return;
        }
        var column = Column(lambda.Body, lambda.Parameters[0]);
        var type = lambda.Body.Type;
        if (column is null || column.Index < 0 || (type != column.Property!.ClrType && Nullable.GetUnderlyingType(type) != column.Property.ClrType))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var schemaColumn = info.Table.Columns[column.Index];
        if (!Aggregatable(dialect, terminal, schemaColumn, column.Property!))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
        this.terminal = terminal;
        aggregateColumn = column.Index;
    }

    /// <summary>
    /// Whether a query may sort by <paramref name="column"/>: it compares in SQL on <paramref name="dialect"/>, and an enum stored by its camel-case name
    /// is not in value order (D-50; a Pascal-case name orders by name, TY-03). The one rule of a local query and of a server answering a remote one
    /// (card P1.F26.24).
    /// </summary>
    internal static bool Orderable(ISqlDialect? dialect, SchemaColumn column) =>
        (dialect?.IsComparable(column) ?? DefaultIsComparable(column)) && column.EnumFormat != SpoEnumFormat.TextCamelCase;

    /// <summary>
    /// Whether an aggregate may read <paramref name="column"/>: LINQ has Sum and Average only for numbers (decimal included); Min and Max also take a
    /// date (where D-61 allows). Enum, string (its order is culture-dependent in LINQ, ordinal in SQL) and bool are refused, as are columns that do
    /// not compare in SQL on <paramref name="dialect"/>. The one rule of a local query and of a server answering a remote one (card P1.F26.23).
    /// </summary>
    internal static bool Aggregatable(ISqlDialect? dialect, QueryTerminal terminal, SchemaColumn column, Abstractions.Metadata.PropertyMetadata property)
    {
        if (property.EnumUnderlyingType is not null || !(dialect?.IsComparable(column) ?? DefaultIsComparable(column)))
            return false;
        var number = column.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double;
        var date = column.StorageType is SpoStorageType.DateTime or SpoStorageType.DateTimeOffset or SpoStorageType.DateOnly or SpoStorageType.TimeOnly;
        var dec = column.StorageType == SpoStorageType.Decimal; // only where the provider compares it, checked above (D-67)
        return terminal is QueryTerminal.Sum or QueryTerminal.Average ? number || dec : number || date || dec;
    }

    private void Apply(MethodCallExpression call)
    {
        var name = call.Method.Name;
        var declaring = call.Method.DeclaringType;
        // A join's result is a DTO shaped by the selector, the last operator; before it, only more joins or the Select over a pair of sides
        // (card P1.F18.29).
        if (join is not null)
        {
            ApplyAfterJoin(call);
            return;
        }
        if (declaring == typeof(Queryable) && name is nameof(Queryable.Join) or nameof(Queryable.LeftJoin) or nameof(Queryable.GroupJoin))
        {
            JoinStep(call);
            return;
        }
        if (declaring == typeof(SpoQueryableExtensions) && name is nameof(SpoQueryableExtensions.Include) or nameof(SpoQueryableExtensions.ThenInclude))
        {
            Include(call, thenInclude: name == nameof(SpoQueryableExtensions.ThenInclude));
            return;
        }
        if (declaring == typeof(SpoQueryableExtensions) && name == nameof(SpoQueryableExtensions.IncludeDeleted))
        {
            if (!info.HasSoftDelete)
                throw SpoQueryNotSupportedException.ForOperator(name); // no soft delete: nothing is hidden to include
            includeDeleted = true;
            return;
        }
        if (declaring == typeof(SpoQueryableExtensions) && name == nameof(SpoQueryableExtensions.OnlyDeleted))
        {
            if (!info.HasSoftDelete)
                throw SpoQueryNotSupportedException.ForOperator(name); // no soft delete: there are no deleted rows to return
            onlyDeleted = true;
            return;
        }
        // IgnoreFilter changes the SQL by leaving one declared condition out; the name must be declared and ignorable (D-128).
        if (declaring == typeof(SpoQueryableExtensions) && name == nameof(SpoQueryableExtensions.IgnoreFilter))
        {
            IgnoreFilter(Value(call.Arguments[1]) as string);
            return;
        }
        // Where(SpoFilter) (card P1.F18.5b): the filter's predicate through the one filter renderer, ANDed like a lambda Where.
        if (declaring == typeof(SpoQueryableExtensions) && name == nameof(SpoQueryableExtensions.Where))
        {
            if (paged || projection is not null || group is not null || terminal != QueryTerminal.List)
                throw SpoQueryNotSupportedException.ForOperator(name);
            var filter = (SpoFilter)((ConstantExpression)call.Arguments[1]).Value!; // Safe: Where(SpoFilter) puts a checked filter there.
            var filtered = space is SpoObjectSpace objectSpace
                ? slots is null && !verifyCache
                    ? objectSpace.FilterPredicate(filter, info, references)
                    : objectSpace.RenderFilter(filter, info, slots, references)
                : FilterRenderer.Render(filter, info, null, dialect, "", slots, references, findEntity);
            where = where is null ? filtered : new SpoAndPredicate(where, filtered);
            return;
        }
        // The totals of a page (card P1.F18.3): the whole filtered query as one group, read as one row of aggregates and the count.
        if (declaring == typeof(Paging) && name == nameof(Paging.TotalsOf))
        {
            if (paged || projection is not null || group is not null || terminal != QueryTerminal.List)
                throw SpoQueryNotSupportedException.ForOperator("ToPage");
            var totals = (LambdaExpression)((UnaryExpression)call.Arguments[1]).Operand; // Safe: TotalsOf quotes its lambda.
            ordering.Clear(); // an aggregate over all rows has no order, and the dialects refuse one in a statement without GROUP BY
            var plan = new GroupPlan([], false);
            plan.Shape = CompileShape(plan, totals, withCount: true);
            group = plan;
            return;
        }
        // ReadOnly() changes what the results are, never the SQL: entities come back untracked and refuse writes (P1.F5.1d).
        if (declaring == typeof(SpoQueryableExtensions) && name == nameof(SpoQueryableExtensions.ReadOnly))
        {
            readOnly = true;
            return;
        }
        if (declaring != typeof(Queryable))
            throw SpoQueryNotSupportedException.ForOperator(name);
        if (name is nameof(Queryable.OfType) or nameof(Queryable.Cast))
        {
            // SQL would filter before paging and LINQ after; after a shaping operator there are no objects of a class left to narrow.
            if (paged || group is not null || projection is not null || terminal != QueryTerminal.List)
                throw SpoQueryNotSupportedException.ForOperator(name);
            Narrow(call, name == nameof(Queryable.OfType));
            return;
        }
        if (group is not null)
        {
            ApplyGrouped(call);
            return;
        }
        if (name == nameof(Queryable.GroupBy))
        {
            GroupBy(call);
            return;
        }

        if (name == nameof(Queryable.Distinct) && call.Arguments.Count == 1)
        {
            Distinct();
            return;
        }
        // After Select(...).Distinct() the page may be cut (Skip and Take): the order keys were fixed before the projection.
        if (projection is not null && !(distinct && name is nameof(Queryable.Skip) or nameof(Queryable.Take)) && !Terminals.ContainsKey(name) && !AggregateTerminals.ContainsKey(name)
            && name is not (nameof(Queryable.All) or nameof(Queryable.Contains) or nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault)))
            throw SpoQueryNotSupportedException.ForOperator(name); // Select is the last shaping operator
        if (AggregateTerminals.TryGetValue(name, out var aggregate))
        {
            Aggregate(call, aggregate);
            return;
        }
        if (name is nameof(Queryable.All) or nameof(Queryable.Contains))
        {
            var scalar = projection is not null ? TerminalOperands.ScalarProjection(call.Arguments[0]) : null;
            if (paged || (projection is not null && scalar is null))
                throw SpoQueryNotSupportedException.ForOperator(name);
            var (body, parameter) = TerminalOperands.Predicate(call, scalar);
            AddTerminalPredicate(body, parameter);
            terminal = QueryTerminal.Any;
            return;
        }
        if (name is nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault))
        {
            if (ordering.Count == 0 || call.Arguments.Count != 2)
                throw SpoQueryNotSupportedException.ForOperator(name);
            (skip, take) = TerminalOperands.At(skip, take, Value(call.Arguments[1]), name);
            terminal = name == nameof(Queryable.ElementAt) ? QueryTerminal.First : QueryTerminal.FirstOrDefault;
            return;
        }
        if (name is nameof(Queryable.Last) or nameof(Queryable.LastOrDefault))
        {
            if (ordering.Count == 0 || paged)
                throw SpoQueryNotSupportedException.ForOperator(name);
            reverseOrder = true;
        }
        if (Terminals.TryGetValue(name, out var found))
        {
            if (call.Arguments.Count == 2)
            {
                if (projection is not null)
                    throw SpoQueryNotSupportedException.ForOperator(name);
                // A predicate is a Where; after Skip/Take SQL would filter before paging, LINQ after.
                if (paged)
                    throw SpoQueryNotSupportedException.ForOperator(name);
                var lambda = Selector(call, 1, 1);
                AddTerminalPredicate(lambda.Body, lambda.Parameters[0]);
            }
            else if (call.Arguments.Count != 1)
            {
                throw SpoQueryNotSupportedException.ForOperator(name);
            }
            terminal = found;
            return;
        }

        switch (name)
        {
            case nameof(Queryable.Where) when !paged:
                var predicate = Predicate(Selector(call, 1, 1), Selector(call, 1, 1).Parameters[0]);
                if (!ReferenceEquals(predicate, AllTypes)) // x is T for the class or an ancestor: no condition (card P1.F2b.7)
                    where = where is null ? predicate : new SpoAndPredicate(where, predicate);
                return;
            case nameof(Queryable.OrderBy) when !paged:
            case nameof(Queryable.OrderByDescending) when !paged:
                ordering.Clear();
                ordering.Add(Order(call, name.EndsWith("Descending", StringComparison.Ordinal)));
                return;
            case nameof(Queryable.ThenBy) when !paged:
            case nameof(Queryable.ThenByDescending) when !paged:
                // A later key on the same operand cannot change the order, and SQL Server refuses a repeated ORDER BY column: the first stays.
                var then = Order(call, name.EndsWith("Descending", StringComparison.Ordinal));
                if (!ordering.Any(o => o.Column == then.Column && o.Collation == then.Collation && Equals(o.Expression, then.Expression)))
                    ordering.Add(then);
                return;
            case nameof(Queryable.Skip) when take is null:
                // Saturates: a total past int.MaxValue skips every row, as LINQ does, instead of overflowing.
                skip = (int)Math.Min((long)skip + Math.Max(0, Count(call.Arguments[1])), int.MaxValue);
                paged = true;
                return;
            case nameof(Queryable.Take):
                var wanted = Math.Max(0, Count(call.Arguments[1]));
                take = take is { } current ? Math.Min(current, wanted) : wanted;
                paged = true;
                return;
            case nameof(Queryable.Select):
                if (entityDistinct)
                    throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Distinct));
                var lambda = Selector(call, 1, 1);
                projection = Projection.Parse(lambda, info, references, findEntity, this);
                return;
            default:
                // Includes Where/OrderBy after Skip/Take: SQL would filter before paging, LINQ after.
                throw SpoQueryNotSupportedException.ForOperator(name);
        }
    }

    private void AddTerminalPredicate(Expression body, ParameterExpression parameter)
    {
        var predicate = Predicate(body, parameter);
        if (!ReferenceEquals(predicate, AllTypes))
            where = where is null ? predicate : new SpoAndPredicate(where, predicate);
    }

    // Distinct() (card P1.F18.11, D-165): after a projection of columns it is SELECT DISTINCT; on entities it changes nothing (keys are unique).
    // Not after Skip and Take (SQL would cut after the distinct, LINQ before it); a column that does not compare exactly in SQL is SPO1013.
    private void Distinct()
    {
        if (paged || group is not null || terminal != QueryTerminal.List || distinct)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Distinct));
        if (projection is null)
        {
            entityDistinct = true;
            return;
        }
        foreach (var schemaColumn in projection.SchemaColumns)
            if (schemaColumn is not null && !IsComparable(schemaColumn))
                throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
        distinct = true;
    }

    // Include(o => o.Customer) / ThenInclude(c => c.Region): a path of reference navigations, merged into a tree so a shared prefix loads once.
    private void Include(MethodCallExpression call, bool thenInclude)
    {
        // Entity queries only: after Select there are no entities to attach to.
        if (projection is not null || group is not null || infoFor is null || (thenInclude && lastInclude is null))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var lambda = Selector(call, 1, 1);
        if (lambda.Body is not MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: var owner } || owner != lambda.Parameters[0])
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var ownerInfo = thenInclude ? lastInclude!.TargetInfo : info;
        var association = ownerInfo.Metadata.Associations.FirstOrDefault(a => a.Name == property.Name);
        if (association is null)
            throw SpoQueryNotSupportedException.ForOperator(property.Name);
        var siblings = thenInclude ? lastInclude!.Children : includes;
        var node = siblings.FirstOrDefault(n => n.Association == association);
        if (node is null)
        {
            node = new IncludeNode(association, ownerInfo, infoFor(association.TargetClrType));
            siblings.Add(node);
        }
        lastInclude = node;
    }

    private static bool KeyReadAsStored(Expression body, ColumnRef column) =>
        (Nullable.GetUnderlyingType(body.Type) ?? body.Type) == column.Property!.ClrType;

    private static Expression Root(Expression e)
    {
        while (e is MethodCallExpression { Arguments.Count: > 0 } call)
            e = call.Arguments[0];
        return e;
    }

    private static LambdaExpression Selector(MethodCallExpression call, int argument, int parameters)
    {
        var lambda = (call.Arguments[argument] as UnaryExpression)?.Operand as LambdaExpression;
        return lambda is { } && lambda.Parameters.Count == parameters ? lambda : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
    }

    // Safe: Skip and Take take an int argument, so the evaluated value is a boxed int, never null.
    private int Count(Expression expression) => (int)Value(expression)!;

    private SpoOrdering Order(MethodCallExpression call, bool descending)
    {
        var lambda = Selector(call, 1, 1);
        if (resolver is null && IsAliasMember(lambda.Body, lambda.Parameters[0], out var aliasName, out var aliasTree))
        {
            var expr = ExpandValueAlias(aliasName, aliasTree, lambda.Parameters[0]);
            var exprSchema = SqlRenderer.SchemaOfExpression(info.Table, expr);
            if (!Orderable(dialect, exprSchema))
                throw SpoQueryNotSupportedException.ForColumn(aliasName, TypeName(exprSchema));
            var exprOrdering = new SpoOrdering("$expr:" + aliasName, descending) { Expression = expr };
            return call.Arguments.Count == 3 && CollationOf(call, exprSchema) is { } exprCollation ? exprOrdering with { Collation = exprCollation } : exprOrdering;
        }
        if (resolver is null && ChildTotal(lambda.Body, lambda.Parameters[0]) is { } total)
        {
            if (total.Kind == SpoCollectionKind.Count || call.Arguments.Count == 3
                || total.Kind == SpoCollectionKind.Registered && !Orderable(dialect, SqlRenderer.SchemaOfExpression(info.Table, total)))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            return new SpoOrdering("$collection:" + total.Collection + ":" + total.Kind + ":" + total.Field, descending) { Expression = total };
        }
        if (resolver is null && ComputedExpression(lambda.Body, lambda.Parameters[0]) is { } computed)
        {
            var schema = SqlRenderer.SchemaOfExpression(info.Table, computed);
            var operation = ComputedOperator(computed);
            if (!Orderable(dialect, schema))
                throw SpoQueryNotSupportedException.ForColumn(operation, TypeName(schema));
            var functionOrdering = new SpoOrdering("$function:" + operation, descending) { Expression = computed };
            return call.Arguments.Count == 3 && CollationOf(call, schema) is { } functionCollation
                ? functionOrdering with { Collation = functionCollation }
                : functionOrdering;
        }
        var column = Column(lambda.Body, lambda.Parameters[0]) ?? throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var schemaColumn = SchemaOf(column);
        if (!Orderable(dialect, schemaColumn))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
        var ordering = new SpoOrdering(schemaColumn.Name, descending);
        return call.Arguments.Count == 3 && CollationOf(call, schemaColumn) is { } collation ? ordering with { Collation = collation } : ordering;
    }

    // Card P1.F18.12 (D-154): OrderBy(key, comparer) with a culture's comparer, StringComparer.Create(culture, ignoreCase), orders by that
    // culture's Frelis SPO collation in SQL. Any other comparer is refused: it would be ignored by SQL, and the order is never sorted on the client.
    private string? CollationOf(MethodCallExpression call, SchemaColumn column)
    {
        var comparer = Value(call.Arguments[2]);
        if (comparer is null)
            return null; // LINQ's own default order, as without a comparer
        if (column.StorageType != SpoStorageType.String || comparer is not IEqualityComparer<string?> known
            || !StringComparer.IsWellKnownCultureAwareComparer(known, out var compareInfo, out var options)
            || options is not (CompareOptions.None or CompareOptions.IgnoreCase))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name + "(comparer)");
        var ignoreCase = options == CompareOptions.IgnoreCase;
        // The invariant culture's name is empty; its order is the general Unicode order (and so is that of a culture without its own).
        var name = compareInfo.Name.Length == 0 ? Abstractions.Metadata.SpoCollationAttribute.Unicode : compareInfo.Name;
        // A sort variant (de-DE_phoneb) is no collation name Frelis SPO makes; it is never shown or turned into SQL.
        var valid = TextCollation.IsValidName(name);
        if (collations is { Supported: false })
            throw new SpoObjectSpaceException(SpoObjectSpaceException.OrderingCollationNotSupported,
                CoreMessages.QueryCollationNotSupported(column.Name, valid ? name : "?"));
        if (!valid)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.OrderingCollationNotDeclared, CoreMessages.QueryCollationNotDeclared(column.Name, "?", ignoreCase));
        var sqlName = TextCollation.SqlNameOf(name, ignoreCase);
        if (collations is not null && !collations.IsDeclared(sqlName))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.OrderingCollationNotDeclared, CoreMessages.QueryCollationNotDeclared(column.Name, name, ignoreCase));
        return sqlName;
    }

    private SpoPredicate Predicate(LambdaExpression lambda, ParameterExpression x) => Predicate(lambda.Body, x);

    // Card P1.F2b.7: x is T, and OfType<T>() and Cast<T>() of the query's elements, against the class the query reads.
    private enum TypeMatch
    {
        All,      // T is the class or one of its ancestors (or another type every object of it is): no condition
        Narrower, // T is a class below it: the rows of T and its descendants
        None,     // T is a class of the same hierarchy outside the class's chain and descendants: no row
    }

    private (TypeMatch Match, EntityInfo? Target) MatchType(Type type, Type elements)
    {
        if (type.IsAssignableFrom(elements))
            return (TypeMatch.All, null);
        // A type that no class of this hierarchy is cannot be a filter: an error, never an empty result that hides a mistake.
        if (findEntity?.Invoke(type) is not { IsReadable: true, Levels: not null } target || !string.Equals(target.Identity, info.Identity, StringComparison.Ordinal))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.TypeNotInHierarchy, CoreMessages.QueryTypeNotInHierarchy(type.Name, info.Metadata.ClrName));
        return info.Table.TypeFilter is not SpoTypePredicate kept || kept.Types.Contains(target.Metadata.Id.Value) ? (TypeMatch.Narrower, target) : (TypeMatch.None, target);
    }

    // A predicate that keeps every row (x is T for T the class or an ancestor): it collapses where it stands, so Where adds nothing for it.
    private static readonly SpoConstantPredicate AllTypes = new(true);

    private static readonly SpoConstantPredicate NoRows = new(false);

    private SpoPredicate TypeIs(TypeBinaryExpression test, ParameterExpression x)
    {
        if (Unwrap(test.Expression) != x)
            throw SpoQueryNotSupportedException.ForOperator(nameof(ExpressionType.TypeIs));
        return MatchType(test.TypeOperand, x.Type) switch
        {
            (TypeMatch.All, _) => AllTypes,
            (TypeMatch.Narrower, var target) => target!.Table.TypeFilter!, // Safe: a class below another is not a root, so it has a type condition
            _ => NoRows,
        };
    }

    // OfType<T>() reads the class T from here on, with its type condition (the same as Query<T>() and as x is T); Cast<T>() only to a type
    // every element already is, since SQL cannot fail a row the way LINQ's cast would.
    private void Narrow(MethodCallExpression call, bool ofType)
    {
        var type = call.Method.GetGenericArguments()[0];
        var elements = ElementTypeOf(call.Arguments[0]);
        if (!ofType)
        {
            if (!type.IsAssignableFrom(elements))
                throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Cast));
            return;
        }
        var (match, target) = MatchType(type, elements);
        if (match == TypeMatch.All)
            return;
        // A narrower class's view holds every column of the class it narrows, so what was translated so far keeps its meaning.
        info = target!; // Safe: set for Narrower and None
        if (match == TypeMatch.None)
        {
            // No row can match: the conditions so far named the wider class's columns, which the other class may not have.
            where = NoRows;
            ordering.Clear();
        }
    }

    /// <summary>The element type of a query expression: the queryable a root constant holds, or T of its static type.</summary>
    /// <remarks>
    /// A query operator's result is typed <c>IQueryable&lt;T&gt;</c>, <c>IOrderedQueryable&lt;T&gt;</c> or <c>ISpoIncludableQueryable&lt;T, P&gt;</c>, so the
    /// element type is read without <c>Type.GetInterfaces</c>, which trimming cannot follow; anything else is evaluated to its queryable.
    /// </remarks>
    internal static Type ElementTypeOf(Expression source)
    {
        if (source is ConstantExpression { Value: IQueryable root })
            return root.ElementType;
        if (source.Type.IsGenericType && source.Type.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IQueryable<>) || definition == typeof(IOrderedQueryable<>) || definition == typeof(ISpoIncludableQueryable<,>)))
            return source.Type.GetGenericArguments()[0];
        return ValueTape.Read(null, source) is IQueryable queryable ? queryable.ElementType : throw SpoQueryNotSupportedException.ForOperator(source.NodeType.ToString());
    }

    // The parameter behind a cast to a type it already is (an upcast); a downcast is not unwrapped.
    private static Expression Unwrap(Expression e)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var operand } u && u.Type.IsAssignableFrom(operand.Type))
            e = operand;
        return e;
    }

    /// <summary>
    /// The parameter a member is read on, through casts that change nothing (<c>((Base)x).Member</c>); a cast to a narrower class without
    /// <c>OfType&lt;T&gt;()</c> first is SPO1013 naming the member (card P1.F2b.7). Any other owner is returned as it is.
    /// </summary>
    internal static Expression OwnerOf(Expression owner, string member, ParameterExpression x)
    {
        var unwrapped = Unwrap(owner);
        if (unwrapped != x && unwrapped is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } cast && Unwrap(cast.Operand) == x)
            throw SpoQueryNotSupportedException.ForOperator(member);
        return unwrapped;
    }

    private SpoPredicate Predicate(Expression e, ParameterExpression x)
    {
        switch (e)
        {
            case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } b:
            {
                var (left, right) = (Predicate(b.Left, x), Predicate(b.Right, x));
                return ReferenceEquals(left, AllTypes) ? right : ReferenceEquals(right, AllTypes) ? left : new SpoAndPredicate(left, right);
            }
            case BinaryExpression { NodeType: ExpressionType.OrElse or ExpressionType.Or } b:
            {
                var (left, right) = (Predicate(b.Left, x), Predicate(b.Right, x));
                return ReferenceEquals(left, AllTypes) || ReferenceEquals(right, AllTypes) ? AllTypes : new SpoOrPredicate(left, right);
            }
            case UnaryExpression { NodeType: ExpressionType.Not } u:
            {
                var operand = Predicate(u.Operand, x);
                return ReferenceEquals(operand, AllTypes) ? NoRows : new SpoNotPredicate(operand);
            }
            case TypeBinaryExpression { NodeType: ExpressionType.TypeIs } test:
                return TypeIs(test, x);
            case MethodCallExpression { Method.Name: nameof(Enumerable.Any) or nameof(Enumerable.All) } call
                when call.Method.DeclaringType == typeof(Enumerable) && CollectionOfCall(call, x) is not null:
                return Collection(call, x);
            case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
                or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } b:
                return Comparison(b, x);
            case MethodCallExpression { Type: var aggregateResult, Method.Name: nameof(SpoQueryFunctions.Aggregate), Method.DeclaringType: var aggregateOwner } call
                when aggregateResult == typeof(bool) && aggregateOwner == typeof(SpoQueryFunctions) && resolver is null
                    && ChildTotal(call, x) is { } aggregate:
                if (slots is not null)
                    throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
                return CollectionConditions.CompareRegistered(aggregate, SpoComparisonOperator.Equal, true, dialect);
            case MethodCallExpression { Type: var result, Method.DeclaringType: var owner } call
                when result == typeof(bool) && owner == typeof(SpoQueryFunctions) && resolver is null
                    && RegisteredFunctionExpression(call, x) is { } registered:
                return new SpoExpressionComparisonPredicate(registered, SpoComparisonOperator.Equal, new SpoConstantValueExpression(true, SpoStorageType.Boolean));
            case MethodCallExpression { Method.DeclaringType: var type } call when type == typeof(string):
                return StringMatch(call, x);
            case MethodCallExpression { Method.Name: nameof(Enumerable.Contains) } call when call.Method.DeclaringType != typeof(string):
                return Membership(call, x);
            case MemberExpression { Member.Name: "HasValue" } m when ValueTypeOf(m.Expression!, x) is { } valueOwner:
                // A nullable value type has a value when any of its member columns has one.
                return new SpoNotPredicate(ValueMatch(valueOwner, null));
            case MemberExpression { Member.Name: "HasValue" } m when IsAliasMember(m.Expression!, x, out var hvAlias, out var hvTree):
                return new SpoExpressionNullCheckPredicate(ExpandValueAlias(hvAlias, hvTree, x), false);
            case MemberExpression { Member.Name: "HasValue" } m when Column(m.Expression!, x) is { } column:
                return new SpoNullCheckPredicate(SchemaOf(column).Name, false);
            case MemberExpression { Expression: { } aliasOwner, Member: System.Reflection.PropertyInfo } alias
                when info.HasAliases && OwnerOf(aliasOwner, alias.Member.Name, x) == x && info.Alias(alias.Member.Name) is { } aliasTree:
                return ExpandAlias(alias.Member.Name, aliasTree, x);
            case var _ when !Uses(e, x) && e.Type == typeof(bool):
                // Safe: the guard above checked e.Type == typeof(bool) and a non-nullable bool is never null.
                return new SpoConstantPredicate((bool)Value(e)!);
            case var _ when Column(e, x) is { } column && SchemaOf(column).StorageType == SpoStorageType.Boolean:
                return new SpoComparisonPredicate(SchemaOf(column).Name, SpoComparisonOperator.Equal, true);
            default:
                throw SpoQueryNotSupportedException.ForOperator(e.NodeType.ToString());
        }
    }

    // Card P1.F5e.2a: an alias is its expression with the row put in for the parameter. It is translated as if the caller had written it, so the same
    // rules, field access and parameters apply; what the translator refuses stays refused (SPO1458), and nothing is ever evaluated on the client.
    private SpoPredicate ExpandAlias(string name, System.Linq.Expressions.LambdaExpression tree, ParameterExpression x)
    {
        var parameter = tree.Parameters[0];
        // Card P1.F5e.5: the alias of a class above the queried one reads the row as it is; its inputs are columns of the queried class's view too.
        var row = parameter.Type.IsAssignableFrom(x.Type) ? (Expression)x : Expression.Convert(x, parameter.Type);
        var body = new AliasSubstitution(parameter, row).Visit(tree.Body);
        var prev = inAlias;
        inAlias = true;
        try
        {
            return Predicate(body, x);
        }
        catch (SpoQueryNotSupportedException ex)
        {
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.AliasNotTranslated, CoreMessages.QueryAliasNotTranslated(name, ex.Message));
        }
        finally
        {
            inAlias = prev;
        }
    }

    private sealed class AliasSubstitution(ParameterExpression parameter, Expression row) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? row : node;
    }

    internal bool IsAliasMember(Expression e, ParameterExpression x, out string name, out LambdaExpression tree)
    {
        name = "";
        tree = null!;
        if (!info.HasAliases)
            return false;
        while (e is UnaryExpression { NodeType: ExpressionType.Convert } u && (Nullable.GetUnderlyingType(u.Type) == u.Operand.Type || u.Operand.Type.IsEnum))
            e = u.Operand;
        if (e is MemberExpression { Expression: { } aliasOwner, Member: System.Reflection.PropertyInfo } alias
            && OwnerOf(aliasOwner, alias.Member.Name, x) == x
            && info.Alias(alias.Member.Name) is { } found)
        {
            name = alias.Member.Name;
            tree = found;
            return true;
        }
        return false;
    }

    internal SpoValueExpression ExpandValueAlias(string name, LambdaExpression tree, ParameterExpression x)
    {
        var parameter = tree.Parameters[0];
        var row = parameter.Type.IsAssignableFrom(x.Type) ? (Expression)x : Expression.Convert(x, parameter.Type);
        var body = new AliasSubstitution(parameter, row).Visit(tree.Body);
        var prev = inAlias;
        inAlias = true;
        try
        {
            if (tree.ReturnType == typeof(bool) && TryValueExpression(body, x) is null)
            {
                var pred = Predicate(body, x);
                return new SpoConditionalValueExpression(pred,
                    new SpoConstantValueExpression(true, SpoStorageType.Boolean),
                    new SpoConstantValueExpression(false, SpoStorageType.Boolean),
                    SpoStorageType.Boolean);
            }
            return TranslateValueExpression(body, x);
        }
        catch (SpoQueryNotSupportedException ex)
        {
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.AliasNotTranslated, CoreMessages.QueryAliasNotTranslated(name, ex.Message));
        }
        finally
        {
            inAlias = prev;
        }
    }

    internal static SpoValueExpression ExpandValueAliasStatic(EntityInfo info, ISqlDialect? dialect, string name, LambdaExpression tree,
        Func<Type, EntityInfo?>? findEntity = null)
    {
        var x = tree.Parameters[0];
        var translator = new QueryTranslator(info, dialect, findEntity: findEntity);
        return translator.ExpandValueAlias(name, tree, x);
    }

    internal SpoValueExpression TranslateValueExpression(Expression e, ParameterExpression x) =>
        TryValueExpression(e, x) ?? throw SpoQueryNotSupportedException.ForOperator(e.NodeType.ToString());

    private RegisteredQueryFunctionExpression? RegisteredFunctionExpression(Expression expression, ParameterExpression parameter)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
            expression = conversion.Operand;
        if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(SpoQueryFunctions)
            || call.Method.Name != nameof(SpoQueryFunctions.Call))
            return null;

        const string operation = "registered scalar function";
        // An operand becomes a renderer parameter. The find-plan cache does not yet track registered function operands.
        if (slots is not null || Uses(call.Arguments[0], parameter) || Value(call.Arguments[0]) is not string name
            || !SpoQueryFunctionRegistration.IsLogicalName(name)
            || info.QueryFunctions is not { } functions || !functions.TryGetValue(name, out var function)
            || function.Registration.Kind != SpoQueryFunctionKind.Scalar || call.Type != function.Registration.ResultType
            || call.Arguments[1] is not NewArrayExpression { NodeType: ExpressionType.NewArrayInit } arguments
            || arguments.Expressions.Count != function.Registration.OperandTypes.Count)
            throw SpoQueryNotSupportedException.ForOperator(operation);

        var operands = new SpoValueExpression[arguments.Expressions.Count];
        for (var i = 0; i < operands.Length; i++)
        {
            var operand = arguments.Expressions[i];
            if (operand is UnaryExpression { NodeType: ExpressionType.Convert } boxed && boxed.Type == typeof(object))
                operand = boxed.Operand;
            var expected = function.Registration.OperandTypes[i];
            if (operand is ConstantExpression { Value: null } && (!expected.IsValueType || Nullable.GetUnderlyingType(expected) is not null))
            {
                operands[i] = new SpoConstantValueExpression(null, StorageTypeOf(expected));
                continue;
            }

            // Require a direct mapped field or a typed value. This follows the normal column and parameter paths.
            if (operand.Type != expected)
                throw SpoQueryNotSupportedException.ForOperator(operation);
            if (!Uses(operand, parameter))
                operands[i] = new SpoConstantValueExpression(Value(operand), StorageTypeOf(expected));
            else if (Column(operand, parameter) is { Index: >= 0, Output: null } column)
            {
                var schema = SchemaOf(column);
                var mapped = info.PropertyAt(column.Index);
                if (mapped.IsProtected)
                    throw SpoQueryNotSupportedException.ForProtected(mapped.ClrName);
                if (mapped.ClrType != (Nullable.GetUnderlyingType(expected) ?? expected) || mapped.ReferencedType is not null
                    || schema.StorageType != StorageTypeOf(expected))
                    throw SpoQueryNotSupportedException.ForOperator(operation);
                operands[i] = new SpoColumnValueExpression(schema.Name, schema.StorageType);
            }
            else
                throw SpoQueryNotSupportedException.ForOperator(operation);
        }
        return new RegisteredQueryFunctionExpression(function, operands, StorageTypeOf(call.Type));
    }

    internal SpoCollectionValueExpression? ChildTotal(Expression expression, ParameterExpression parameter)
    {
        var value = FilterBuilder.RegisteredAggregate(expression, parameter)
            ?? CollectionConditions.ValueOf(expression, call => CollectionOfCall(call, parameter)?.Name);
        if (value is null)
            return null;
        Func<Type, EntityInfo?>? find = findEntity ?? (infoFor is null ? null : type => infoFor(type));
        return CollectionConditions.BindValue(info, value, find, dialect);
    }

    internal SpoValueExpression? ComputedExpression(Expression expression, ParameterExpression parameter)
    {
        if (((SpoValueExpression?)RegisteredFunctionExpression(expression, parameter) ?? FunctionExpression(expression, parameter)) is { } function)
            return function;
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
            && Nullable.GetUnderlyingType(expression.Type) == operand.Type)
            expression = operand;
        if (expression is not BinaryExpression binary || !ScalarFunctions.IsNumeric(binary.Type)
            || ScalarFunctions.ArithmeticOperator(binary.NodeType) is not { } op || !Uses(binary, parameter))
            return null;

        var type = StorageTypeOf(binary.Type);
        var left = ArithmeticOperand(binary.Left, parameter);
        var right = ArithmeticOperand(binary.Right, parameter);
        if (ScalarFunctions.Promote(left.StorageType, right.StorageType) != type)
            throw SpoQueryNotSupportedException.ForOperator(binary.NodeType.ToString());
        return new SpoArithmeticValueExpression(op, left, right, type) { CheckStorage = true };
    }

    private SpoValueExpression ArithmeticOperand(Expression expression, ParameterExpression parameter)
    {
        ScalarFunctions.RequireArithmeticConversions(expression);
        if (ComputedExpression(expression, parameter) is { } computed)
            return computed;
        if (Uses(expression, parameter))
        {
            if (Column(expression, parameter) is { Index: >= 0, Property.EnumUnderlyingType: null } column
                && SchemaOf(column) is { } schema && ScalarFunctions.IsNumeric(schema.StorageType))
                return new SpoColumnValueExpression(schema.Name, schema.StorageType);
        }
        else if (ScalarFunctions.IsNumeric(expression.Type))
        {
            return new SpoConstantValueExpression(Value(expression), StorageTypeOf(expression.Type));
        }
        throw SpoQueryNotSupportedException.ForOperator(expression.NodeType.ToString());
    }

    private static string ComputedOperator(SpoValueExpression expression) => expression switch
    {
        RegisteredQueryFunctionExpression registered => registered.Function.Registration.Name,
        SpoFunctionValueExpression unary => unary.Function.ToString(),
        SpoArithmeticValueExpression arithmetic => arithmetic.Operator.ToString(),
        _ => throw SpoQueryNotSupportedException.ForOperator("computed value"),
    };

    private SpoFunctionValueExpression? FunctionExpression(Expression expression, ParameterExpression parameter, int depth = 1)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
            expression = conversion.Operand;

        if (ScalarFunctions.FromExpression(expression) is not { } function || !Uses(expression, parameter))
            return null;

        if (depth > ScalarFunctions.MaxChainLength)
            throw SpoQueryNotSupportedException.ForOperator(function.Function.ToString());
        SpoValueExpression? operand = FunctionExpression(function.Operand, parameter, depth + 1);
        if (operand is null && Column(function.Operand, parameter) is { Index: >= 0 } column)
        {
            var schema = SchemaOf(column);
            operand = new SpoColumnValueExpression(schema.Name, schema.StorageType);
        }
        if (operand is null && inAlias)
            operand = TryValueExpression(function.Operand, parameter);
        if (operand is null || ScalarFunctions.ResultType(function.Function, operand.StorageType) is not { } resultType)
            throw SpoQueryNotSupportedException.ForOperator(function.Function.ToString());
        return new SpoFunctionValueExpression(function.Function, operand, resultType);
    }

    private SpoValueExpression? TryValueExpression(Expression e, ParameterExpression x)
    {
        var targetType = e.Type;
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conv)
            e = conv.Operand;

        if (IsAliasMember(e, x, out var aliasName, out var aliasTree))
            return ExpandValueAlias(aliasName, aliasTree, x);
        if (inAlias && CollectionConditions.IsAliasAggregate(e) && ChildTotal(e, x) is { } total)
            return total;
        if (inAlias && FunctionExpression(e, x) is { } function)
            return function;

        if (!Uses(e, x))
        {
            var val = Value(e);
            var storage = StorageTypeOf(targetType);
            if (val is not null && storage == SpoStorageType.Decimal && val is not decimal)
                val = Convert.ToDecimal(val, CultureInfo.InvariantCulture);
            else if (val is not null && storage == SpoStorageType.Int32 && val is not int && !val.GetType().IsEnum)
                val = Convert.ToInt32(val, CultureInfo.InvariantCulture);
            return new SpoConstantValueExpression(val, storage);
        }

        switch (e)
        {
            case UnaryExpression { NodeType: ExpressionType.Negate or ExpressionType.NegateChecked } neg:
                return new SpoNegateValueExpression(TranslateValueExpression(neg.Operand, x), StorageTypeOf(targetType));
            case BinaryExpression { NodeType: ExpressionType.Divide, Left: var left, Right: var right } when inAlias:
                return new SpoArithmeticValueExpression(SpoArithmeticOperator.Divide, TranslateValueExpression(left, x), TranslateValueExpression(right, x), StorageTypeOf(targetType)) { CheckStorage = true };
            case BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked or ExpressionType.Multiply or ExpressionType.MultiplyChecked } arith:
            {
                var op = arith.NodeType switch
                {
                    ExpressionType.Add or ExpressionType.AddChecked => SpoArithmeticOperator.Add,
                    ExpressionType.Subtract or ExpressionType.SubtractChecked => SpoArithmeticOperator.Subtract,
                    _ => SpoArithmeticOperator.Multiply,
                };
                return new SpoArithmeticValueExpression(op, TranslateValueExpression(arith.Left, x), TranslateValueExpression(arith.Right, x), StorageTypeOf(targetType));
            }
            case ConditionalExpression cond:
            {
                var test = Predicate(cond.Test, x);
                return new SpoConditionalValueExpression(test, TranslateValueExpression(cond.IfTrue, x), TranslateValueExpression(cond.IfFalse, x), StorageTypeOf(targetType));
            }
            case BinaryExpression { NodeType: ExpressionType.Coalesce } coal:
                return new SpoCoalesceValueExpression(TranslateValueExpression(coal.Left, x), TranslateValueExpression(coal.Right, x), StorageTypeOf(targetType));
        }

        if (Column(e, x) is { Index: >= 0 } col)
        {
            var schema = SchemaOf(col);
            return new SpoColumnValueExpression(schema.Name, schema.StorageType);
        }

        return null;
    }

    private bool ContainsValueExpression(Expression e, ParameterExpression x)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conv)
            e = conv.Operand;
        if (IsAliasMember(e, x, out _, out _))
            return true;
        return e is BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.AddChecked or ExpressionType.Subtract or ExpressionType.SubtractChecked or ExpressionType.Multiply or ExpressionType.MultiplyChecked or ExpressionType.Divide or ExpressionType.Coalesce }
            or UnaryExpression { NodeType: ExpressionType.Negate or ExpressionType.NegateChecked }
            or ConditionalExpression;
    }

    internal static SpoStorageType StorageTypeOf(Type type)
    {
        var u = Nullable.GetUnderlyingType(type) ?? type;
        if (u.IsEnum)
            u = Enum.GetUnderlyingType(u);
        if (u == typeof(bool)) return SpoStorageType.Boolean;
        if (u == typeof(int) || u == typeof(short) || u == typeof(ushort) || u == typeof(byte) || u == typeof(sbyte)) return SpoStorageType.Int32;
        if (u == typeof(long) || u == typeof(uint) || u == typeof(ulong)) return SpoStorageType.Int64;
        if (u == typeof(double) || u == typeof(float)) return SpoStorageType.Double;
        if (u == typeof(decimal)) return SpoStorageType.Decimal;
        if (u == typeof(string)) return SpoStorageType.String;
        if (u == typeof(Guid)) return SpoStorageType.Guid;
        if (u == typeof(DateTime)) return SpoStorageType.DateTime;
        if (u == typeof(DateTimeOffset)) return SpoStorageType.DateTimeOffset;
        if (u == typeof(DateOnly)) return SpoStorageType.DateOnly;
        if (u == typeof(TimeOnly)) return SpoStorageType.TimeOnly;
        if (u == typeof(byte[])) return SpoStorageType.Binary;
        throw SpoQueryNotSupportedException.ForOperator(u.Name);
    }

    // The collection of x that an Enumerable call reads (x.Lines.Any(…)), or null for any other call.
    private AssociationMetadata? CollectionOfCall(MethodCallExpression call, ParameterExpression x)
    {
        var source = call.Arguments[0];
        while (source is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } u)
            source = u.Operand;
        return source is MemberExpression { Expression: { } owner, Member: System.Reflection.PropertyInfo property } && OwnerOf(owner, property.Name, x) == x
            ? CollectionConditions.CollectionOf(info, property.Name)
            : null;
    }

    private MethodCallExpression? CountCall(Expression e, ParameterExpression x)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } u)
            e = u.Operand;
        return e is MethodCallExpression { Method.Name: nameof(Enumerable.Count) } call && call.Method.DeclaringType == typeof(Enumerable)
            && call.Arguments.Count is 1 or 2 && CollectionOfCall(call, x) is not null ? call : null;
    }

    private (MethodCallExpression Call, AssociationMetadata Collection, SpoCollectionKind Kind)? ChildAggregate(Expression expression, ParameterExpression parameter)
    {
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
            && Nullable.GetUnderlyingType(expression.Type) == operand.Type)
            expression = operand;
        return expression is MethodCallExpression call && CollectionConditions.AggregateKind(call) is { } kind
            && CollectionOfCall(call, parameter) is { } collection ? (call, collection, kind) : null;
    }

    private SpoPredicate ChildAggregateComparison(BinaryExpression binary, ParameterExpression parameter)
    {
        var left = ChildAggregate(binary.Left, parameter);
        var found = left ?? ChildAggregate(binary.Right, parameter);
        if (found is not { } aggregate)
            throw SpoQueryNotSupportedException.ForOperator(binary.NodeType.ToString());
        var operand = left is not null ? binary.Right : binary.Left;
        var field = CollectionConditions.AggregateField(aggregate.Call);
        NumericComparisons.CheckConversion(left is not null ? binary.Left : binary.Right, field, constantComparison: false);
        if (slots is not null || Uses(operand, parameter))
            throw SpoQueryNotSupportedException.ForOperator(aggregate.Collection.Name);
        Func<Type, EntityInfo?>? find = findEntity ?? (infoFor is null ? null : type => infoFor(type));
        var child = CollectionConditions.ChildOf(aggregate.Collection, find);
        return CollectionConditions.Aggregate(info, aggregate.Collection, child, aggregate.Kind, field,
            Operator(binary.NodeType, flip: left is null), Value(operand), dialect);
    }

    // x.Lines.Any(), x.Lines.Any(l => …), x.Lines.All(l => …): never a join, so rows are never multiplied.
    private SpoPredicate Collection(MethodCallExpression call, ParameterExpression x)
    {
        var all = call.Method.Name == nameof(Enumerable.All);
        return InnerCondition(call, x, all ? SpoCollectionKind.All : SpoCollectionKind.Any, SpoComparisonOperator.Equal, 0);
    }

    private SpoPredicate CountComparison(BinaryExpression b, MethodCallExpression count, Expression operand, ParameterExpression x, bool flip)
    {
        NumericComparisons.CheckConversion(flip ? b.Right : b.Left, nameof(Enumerable.Count), constantComparison: false);
        if (Uses(operand, x) || Value(operand) is not { } raw || raw is not (int or long or short or byte))
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var value = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
        // A constant outside int cannot be a count of the database: the comparison is decided without asking it (C# on a non-negative number).
        if (value is > int.MaxValue or < int.MinValue)
        {
            var op = Operator(b.NodeType, flip);
            var high = value > 0;
            return new SpoConstantPredicate(op switch
            {
                SpoComparisonOperator.Equal => false,
                SpoComparisonOperator.NotEqual => true,
                SpoComparisonOperator.LessThan or SpoComparisonOperator.LessThanOrEqual => high,
                _ => !high,
            });
        }
        return InnerCondition(count, x, SpoCollectionKind.Count, Operator(b.NodeType, flip), (int)value);
    }

    private SpoPredicate InnerCondition(MethodCallExpression call, ParameterExpression x, SpoCollectionKind kind, SpoComparisonOperator op, int count)
    {
        var collection = CollectionOfCall(call, x)!; // Safe: the callers checked it.
        // A FindObject plan and an explicit join keep their own rules; a condition over children is not part of them.
        if (slots is not null)
            throw SpoQueryNotSupportedException.ForOperator(collection.Name);
        Func<Type, EntityInfo?>? find = findEntity ?? (infoFor is null ? null : t => infoFor(t));
        var child = CollectionConditions.ChildOf(collection, find);
        SpoPredicate? condition = null;
        if (call.Arguments.Count == 2)
        {
            var lambda = call.Arguments[1] is UnaryExpression { NodeType: ExpressionType.Quote } quote ? (LambdaExpression)quote.Operand : call.Arguments[1] as LambdaExpression;
            if (lambda is not { Parameters.Count: 1 })
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            var inner = new QueryTranslator(child, dialect, infoFor, space, findEntity) { collations = collations };
            condition = inner.Predicate(lambda.Body, lambda.Parameters[0]);
            // Reference paths of the child need joins of their own: not here yet.
            if (inner.references.Count > 0)
                throw SpoQueryNotSupportedException.ForOperator(collection.Name);
            if (ReferenceEquals(condition, AllTypes))
                condition = null;
        }
        else if (kind == SpoCollectionKind.All)
        {
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        }
        if (kind == SpoCollectionKind.All && condition is null)
            return new SpoConstantPredicate(true); // every child satisfies a condition that holds for every row
        return CollectionConditions.Create(info, collection, child, kind, condition, op, count);
    }

    private SpoPredicate Comparison(BinaryExpression b, ParameterExpression x)
    {
        var leftRegistered = FilterBuilder.RegisteredAggregate(b.Left, x);
        var rightRegistered = FilterBuilder.RegisteredAggregate(b.Right, x);
        if ((leftRegistered ?? rightRegistered) is { } registeredAggregate)
        {
            var limit = leftRegistered is null ? b.Left : b.Right;
            NumericComparisons.CheckConversion(leftRegistered is null ? b.Right : b.Left, registeredAggregate.Collection, constantComparison: false);
            if (slots is not null || resolver is not null || Uses(limit, x))
                throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
            Func<Type, EntityInfo?>? find = findEntity ?? (infoFor is null ? null : type => infoFor(type));
            var bound = CollectionConditions.BindValue(info, registeredAggregate, find, dialect);
            return CollectionConditions.CompareRegistered(bound, Operator(b.NodeType, flip: leftRegistered is null), Value(limit), dialect);
        }
        if (ChildAggregate(b.Left, x) is not null || ChildAggregate(b.Right, x) is not null)
            return ChildAggregateComparison(b, x);
        // x.Lines.Count() > 3 (card P1.F18.11): a correlated count compared with a constant.
        if (CountCall(b.Left, x) is { } leftCount)
            return CountComparison(b, leftCount, b.Right, x, flip: false);
        if (CountCall(b.Right, x) is { } rightCount)
            return CountComparison(b, rightCount, b.Left, x, flip: true);
        // x.ShipTo == value, x.BillTo == null (card P1.F2b.12): the whole value, member column by member column.
        if (ValueTypeOf(b.Left, x) is { } leftOwner)
            return ValueComparison(b, x, leftOwner, b.Right);
        if (ValueTypeOf(b.Right, x) is { } rightOwner)
            return ValueComparison(b, x, rightOwner, b.Left);
        // x == entity / x != entity: the element itself compared with an entity (or null) is its key column compared with the entity's key (D-179 (3)).
        if (ElementEntity(b, x) is { } element)
            return element;
        // D-93, card P1.F16.5: == and != on a searchable protected field compare its keyed hash; everything else on it stays SPO1013.
        if (SearchableOf(b.Left, x) is { } leftSearch)
            return SearchComparison(b, leftSearch, b.Right, x);
        if (SearchableOf(b.Right, x) is { } rightSearch)
            return SearchComparison(b, rightSearch, b.Left, x);
        // Keep the range-proved arithmetic and conditional/coalesce rules inside a value alias (card P1.F5e.2b).
        var allowExpr = inAlias
            ? ContainsValueExpression(b.Left, x) || ContainsValueExpression(b.Right, x)
            : IsAliasMember(b.Left, x, out _, out _) || IsAliasMember(b.Right, x, out _, out _);
        var leftFunction = resolver is not null ? null : inAlias ? FunctionExpression(b.Left, x) : ComputedExpression(b.Left, x);
        var rightFunction = resolver is not null ? null : inAlias ? FunctionExpression(b.Right, x) : ComputedExpression(b.Right, x);
        var scalar = leftFunction is not null || rightFunction is not null;
        if (allowExpr || scalar)
        {
            if (Uses(b.Left, x) && NumericComparisons.HasNumericConversion(b.Left))
                NumericComparisons.CheckConversion(b.Left, MemberOf(b.Left, x) ?? TargetMemberOf(b.Left, x) ?? b.Left.NodeType.ToString(), constantComparison: false);
            if (Uses(b.Right, x) && NumericComparisons.HasNumericConversion(b.Right))
                NumericComparisons.CheckConversion(b.Right, MemberOf(b.Right, x) ?? TargetMemberOf(b.Right, x) ?? b.Right.NodeType.ToString(), constantComparison: false);
            var leftExpr = leftFunction ?? TranslateValueExpression(b.Left, x);
            var rightExpr = rightFunction ?? TranslateValueExpression(b.Right, x);
            if (scalar && (leftExpr.StorageType != rightExpr.StorageType
                || leftExpr is not (SpoFunctionValueExpression or RegisteredQueryFunctionExpression or SpoArithmeticValueExpression or SpoColumnValueExpression or SpoConstantValueExpression)
                || rightExpr is not (SpoFunctionValueExpression or RegisteredQueryFunctionExpression or SpoArithmeticValueExpression or SpoColumnValueExpression or SpoConstantValueExpression)))
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
            var opExpr = Operator(b.NodeType, flip: false);
            var ls = SqlRenderer.SchemaOfExpression(info.Table, leftExpr);
            var rs = SqlRenderer.SchemaOfExpression(info.Table, rightExpr);
            if (leftExpr is not SpoConstantValueExpression && !CanCompare(dialect, ls, opExpr))
                throw SpoQueryNotSupportedException.ForColumn(ls.Name, TypeName(ls));
            if (rightExpr is not SpoConstantValueExpression && !CanCompare(dialect, rs, opExpr))
                throw SpoQueryNotSupportedException.ForColumn(rs.Name, TypeName(rs));
            if (rightExpr is SpoConstantValueExpression { Value: null } && opExpr is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual)
                return new SpoExpressionNullCheckPredicate(leftExpr, opExpr == SpoComparisonOperator.Equal);
            if (leftExpr is SpoConstantValueExpression { Value: null } && opExpr is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual)
                return new SpoExpressionNullCheckPredicate(rightExpr, opExpr == SpoComparisonOperator.Equal);
            if (scalar && (leftExpr is SpoConstantValueExpression { Value: null } || rightExpr is SpoConstantValueExpression { Value: null }))
                return new SpoConstantPredicate(false);
            if (scalar && leftExpr is SpoConstantValueExpression l)
                leftExpr = l with { Value = ComparisonValue(rs, isEnum: false, l.Value) };
            if (scalar && rightExpr is SpoConstantValueExpression r)
                rightExpr = r with { Value = ComparisonValue(ls, isEnum: false, r.Value) };
            return new SpoExpressionComparisonPredicate(leftExpr, opExpr, rightExpr);
        }
        var left = Column(b.Left, x);
        var right = Column(b.Right, x);
        if (left is not null && right is not null)
        {
            // Card P1.F18.1: two columns of the row, with C# null semantics; the grouped and joined forms keep refusing it.
            if (left.Output is not null || right.Output is not null || left.Index < 0 || right.Index < 0)
                throw SpoQueryNotSupportedException.ForOperator("column comparison");
            var (first, second) = (SchemaOf(left), SchemaOf(right));
            NumericComparisons.CheckConversion(b.Left, first.Name, constantComparison: false);
            NumericComparisons.CheckConversion(b.Right, second.Name, constantComparison: false);
            return new SpoColumnComparisonPredicate(first.Name, ColumnOperator(dialect, first, second, Operator(b.NodeType, flip: false)), second.Name);
        }
        if (left is null && right is null)
        {
            if (Uses(b, x))
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
            // Safe: a comparison node has type bool (not bool?) here because neither side is a column, so the value is never null.
            return new SpoConstantPredicate((bool)Value(b)!);
        }

        var column = (left ?? right)!; // Safe: the checks above ruled out both being null.
        var operand = left is not null ? b.Right : b.Left;
        if (Uses(operand, x))
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var op = Operator(b.NodeType, flip: left is null);

        var schemaColumn = SchemaOf(column);
        NumericComparisons.CheckConversion(left is not null ? b.Left : b.Right, schemaColumn.Name, constantComparison: true);
        if (!CanCompare(dialect, schemaColumn, op))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
        // A text enum's constant stays the enum and is stored as its name. A camel-case name compares by equality only (D-50);
        // a Pascal-case name compares by name, so every operator is allowed (TY-03).
        var textEnum = schemaColumn.EnumFormat.IsText();
        if (schemaColumn.EnumFormat == SpoEnumFormat.TextCamelCase && op is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));

        var raw = Value(operand);
        // x.Reference == entity compares the reference's column with the entity's Id (D-83); an entity is a value for nothing else.
        if (raw is Abstractions.Entities.SPOLiteObject target)
            raw = column.Property?.ReferencedType is not null && op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual
                ? target.SpoKeyObject
                : throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var isEnum = column.Property?.EnumUnderlyingType is not null;
        var integerType = NumericComparisons.IntegerType(schemaColumn, isEnum);
        if (NumericComparisons.Rewrite(schemaColumn.Name, integerType, op, raw) is { } rewritten)
        {
            var predicate = NumericComparisons.Predicate(rewritten);
            // Count returns Int32 in LINQ but its SQL group output is Int64. A whole value that only changes its storage type
            // keeps the original operator, so it remains a valid plan slot. A fractional value can change the shape and must not.
            if (slots is not null && predicate is SpoComparisonPredicate comparison && comparison.Operator == op
                && raw is not null && NumericComparisons.TryMember(schemaColumn.Name, integerType, raw, out _))
                slots.Add(new FindSlot(predicate, schemaColumn, isEnum, raw));
            return predicate;
        }
        var value = ComparisonValue(schemaColumn, isEnum, raw);
        SpoPredicate result = value is null
            ? op switch
            {
                SpoComparisonOperator.Equal => new SpoNullCheckPredicate(schemaColumn.Name, true),
                SpoComparisonOperator.NotEqual => new SpoNullCheckPredicate(schemaColumn.Name, false),
                _ => new SpoConstantPredicate(false), // in C# an ordering comparison with null is false
            }
            : new SpoComparisonPredicate(schemaColumn.Name, op, value);
        slots?.Add(new FindSlot(result, schemaColumn, isEnum, raw));
        return result;
    }

    // The column of x.Prop when the property is protected and searchable, else null (a protected field that is not searchable is refused by Column).
    private (string Name, int Index)? SearchableOf(Expression e, ParameterExpression x)
    {
        if (MemberOf(e, x) is not { } name || name.Contains('.', StringComparison.Ordinal))
            return null;
        var index = info.FindColumn(name);
        return index >= 0 && info.PropertyAt(index).Protection is { Searchable: true } ? (name, index) : null;
    }

    private SpoPredicate SearchComparison(BinaryExpression b, (string Name, int Index) field, Expression operand, ParameterExpression x)
    {
        if (b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual) || Uses(operand, x) || space is not ISearchHasher hasher
            || NumericComparisons.HasNumericConversion(ReferenceEquals(operand, b.Left) ? b.Right : b.Left))
            throw SpoQueryNotSupportedException.ForProtected(field.Name);
        var equal = b.NodeType == ExpressionType.Equal;
        var raw = Value(operand);
        if (raw is null)
            return new SpoNullCheckPredicate(info.Table.Columns[field.Index].Name, equal);
        byte[]? hash;
        try
        {
            hash = hasher.Hash(info, field.Name, raw);
        }
        catch (ArgumentException)
        {
            // The constant is of another type than the field; the message of the exception is not passed on.
            throw SpoQueryNotSupportedException.ForProtected(field.Name);
        }
        // No search key: no row has a hash, so nothing is equal and everything is different.
        if (hash is null)
            return new SpoConstantPredicate(!equal);
        var column = info.Protected.First(c => c.Column == field.Index).HashColumn
            ?? throw SpoQueryNotSupportedException.ForProtected(field.Name);
        return new SpoComparisonPredicate(column, equal ? SpoComparisonOperator.Equal : SpoComparisonOperator.NotEqual, hash);
    }

    /// <summary>
    /// <c>x == entity</c>, <c>entity == x</c>, <c>x != entity</c> and their null forms (card P1.F5c.11, D-179 (3)): the element itself, compared
    /// with an entity or null, is the key column compared with the entity's key. The element is a row and never null, so <c>x == null</c> is false
    /// and <c>x != null</c> true. Null for any other shape, so the normal path handles it.
    /// </summary>
    private SpoPredicate? ElementEntity(BinaryExpression b, ParameterExpression x)
    {
        var leftElement = Unwrap(b.Left) == x;
        var rightElement = Unwrap(b.Right) == x;
        if (!leftElement && !rightElement)
            return null;
        // The element has no order: only equality and inequality compare it with an entity.
        if (b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var other = leftElement ? b.Right : b.Left;
        if (Uses(other, x))
            return null; // the element against a row-dependent side: not a value comparison, the normal path refuses it
        var raw = Value(other);
        var op = Operator(b.NodeType, flip: false);

        // Id is the one key (D-110); a composite key has no single-column element comparison.
        if (info.KeyColumns.Count != 1)
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var keyColumn = new ColumnRef(info.KeyColumns[0], info.PropertyAt(info.KeyColumns[0]));
        var schemaColumn = SchemaOf(keyColumn);
        if (!CanCompare(dialect, schemaColumn, op))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));

        // The element is a row, never null: x == null is false, x != null true.
        if (raw is null)
            return op == SpoComparisonOperator.NotEqual ? AllTypes : NoRows;

        if (raw is not Abstractions.Entities.SPOLiteObject target)
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());

        // Only the element's class or a class of its hierarchy compares by key; another class would compare unrelated keys.
        if (!SameElementOrHierarchy(x.Type, target.GetType()))
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());

        var key = target.SpoKeyObject;
        var value = ComparisonValue(schemaColumn, isEnum: false, key);
        SpoPredicate result = value is null
            ? op switch
            {
                SpoComparisonOperator.Equal => new SpoNullCheckPredicate(schemaColumn.Name, true),
                SpoComparisonOperator.NotEqual => new SpoNullCheckPredicate(schemaColumn.Name, false),
                _ => new SpoConstantPredicate(false),
            }
            : new SpoComparisonPredicate(schemaColumn.Name, op, value);
        slots?.Add(new FindSlot(result, schemaColumn, false, key));
        return result;
    }

    /// <summary>Whether <paramref name="entity"/> is the element's class or a class of its hierarchy (a derived or base class).</summary>
    private static bool SameElementOrHierarchy(Type element, Type entity) =>
        element.IsAssignableFrom(entity) || entity.IsAssignableFrom(element);

    /// <summary>Whether <paramref name="type"/> (or the type under a nullable) is a complex value type, <c>[SpoValueType]</c>.</summary>
    internal static bool IsValueType(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type).IsDefined(typeof(Abstractions.Metadata.SpoValueTypeAttribute), inherit: false);

    /// <summary>The value type property that <paramref name="e"/> reads whole (<c>x.ShipTo</c>), or null.</summary>
    private (string Name, Abstractions.Metadata.ValueTypeMetadata Type, int[] Columns)? ValueTypeOf(Expression e, ParameterExpression x)
    {
        if (MemberOf(e, x) is not { } name || name.Contains('.', StringComparison.Ordinal) || info.FindColumn(name) >= 0)
            return null;
        var property = info.Metadata.Properties.FirstOrDefault(p => p.ValueType is not null && p.ClrName == name);
        return property?.ValueType is { } type && info.ValueTypeColumns(name) is { } columns ? (name, type, columns) : null;
    }

    private SpoPredicate ValueComparison(BinaryExpression b, ParameterExpression x, (string Name, Abstractions.Metadata.ValueTypeMetadata Type, int[] Columns) owner,
        Expression other)
    {
        // The value is compared as all its members at once, so only equality and inequality have a meaning; a cached FindObject plan
        // extracts one constant per column and has no form for a whole value.
        if (b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual) || slots is not null)
            throw SpoQueryNotSupportedException.ForValueType(owner.Name);
        if (Uses(other, x))
            throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
        var match = ValueMatch(owner, Value(other));
        return b.NodeType == ExpressionType.Equal ? match : new SpoNotPredicate(match);
    }

    // All member columns equal the member values of the value; a null value means all member columns are null (the rule of the column group).
    private SpoPredicate ValueMatch((string Name, Abstractions.Metadata.ValueTypeMetadata Type, int[] Columns) owner, object? value)
    {
        var parts = value is null ? null : (owner.Type.Split ?? throw SpoQueryNotSupportedException.ForValueType(owner.Name))(value);
        SpoPredicate? all = null;
        for (var i = 0; i < owner.Columns.Length; i++)
        {
            var schemaColumn = info.Table.Columns[owner.Columns[i]];
            if (!CanCompare(dialect, schemaColumn, SpoComparisonOperator.Equal))
                throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
            var isEnum = info.PropertyAt(owner.Columns[i]).EnumUnderlyingType is not null;
            var part = parts is null ? null : ComparisonValue(schemaColumn, isEnum, parts[i]);
            SpoPredicate leaf = part is null
                ? new SpoNullCheckPredicate(schemaColumn.Name, true)
                : new SpoComparisonPredicate(schemaColumn.Name, SpoComparisonOperator.Equal, part);
            all = all is null ? leaf : new SpoAndPredicate(all, leaf);
        }
        return all ?? throw SpoQueryNotSupportedException.ForValueType(owner.Name);
    }

    /// <summary>
    /// The value a comparison sends for a column: coerced to the stored type and checked (instant in UTC and exact in microseconds,
    /// declared decimal size). Runs on every execution, also for a cached plan (P1.F5.1b).
    /// </summary>
    internal static object? ComparisonValue(SchemaColumn schemaColumn, bool isEnum, object? raw) =>
        CheckedColumnValue(schemaColumn, isEnum,
            schemaColumn.StorageType == SpoStorageType.DateTime && !IsUnknownTime(schemaColumn, raw) ? FilterValues.Time(schemaColumn.Name, raw) : raw);

    // The default value stands for the unknown time of a row another application wrote; it is no moment to convert.
    private static bool IsUnknownTime(SchemaColumn schemaColumn, object? raw) => schemaColumn.IsLegacyAuditTime && raw is DateTime { Ticks: 0 };

    // A write checks the same size and precision without converting the kind of a DateTime.
    internal static object? CheckedColumnValue(SchemaColumn schemaColumn, bool isEnum, object? raw)
    {
        var integerType = NumericComparisons.IntegerType(schemaColumn, isEnum);
        if (raw is not null && NumericComparisons.NeedsRewrite(integerType, raw))
        {
            if (!NumericComparisons.TryMember(schemaColumn.Name, integerType, raw, out var exact))
                throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
            raw = exact;
        }
        var value = schemaColumn.EnumFormat.IsText() ? raw : Coerce(schemaColumn.StorageType, raw, isEnum);
        if (schemaColumn.StorageType == SpoStorageType.DateTimeOffset)
            value = InstantConstant(schemaColumn.Name, value);
        if (schemaColumn.StorageType == SpoStorageType.DateTime && schemaColumn.DateTimeFormat == SpoDateTimeFormat.TextUtc)
            MicrosecondConstant(schemaColumn.Name, value);
        if (schemaColumn.StorageType == SpoStorageType.Decimal)
            DeclaredSizeConstant(schemaColumn, value);
        return value;
    }

    /// <summary>
    /// <c>list.Contains(x.Field)</c> over a local list, array or set (card P1.F5e.10): one parameterized <c>IN (...)</c>. An empty list is false, never
    /// <c>IN ()</c>; a null in the list also matches a null field, as in C#; a searchable protected field compares the keyed hash of each value.
    /// </summary>
    /// <remarks>
    /// A list too long for one parameter per value goes as one parameter (an array, or JSON text, card P1.F5e.10b); where the provider cannot
    /// carry its type that way exactly, the statement is refused when it is rendered, before anything is sent. A statement with a list is never
    /// put in the plan cache, because the shape scan does not know the node.
    /// </remarks>
    private SpoPredicate Membership(MethodCallExpression call, ParameterExpression x)
    {
        var (set, item) = call switch
        {
            { Object: { } instance, Arguments.Count: 1 } => (instance, call.Arguments[0]),
            { Object: null, Arguments.Count: 2 } => (Unspan(call.Arguments[0]), call.Arguments[1]),
            // MemoryExtensions.Contains(span, value, comparer = null) for an element type that is not IEquatable, e.g. int?[]: the default comparer.
            { Object: null, Arguments.Count: 3 } when call.Arguments[2] is ConstantExpression { Value: null } => (Unspan(call.Arguments[0]), call.Arguments[1]),
            _ => throw SpoQueryNotSupportedException.ForOperator(call.Method.Name),
        };
        if (Uses(set, x))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var searchable = SearchableOf(item, x);
        var column = searchable is null ? Column(item, x) : null;
        if (searchable is null && column is null)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        // Text is a sequence of characters in .NET; a field is never a character of a text here.
        if (Value(set) is not System.Collections.IEnumerable values || values is string)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);

        var schemaColumn = searchable is { } field ? info.Table.Columns[field.Index] : SchemaOf(column!);
        if (searchable is { } protectedField && NumericComparisons.HasNumericConversion(item))
            throw SpoQueryNotSupportedException.ForProtected(protectedField.Name);
        NumericComparisons.CheckConversion(item, schemaColumn.Name, constantComparison: true);
        // Bytes are compared one value at a time (==); a list of them stays refused, as before (no array of binary keys on any provider).
        if (searchable is null && (schemaColumn.StorageType == SpoStorageType.Binary || !CanCompare(dialect, schemaColumn, SpoComparisonOperator.Equal)))
            throw SpoQueryNotSupportedException.ForColumn(schemaColumn.Name, TypeName(schemaColumn));
        var hasher = searchable is null ? null : space as ISearchHasher ?? throw SpoQueryNotSupportedException.ForProtected(searchable.Value.Name);
        var keyColumn = searchable is { } named
            ? info.Protected.First(c => c.Column == named.Index).HashColumn ?? throw SpoQueryNotSupportedException.ForProtected(named.Name)
            : schemaColumn.Name;
        var isEnum = column?.Property?.EnumUnderlyingType is not null;
        var integerType = NumericComparisons.IntegerType(schemaColumn, isEnum);
        var dropped = false;

        var keys = new List<IReadOnlyList<object>>();
        var seen = new HashSet<object>();
        var hasNull = false;
        foreach (var raw in values)
        {
            if (raw is null)
            {
                hasNull = true;
                continue;
            }
            // customers.Contains(x.Customer) compares the reference's column with the entity's Id (D-83), as the equality does.
            var element = raw is Abstractions.Entities.SPOLiteObject target
                ? column?.Property?.ReferencedType is not null ? target.SpoKeyObject : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name)
                : raw;
            if (element is null)
            {
                hasNull = true;
                continue;
            }
            if (hasher is not null)
            {
                var normalized = FilterValues.Time(schemaColumn.Name, element)!;
                if (!seen.Add(normalized))
                    continue;
                byte[]? hash;
                try
                {
                    hash = hasher.Hash(info, searchable!.Value.Name, normalized);
                }
                catch (ArgumentException)
                {
                    // The value is of another type than the field; the message of the exception is not passed on.
                    throw SpoQueryNotSupportedException.ForProtected(searchable!.Value.Name);
                }
                // No search key yet: no row has a hash, so the value matches nothing.
                if (hash is not null)
                    keys.Add([hash]);
                continue;
            }
            if (!NumericComparisons.TryMember(schemaColumn.Name, integerType, element, out var exact))
            {
                dropped = true;
                continue;
            }
            // A DateTime's CLR equality compares its ticks even when the kind differs. Deduplicate the checked storage values.
            var value = ComparisonValue(schemaColumn, isEnum, exact);
            if (value is null)
                hasNull = true;
            else if (seen.Add(value))
                keys.Add([value]);
        }

        // IN on a null column is unknown in SQL; the explicit check keeps the result two-valued, also under NOT (D-46).
        var matches = keys.Count == 0 ? null
            : schemaColumn.IsNullable ? new SpoAndPredicate(new SpoNullCheckPredicate(schemaColumn.Name, false), new SpoKeyInPredicate([keyColumn], keys))
            : (SpoPredicate)new SpoKeyInPredicate([keyColumn], keys);
        SpoPredicate? nulls = hasNull && schemaColumn.IsNullable ? new SpoNullCheckPredicate(schemaColumn.Name, true) : null;
        return matches is not null && nulls is not null ? new SpoOrPredicate(matches, nulls) : matches ?? nulls
            ?? (dropped ? NumericComparisons.Predicate(NumericComparisons.Constant(schemaColumn.Name, false)) : new SpoConstantPredicate(false));
    }

    // C# 14 binds array.Contains(v) to MemoryExtensions.Contains(ReadOnlySpan<T>, T) through an implicit conversion; the span
    // cannot be boxed, so the array behind it is read instead.
    internal static Expression Unspan(Expression e)
    {
        while (true)
        {
            switch (e)
            {
                case MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } conversion when IsSpan(conversion.Type):
                    e = conversion.Arguments[0];
                    continue;
                case UnaryExpression { NodeType: ExpressionType.Convert } convert when IsSpan(convert.Type):
                    e = convert.Operand;
                    continue;
                default:
                    return e;
            }
        }
    }

    private static bool IsSpan(Type type) =>
        type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || type.GetGenericTypeDefinition() == typeof(Span<>));

    private SpoPredicate StringMatch(MethodCallExpression call, ParameterExpression x)
    {
        var kind = call.Method.Name switch
        {
            nameof(string.StartsWith) => SpoStringMatchKind.StartsWith,
            nameof(string.EndsWith) => SpoStringMatchKind.EndsWith,
            nameof(string.Contains) => SpoStringMatchKind.Contains,
            _ => throw SpoQueryNotSupportedException.ForOperator(call.Method.Name),
        };
        var parameters = call.Method.GetParameters();
        // Only the ordinal forms: the one-argument StartsWith/EndsWith are culture-sensitive in .NET, which SQL cannot match (D-45).
        var supported = call.Object is not null && parameters.Length >= 1 && parameters[0].ParameterType == typeof(string)
            && (parameters.Length == 1 || (parameters.Length == 2 && parameters[1].ParameterType == typeof(StringComparison)
                && Value(call.Arguments[1]) is StringComparison.Ordinal));
        var column = supported ? Column(call.Object!, x) : null;
        if (column is null || Uses(call.Arguments[0], x))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var schemaColumn = SchemaOf(column);
        if (schemaColumn.StorageType != SpoStorageType.String)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var text = Value(call.Arguments[0]) as string ?? throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var match = new SpoStringMatchPredicate(schemaColumn.Name, kind, text);
        slots?.Add(new FindSlot(match, schemaColumn, false, text));
        return match;
    }

    private sealed record ColumnRef(int Index, Abstractions.Metadata.PropertyMetadata? Property, SchemaColumn? Output = null);

    private SchemaColumn SchemaOf(ColumnRef column) => column.Output ?? info.Table.Columns[column.Index];

    /// <summary>The column behind <c>x.Prop</c> (also through conversions and <c>.Value</c> of a nullable); null if it is not one.</summary>
    private ColumnRef? Column(Expression e, ParameterExpression x) => resolver is null ? EntityColumn(e, x) : resolver(e, x);

    private ColumnRef? EntityColumn(Expression e, ParameterExpression x)
    {
        if (MemberOf(e, x) is not { } member)
        {
            // x.Reference.Name: a field of the target, read through a LEFT JOIN of the query (card P1.F18.2). A predicate translated
            // for a cached plan has no query to join, so it keeps refusing; the error names the member only (D-83).
            if (TargetMemberOf(e, x) is { } targetMember && slots is not null && !pathsJoined)
                throw SpoQueryNotSupportedException.ForOperator(targetMember);
            return PathColumn(e, x);
        }
        var index = info.FindColumn(member);
        if (index < 0 && info.ValueTypeColumns(member) is not null)
            throw SpoQueryNotSupportedException.ForValueType(member);
        if (index >= 0 && info.IsProtectedColumn(index))
            throw SpoQueryNotSupportedException.ForProtected(member);
        if (index < 0 && info.Alias(member) is not null)
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.AliasNotSupportedHere,
                CoreMessages.QueryAliasNotSupportedHere(member, "OrderBy, Select, GroupBy, an aggregate or a comparison"));
        return index >= 0 ? new ColumnRef(index, info.PropertyAt(index)) : throw SpoQueryNotSupportedException.ForOperator(member);
    }

    /// <summary>
    /// The column behind <c>x.A.B.Member</c> (card P1.F18.2): a field read through up to <see cref="ReferencePaths.MaxDepth"/> references, from the
    /// LEFT JOIN of each reference on the path, added once per path. The column is named <c>A.B.Member</c> and is always nullable.
    /// </summary>
    /// <remarks>Null when <paramref name="e"/> is no such path. A deeper path, a member that is not a reference, a target without
    /// metadata or a target in a class hierarchy is SPO1013 naming the member only.</remarks>
    private ColumnRef? PathColumn(Expression e, ParameterExpression x)
    {
        if (!ReferencePaths.TrySplit(e, x, out var names, out var member))
            return null;
        var (column, property) = ReferencePaths.Resolve(info, names, member, findEntity, references);
        return new ColumnRef(-1, property, column);
    }

    /// <summary>The name of the member behind <c>x.Prop</c> (through conversions and <c>.Value</c> of a nullable), or null if <paramref name="e"/> is not one.</summary>
    internal static string? MemberOf(Expression e, ParameterExpression x)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
            e = u.Operand;
        if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
            e = inner;
        // x.Reference.Id is the reference's own column: it stores the target's Id, so nothing is joined (D-83).
        if (e is MemberExpression { Member.Name: "Id", Expression: MemberExpression { Expression: { } referenceOwner, Member: var reference } target }
            && OwnerOf(referenceOwner, reference.Name, x) == x && typeof(Abstractions.Entities.SPOLiteObject).IsAssignableFrom(target.Type))
            return reference.Name;
        if (ValuePathOf(e, x) is { } path)
            return path;
        return e is MemberExpression { Expression: { } owner, Member: var member } && OwnerOf(owner, member.Name, x) == x ? member.Name : null;
    }

    /// <summary>
    /// The name of a member of a complex value type read as <c>x.Owner.Member</c> (or <c>x.Owner.Value.Member</c> of a nullable one), as the
    /// column property is named: <c>Owner.Member</c> (card P1.F2b.12); null for anything else.
    /// </summary>
    internal static string? ValuePathOf(Expression e, ParameterExpression x)
    {
        if (e is not MemberExpression { Expression: { } holder, Member: var leaf })
            return null;
        if (holder is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
            holder = inner;
        return holder is MemberExpression { Expression: { } owner, Member: var property } && IsValueType(holder.Type) && OwnerOf(owner, property.Name, x) == x
            ? property.Name + "." + leaf.Name
            : null;
    }

    /// <summary>The name of a member read through a reference of <paramref name="x"/> (<c>x.Reference.Member</c>, other than <c>Id</c>), or null.</summary>
    internal static string? TargetMemberOf(Expression e, ParameterExpression x)
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
            e = u.Operand;
        if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
            e = inner;
        return e is MemberExpression { Member: var member, Expression: MemberExpression { Expression: { } owner, Member: var reference } target }
            && OwnerOf(owner, reference.Name, x) == x && typeof(Abstractions.Entities.SPOLiteObject).IsAssignableFrom(target.Type)
                ? member.Name
                : null;
    }

    private static object? Coerce(SpoStorageType storage, object? value, bool isEnum)
    {
        if (value is null)
            return null;
        return storage switch
        {
            SpoStorageType.Int32 => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture),
            SpoStorageType.Int64 => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
            SpoStorageType.Double => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
            SpoStorageType.Decimal => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture),
            _ => isEnum ? throw SpoQueryNotSupportedException.ForOperator("enum comparison") : value,
        };
    }

    private bool IsComparable(SchemaColumn column) =>
        dialect?.IsComparable(column) ?? DefaultIsComparable(column);

    // Whether a comparison with this operator can be rendered: bytes compare exactly on every provider, so == and != (and null) are allowed on byte[],
    // while order, ranges and Contains stay refused (D-153, card P1.F10.14); every other column follows IsComparable.
    /// <summary>
    /// The operator of a comparison of two columns (card P1.F18.1), after the checks that keep SQL equal to memory: both store values in
    /// the same form (type, Guid, time, enum and decimal format, scale; no collation, whose order and equality are not ordinal), both
    /// compare exactly on the provider, and an order needs a type with an order in SQL and in C# (no text, bool, Guid, bytes or enum
    /// stored as text). Anything else is SPO1013.
    /// </summary>
    internal static SpoComparisonOperator ColumnOperator(ISqlDialect? dialect, SchemaColumn left, SchemaColumn right, SpoComparisonOperator op)
    {
        if (!CanCompare(dialect, left, op) || !CanCompare(dialect, right, op))
            throw SpoQueryNotSupportedException.ForOperator("column comparison");
        return CheckColumnPair(left, right, op);
    }

    /// <summary>The provider-neutral part of <see cref="ColumnOperator"/>: the same stored form, and an order only where SQL and C# have one.</summary>
    internal static SpoComparisonOperator CheckColumnPair(SchemaColumn left, SchemaColumn right, SpoComparisonOperator op)
    {
        var same = left.StorageType == right.StorageType && left.GuidFormat == right.GuidFormat && left.DateTimeFormat == right.DateTimeFormat
            && left.DateTimeOffsetFormat == right.DateTimeOffsetFormat && left.EnumFormat == right.EnumFormat
            && left.IsScaledInteger == right.IsScaledInteger && left.Scale == right.Scale && left.Collation is null && right.Collation is null;
        if (!same)
            throw SpoQueryNotSupportedException.ForOperator("column comparison");
        var ordered = op is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual);
        if (ordered && (left.StorageType is SpoStorageType.String or SpoStorageType.Boolean or SpoStorageType.Guid or SpoStorageType.Binary
            || left.EnumFormat.IsText()))
            throw SpoQueryNotSupportedException.ForOperator("column comparison");
        return op;
    }

    internal static bool CanCompare(ISqlDialect? dialect, SchemaColumn column, SpoComparisonOperator op) =>
        column.StorageType == SpoStorageType.Binary
            ? op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual
            : dialect?.IsComparable(column) ?? DefaultIsComparable(column);

    // byte[] is not order-normalized in SQL (only equality is allowed on it, see CanCompare), nor is decimal text (D-46); a scaled integer is (D-67); DateTimeOffset only with TextUtc, whose text order is
    // instant order (D-50). With TextRoundTrip it stays rejected (D-46).
    internal static bool DefaultIsComparable(SchemaColumn column) => column.StorageType switch
    {
        SpoStorageType.Decimal => column.IsScaledInteger,
        SpoStorageType.Binary => false,
        SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat == SpoDateTimeOffsetFormat.TextUtc,
        _ => true,
    };

    // UTC text compares only what it stores: a constant with sub-microsecond ticks cannot be compared exactly, so the query fails (D-52).
    private static void MicrosecondConstant(string column, object? value)
    {
        if (value is DateTime moment && moment.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoQueryNotSupportedException.ForValue(column);
    }

    // A constant that does not fit the declared size cannot be compared exactly in a stored form that has the declared scale, so the query fails (D-67).
    internal static void DeclaredSizeConstant(SchemaColumn column, object? value)
    {
        if (value is decimal number && column is { Precision: { } precision, Scale: { } scale } && !DecimalStorage.Fits(number, precision, scale))
            throw SpoQueryNotSupportedException.ForDecimalSize(column.Name);
    }

    // A constant compares by instant, so it is converted to UTC. It must be exact in the stored microseconds, or the query fails (D-50).
    private static object? InstantConstant(string column, object? value)
    {
        if (value is not DateTimeOffset instant)
            return value;
        if (instant.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoQueryNotSupportedException.ForValue(column);
        return instant.ToUniversalTime();
    }

    internal static SpoComparisonOperator Operator(ExpressionType type, bool flip) => (type, flip) switch
    {
        (ExpressionType.Equal, _) => SpoComparisonOperator.Equal,
        (ExpressionType.NotEqual, _) => SpoComparisonOperator.NotEqual,
        (ExpressionType.LessThan, false) or (ExpressionType.GreaterThan, true) => SpoComparisonOperator.LessThan,
        (ExpressionType.LessThanOrEqual, false) or (ExpressionType.GreaterThanOrEqual, true) => SpoComparisonOperator.LessThanOrEqual,
        (ExpressionType.GreaterThan, false) or (ExpressionType.LessThan, true) => SpoComparisonOperator.GreaterThan,
        _ => SpoComparisonOperator.GreaterThanOrEqual,
    };

    internal static string TypeName(SchemaColumn column) => column.EnumFormat.IsText() ? "enum" : column.StorageType switch
    {
        SpoStorageType.Decimal => "decimal",
        SpoStorageType.DateTimeOffset => "DateTimeOffset",
        _ => "byte[]",
    };

    internal static bool Uses(Expression e, ParameterExpression x)
    {
        var finder = new ParameterFinder(x);
        finder.Visit(e);
        return finder.Found;
    }

    /// <summary>Evaluates a part of the query that does not touch the entity: a constant or a captured variable.</summary>
    internal static object? Evaluate(Expression e)
    {
        if (e is ConstantExpression constant)
            return constant.Value;
        // A captured variable is a field or property of a closure object: read it directly, with no lambda compiled per query (S-35).
        if (e is MemberExpression { Member: System.Reflection.FieldInfo or System.Reflection.PropertyInfo } member)
            return ReadMember(member);
        // A closed expression can call application code to supply a bound parameter.
        // Keep desktop evaluation for arbitrary CLR expressions and use the interpreter where IL emission is unavailable.
        var value = Expression.Lambda<Func<object?>>(Expression.Convert(e, typeof(object)));
        return value.Compile(preferInterpretation: !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)();
    }

    // Matches the compiled read: a null instance throws NullReferenceException, and a getter's exception is rethrown as is.
    private static object? ReadMember(MemberExpression member)
    {
        var owner = member.Expression is null ? null : Evaluate(member.Expression);
        if (member.Expression is not null && owner is null)
            throw new NullReferenceException();
        try
        {
            return member.Member is System.Reflection.FieldInfo field ? field.GetValue(owner) : ((System.Reflection.PropertyInfo)member.Member).GetValue(owner);
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private sealed class ParameterFinder(ParameterExpression x) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= node == x;
            return node;
        }
    }
}
