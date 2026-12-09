using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>A query as the encoder reads it: the wire form, and the shape of a member-path projection.</summary>
internal sealed record RemoteQueryPlan(SpoRemoteQuery Query, RemoteProjection? Projection, Type EntityType, bool Keyset);

/// <summary>One value a projection reads: the member path sent as <see cref="SpoRemoteQuery.Select"/> and the property whose type the value has.</summary>
internal sealed record RemoteProjectionColumn(IReadOnlyList<int> Path, PropertyMetadata? Property,
    SpoValueExpression? Expression = null, SpoWireType? ComputedType = null);

/// <summary>
/// The result shape of a <c>Select</c>, built from the caller's own expression: each column read becomes one slot of the value array.
/// </summary>
/// <remarks>
/// <see cref="Build"/> takes one boxed value per <see cref="Columns"/> entry, each as the CLR type of its property (an enum as the enum, a missing
/// reference of a path as null), and returns the projected object. Nothing but member reads, constructor arguments and initializers is accepted, so
/// no part of the caller's expression is evaluated on the client.
/// </remarks>
internal sealed class RemoteProjection(IReadOnlyList<RemoteProjectionColumn> columns, Func<object?[], object?> build)
{
    public IReadOnlyList<RemoteProjectionColumn> Columns { get; } = columns;

    public object? Build(object?[] values) => build(values);
}

/// <summary>
/// Turns the LINQ expression of a remote ObjectSpace query into the wire record <see cref="SpoRemoteQuery"/> (card P1.F26.3, D-164), on the client
/// and before anything is sent.
/// </summary>
/// <remarks>
/// <para>The walk is a closed list: every call of the chain is consumed by one arm, and a call without an arm fails, so no part of a query is ever
/// dropped silently. It copies the shape and order rules of the local translator (<c>Where</c> before <c>Skip</c> and <c>Take</c>, <c>Select</c> last)
/// and none of its storage rules: a client has no dialect, so what depends on the database (decimal and time formats, collations) is checked by the
/// server, which answers SPO1013 over the wire.</para>
/// <para>Refused with SPO1216, because a remote client never runs it: <c>Join</c>, <c>LeftJoin</c>, <c>RightJoin</c>, <c>GroupJoin</c>, <c>GroupBy</c>, <c>SelectMany</c>,
/// <c>Distinct</c>, a sort with a comparer, <c>WithoutHooks</c>, <c>IgnoreFilter</c>, the totals form of <c>ToPage</c>, bulk statements, SQL text, and a
/// filter that reads a context value (the server fills those from the caller's identity, never the client). Everything else outside the supported
/// set is SPO1013, as the local translator reports it.</para>
/// <para>Captured values are read once, when the filter is built.</para>
/// </remarks>
internal static class RemoteQueryEncoder
{
    private const int MaxReferenceHops = ReferencePaths.MaxDepth;

    /// <summary>Encodes a query.</summary>
    /// <param name="expression">The expression of the query, as the queryable recorded it.</param>
    /// <param name="findEntity">Finds the class info of a CLR type in the client model.</param>
    public static RemoteQueryPlan Encode(Expression expression, Func<Type, EntityInfo?> findEntity) =>
        new Walk(expression, findEntity).Run();

    /// <summary>Encodes a <c>ToPageAfter</c> query: the same walk, then the cursor and the page size.</summary>
    /// <param name="expression">The expression of the query, without <c>Skip</c> or <c>Take</c>.</param>
    /// <param name="cursor">The cursor of the previous page, null for the first.</param>
    /// <param name="size">The page size.</param>
    /// <param name="findEntity">Finds the class info of a CLR type in the client model.</param>
    public static RemoteQueryPlan EncodePageAfter(Expression expression, string? cursor, int size, Func<Type, EntityInfo?> findEntity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var plan = new Walk(expression, findEntity).Run();
        var query = plan.Query;
        if (query.Terminal != SpoRemoteTerminal.List || plan.Projection is not null || query.Skip is not null || query.Take is not null
            || query.Sort?.Any(static sort => sort.Functions is not null || sort.Expression is not null) == true)
            throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
        // A text no server issues is the invalid cursor here, as a local ObjectSpace refuses it before any SQL; it is never sent (card P1.F26.24).
        if (cursor is not null && !SpoWireProtocol.IsCursorText(cursor))
            throw SpoCursorException.Invalid();
        return plan with { Query = query with { After = cursor, Take = size, Keyset = true }, Keyset = true };
    }

    /// <summary>Whether a filter reads a context value anywhere in its tree, inside collection conditions too.</summary>
    internal static bool ReadsContext(SpoFilter filter) => ReadsContext(filter.Root);

    private static bool ReadsContext(SpoFilterNode node) => node switch
    {
        SpoFilterAnd and => ReadsContext(and.Left) || ReadsContext(and.Right),
        SpoFilterOr or => ReadsContext(or.Left) || ReadsContext(or.Right),
        SpoFilterNot not => ReadsContext(not.Operand),
        SpoFilterComparison c => c.Value is SpoFilterContextValue,
        SpoFilterStringMatch m => m.Text is SpoFilterContextValue,
        SpoFilterIn i => i.Set is SpoFilterContextValue,
        SpoFilterCollection { Inner: { } inner } => ReadsContext(inner),
        SpoFilterSubtype { Inner: { } condition } => ReadsContext(condition),
        SpoFilterSubtype => false,
        SpoFilterContextNullCheck or SpoFilterContextContains => true,
        SpoFilterConstant or SpoFilterColumnComparison or SpoFilterScalarComparison or SpoFilterNullCheck or SpoFilterCollection or SpoFilterAlias => false,
        // A node kind this encoder does not know is never sent.
        _ => true,
    };

    private static readonly MethodInfo BuildValueMethod = new Func<Func<object?[], object>, bool, object?[], object?>(BuildValue).Method;

    // An object[] of the parts: the element type is object, whose array type every application has, so nothing is made at run time.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The array element type is object; object[] always exists in native code.")]
    private static NewArrayExpression ObjectArray(List<Expression> parts) => Expression.NewArrayInit(typeof(object), parts);

    /// <summary>The value of a complex value type from its member values; null for a nullable value type whose members are all null.</summary>
    private static object? BuildValue(Func<object?[], object> create, bool nullable, object?[] parts) =>
        nullable && Array.TrueForAll(parts, static part => part is null) ? null : create(parts);

    private static SpoObjectSpaceException Refused(string member) =>
        new(SpoObjectSpaceException.RemoteRefused, CoreMessages.RemoteMemberRefused(member));

    private sealed class Walk(Expression expression, Func<Type, EntityInfo?> findEntity)
    {
        private EntityInfo info = null!; // Safe: set from the root before the first call is applied.
        private Type rootType = null!;
        private SpoFilter? filter;
        private readonly List<SpoRemoteSort> sorts = [];
        private readonly List<List<string>> includes = [];
        private EntityInfo? includeOwner;
        private List<string>? lastInclude;
        private long skip;
        private int? take;
        private bool paged;
        private RemoteProjection? projection;
        private bool includeDeleted;
        private bool onlyDeleted;
        private bool readOnly;
        private SpoRemoteTerminal terminal;
        private bool terminated;
        private IReadOnlyList<int>? terminalPath;

        public RemoteQueryPlan Run()
        {
            var calls = new List<MethodCallExpression>();
            var e = expression;
            while (e is MethodCallExpression { Arguments.Count: > 0 } call)
            {
                calls.Add(call);
                e = call.Arguments[0];
            }
            if (e is not ConstantExpression { Value: ISpoQueryRoot root })
                throw SpoQueryNotSupportedException.ForOperator("Query");
            // Query(parent, collection) restricts by a column predicate, which a filter cannot carry; card P1.F26.4 loads such a collection by key.
            if (root.Restriction is not null)
                throw SpoQueryNotSupportedException.ForOperator("Query");
            rootType = root.EntityType;
            info = findEntity(rootType) ?? throw SpoQueryNotSupportedException.ForOperator("Query");
            for (var i = calls.Count - 1; i >= 0; i--)
                Apply(calls[i]);

            // The parsed document rents its buffers from the pool; the clone owns its own memory, so the document goes back (card P1.F26.37).
            using var filterDocument = filter is null ? null : JsonDocument.Parse(filter.ToJson());
            var selected = terminal is SpoRemoteTerminal.Count or SpoRemoteTerminal.LongCount or SpoRemoteTerminal.Any ? null : projection?.Columns;
            var query = new SpoRemoteQuery
            {
                Entity = info.Metadata.Id.Value,
                Filter = filterDocument?.RootElement.Clone(),
                Sort = sorts.Count == 0 ? null : sorts,
                Skip = skip == 0 ? null : (int)skip,
                Take = take,
                Include = includes.Count == 0 ? null : IncludePaths(),
                // A projection before Count, LongCount or Any changes no count, as locally; a scalar travels without it (card P1.F26.24).
                Select = selected?.Select(static c => c.Path).ToList(),
                SelectExpressions = selected?.Any(static c => c.Expression is not null) == true
                    ? selected.Select(static c => c.Expression is { } e ? (JsonElement?)FilterJsonWriter.WriteComputed(e) : null).ToList()
                    : null,
                IncludeDeleted = includeDeleted && !onlyDeleted,
                OnlyDeleted = onlyDeleted,
                ReadOnly = readOnly,
                Terminal = terminal,
                TerminalPath = terminalPath,
            };
            return new RemoteQueryPlan(query, projection, rootType, false);
        }

        // Include(a) and Include(a).ThenInclude(b) are paths; a path that only starts another is implied by it.
        private List<IReadOnlyList<string>> IncludePaths()
        {
            var distinct = new List<List<string>>();
            foreach (var path in includes)
                if (!distinct.Exists(p => p.SequenceEqual(path, StringComparer.Ordinal)))
                    distinct.Add(path);
            return [.. distinct.Where(path => !distinct.Exists(other => other.Count > path.Count && other.Take(path.Count).SequenceEqual(path, StringComparer.Ordinal)))];
        }

        private void Apply(MethodCallExpression call)
        {
            var method = call.Method;
            var name = method.Name;
            if (terminated)
                throw SpoQueryNotSupportedException.ForOperator(name);
            if (method.DeclaringType == typeof(SpoQueryableExtensions))
            {
                ApplyExtension(call, name);
                return;
            }
            if (method.DeclaringType == typeof(Paging))
                throw Refused(name == nameof(Paging.TotalsOf) ? "ToPage" : name);
            if (method.DeclaringType != typeof(Queryable))
                throw SpoQueryNotSupportedException.ForOperator(name);
            ApplyQueryable(call, name);
        }

        private void ApplyExtension(MethodCallExpression call, string name)
        {
            switch (name)
            {
                case nameof(SpoQueryableExtensions.Where) when call.Arguments is [_, ConstantExpression { Value: SpoFilter given }]:
                    if (paged || projection is not null)
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    // Only checked here: a context value is read on the server from the caller's identity, so a filter that names one is refused.
                    AddFilter(given);
                    return;
                case nameof(SpoQueryableExtensions.Include) or nameof(SpoQueryableExtensions.ThenInclude) when call.Arguments.Count == 2:
                    Include(call, name == nameof(SpoQueryableExtensions.ThenInclude));
                    return;
                case nameof(SpoQueryableExtensions.IncludeDeleted) when call.Arguments.Count == 1:
                    NeedSoftDelete(name);
                    includeDeleted = true;
                    return;
                case nameof(SpoQueryableExtensions.OnlyDeleted) when call.Arguments.Count == 1:
                    NeedSoftDelete(name);
                    onlyDeleted = true;
                    return;
                case nameof(SpoQueryableExtensions.ReadOnly) when call.Arguments.Count == 1:
                    readOnly = true;
                    return;
                case nameof(SpoQueryableExtensions.WithoutHooks) or nameof(SpoQueryableExtensions.IgnoreFilter)
                    or nameof(SpoQueryableExtensions.ExecuteUpdate) or nameof(SpoQueryableExtensions.ExecuteDelete) or nameof(SpoQueryableExtensions.ToSqlString):
                    throw Refused(name);
                default:
                    throw SpoQueryNotSupportedException.ForOperator(name);
            }
        }

        private void NeedSoftDelete(string name)
        {
            if (!info.HasSoftDelete)
                throw SpoQueryNotSupportedException.ForOperator(name);
        }

        private void ApplyQueryable(MethodCallExpression call, string name)
        {
            switch (name)
            {
                case nameof(Queryable.Join) or nameof(Queryable.LeftJoin) or nameof(Queryable.RightJoin) or nameof(Queryable.GroupJoin) or nameof(Queryable.GroupBy)
                    or nameof(Queryable.SelectMany) or nameof(Queryable.Distinct):
                    throw Refused(name);
                case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                    when call.Arguments.Count == 3:
                    throw Refused(name); // a comparer is a collation of the database; a remote client never names one
                case nameof(Queryable.Where) when call.Arguments.Count == 2:
                    if (paged || projection is not null)
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    AddFilter(FilterOf(call));
                    return;
                case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) when call.Arguments.Count == 2:
                    NeedUnpaged(name);
                    sorts.Clear();
                    sorts.Add(SortOf(call, name.EndsWith("Descending", StringComparison.Ordinal)));
                    return;
                case nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) when call.Arguments.Count == 2:
                    NeedUnpaged(name);
                    var then = SortOf(call, name.EndsWith("Descending", StringComparison.Ordinal));
                    // A later key on the same operand cannot change the order; the first stays (a repeated column is refused by SQL Server).
                    if (!sorts.Exists(s => s.Path.SequenceEqual(then.Path)
                        && (s.Functions ?? []).SequenceEqual(then.Functions ?? [], StringComparer.Ordinal)
                        && (s.Expression is { } first ? then.Expression is { } second && JsonElement.DeepEquals(first, second) : then.Expression is null)))
                        sorts.Add(then);
                    return;
                case nameof(Queryable.Skip) when call.Arguments.Count == 2 && take is null && projection is null:
                    // Saturates: a total past int.MaxValue skips every row, as LINQ does.
                    skip = Math.Min(skip + Math.Max(0, Count(call.Arguments[1])), int.MaxValue);
                    paged = true;
                    return;
                case nameof(Queryable.Take) when call.Arguments.Count == 2 && projection is null:
                    var wanted = Math.Max(0, Count(call.Arguments[1]));
                    take = take is { } current ? Math.Min(current, wanted) : wanted;
                    paged = true;
                    return;
                case nameof(Queryable.Select) when call.Arguments.Count == 2 && projection is null:
                    projection = ProjectionOf(Lambda(call, 1));
                    return;
                case nameof(Queryable.OfType) or nameof(Queryable.Cast) when call.Arguments.Count == 1:
                    // Only what narrows nothing: the class itself or an ancestor. A narrower class is a later card of the hierarchy work.
                    if (!call.Method.GetGenericArguments()[0].IsAssignableFrom(QueryTranslator.ElementTypeOf(call.Arguments[0])))
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    return;
                case nameof(Queryable.All) or nameof(Queryable.Contains):
                    var scalar = projection is not null ? TerminalOperands.ScalarProjection(call.Arguments[0]) : null;
                    if (paged || (projection is not null && scalar is null))
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    var (body, parameter) = TerminalOperands.Predicate(call, scalar);
                    AddFilter(FilterBuilder.Build(body, parameter, ValueTypeOf));
                    terminal = SpoRemoteTerminal.Any;
                    terminated = true;
                    return;
                case nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault):
                    if (sorts.Count == 0 || call.Arguments.Count != 2)
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    (skip, take) = TerminalOperands.At((int)skip, take, QueryTranslator.Evaluate(call.Arguments[1]), name);
                    terminal = name == nameof(Queryable.ElementAt) ? SpoRemoteTerminal.First : SpoRemoteTerminal.FirstOrDefault;
                    terminated = true;
                    return;
                case nameof(Queryable.Last) or nameof(Queryable.LastOrDefault):
                    if (sorts.Count == 0 || paged)
                        throw SpoQueryNotSupportedException.ForOperator(name);
                    var key = info.PropertyAt(info.KeyColumns[0]).Number;
                    if (!sorts.Any(s => s.Path.Count == 1 && s.Path[0] == key))
                        sorts.Add(new SpoRemoteSort { Path = [key] });
                    for (var i = 0; i < sorts.Count; i++)
                        sorts[i] = sorts[i] with { Descending = !sorts[i].Descending };
                    Terminal(call, name == nameof(Queryable.Last) ? nameof(Queryable.First) : nameof(Queryable.FirstOrDefault));
                    return;
                case nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                    or nameof(Queryable.Count) or nameof(Queryable.LongCount) or nameof(Queryable.Any):
                    Terminal(call, name);
                    return;
                case nameof(Queryable.Sum) or nameof(Queryable.Min) or nameof(Queryable.Max) or nameof(Queryable.Average) when call.Arguments.Count == 2:
                    Aggregate(call, name);
                    return;
                default:
                    throw SpoQueryNotSupportedException.ForOperator(name);
            }
        }

        private void NeedUnpaged(string name)
        {
            if (paged || projection is not null)
                throw SpoQueryNotSupportedException.ForOperator(name);
        }

        private static int Count(Expression e) => (int)QueryTranslator.Evaluate(e)!; // Safe: Skip and Take take an int, so the value is a boxed int.

        private static LambdaExpression Lambda(MethodCallExpression call, int argument) =>
            call.Arguments[argument] is UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } lambda } ? lambda : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);

        // The value-type forms of the local translator travel as conditions on member fields (card P1.F26.23).
        // A member read through a cast stays SPO1013 in a query's lambda, as the local translator refuses it (card P1.F2b.7); x is T alone is
        // its type condition there and a subtype condition here, with the same rows (card P1.F18.25).
        private SpoFilter FilterOf(MethodCallExpression call)
        {
            var built = FilterBuilder.Build(Lambda(call, 1), ValueTypeOf);
            return SubtypeCast(built.Root) is { } member ? throw SpoQueryNotSupportedException.ForOperator(member) : built;
        }

        private static string? SubtypeCast(SpoFilterNode node) => node switch
        {
            SpoFilterAnd a => SubtypeCast(a.Left) ?? SubtypeCast(a.Right),
            SpoFilterOr o => SubtypeCast(o.Left) ?? SubtypeCast(o.Right),
            SpoFilterNot n => SubtypeCast(n.Operand),
            SpoFilterSubtype { Inner: { } condition } subtype => new SpoFilter(subtype.Subtype, condition).Fields.FirstOrDefault() ?? subtype.Subtype.Name,
            _ => null,
        };

        private ValueTypeMetadata? ValueTypeOf(string property) =>
            info.Metadata.Properties.FirstOrDefault(p => p.ValueType is not null && p.ClrName == property)?.ValueType;

        private void AddFilter(SpoFilter next)
        {
            if (ReadsContext(next))
                throw Refused("a context value in a filter");
            DeclaredSizes(next.Root, info);
            HierarchyPaths(next);
            CollectionDepth(next.Root, 0);
            filter = filter is null ? next : filter.And(next);
        }

        // A condition over children nested deeper than the local translator allows is SPO1013 here naming the collection, as locally (card
        // P1.F26.24b), never the server's limit error for the same filter.
        private static void CollectionDepth(SpoFilterNode node, int depth)
        {
            switch (node)
            {
                case SpoFilterAnd and:
                    CollectionDepth(and.Left, depth);
                    CollectionDepth(and.Right, depth);
                    break;
                case SpoFilterOr or:
                    CollectionDepth(or.Left, depth);
                    CollectionDepth(or.Right, depth);
                    break;
                case SpoFilterNot not:
                    CollectionDepth(not.Operand, depth);
                    break;
                case SpoFilterCollection collection:
                    if (depth + 1 > CollectionConditions.MaxDepth)
                        throw SpoQueryNotSupportedException.ForOperator(collection.Collection);
                    if (collection.Inner is { } inner)
                        CollectionDepth(inner, depth + 1);
                    break;
            }
        }

        // A filter path through a reference to a class of a hierarchy is not joined: refused here naming its last member, as the local translator
        // refuses it (card P1.F18.2), never left to the server's refusal of the path (card P1.F26.24b). A path the walk cannot place is the server's.
        private void HierarchyPaths(SpoFilter next)
        {
            foreach (var field in next.Fields)
            {
                var parts = field.Split('.');
                var current = info;
                for (var hop = 0; hop < parts.Length - 1; hop++)
                {
                    var at = current.FindColumn(parts[hop]);
                    if (at < 0 || current.PropertyAt(at).ReferencedType is not { } type || findEntity(type) is not { } target)
                        break;
                    if (target.Levels is not null)
                        throw SpoQueryNotSupportedException.ForOperator(parts[^1]);
                    current = target;
                }
            }
        }

        // A decimal constant that does not fit its field's declared precision and scale is SPO1013 here, before the wire, as the local translator
        // refuses it (D-67, card P1.F26.24): the size is the model's, not the database's, so the client knows it. A field the walk cannot place is
        // left to the server, which reads the filter with the same rule.
        private void DeclaredSizes(SpoFilterNode node, EntityInfo on)
        {
            switch (node)
            {
                case SpoFilterAnd and:
                    DeclaredSizes(and.Left, on);
                    DeclaredSizes(and.Right, on);
                    break;
                case SpoFilterOr or:
                    DeclaredSizes(or.Left, on);
                    DeclaredSizes(or.Right, on);
                    break;
                case SpoFilterNot not:
                    DeclaredSizes(not.Operand, on);
                    break;
                case SpoFilterComparison { Value: SpoFilterLiteral { Value: decimal number } } comparison:
                    if (DeclaredColumn(on, comparison.Field) is { } column)
                        QueryTranslator.DeclaredSizeConstant(column, number);
                    break;
                case SpoFilterIn { Set: SpoFilterLiteralSet set } list:
                    if (DeclaredColumn(on, list.Field) is { } listColumn)
                        foreach (var item in set.Values)
                            QueryTranslator.DeclaredSizeConstant(listColumn, item);
                    break;
                case SpoFilterCollection { Inner: { } inner } collection:
                    if (on.Metadata.Associations.FirstOrDefault(a => a.Name == collection.Collection) is { } association
                        && findEntity(association.TargetClrType) is { } child)
                        DeclaredSizes(inner, child);
                    break;
                case SpoFilterSubtype { Inner: { } condition } subtype:
                    // Card P1.F18.25: the subtype's condition reads the subtype's columns; the class itself the server checks.
                    if (findEntity(subtype.Subtype) is { } target)
                        DeclaredSizes(condition, target);
                    break;
            }
        }

        // The decimal column a filter field names: a field or value-type member of the class, or the last field of a reference path; null otherwise.
        private Abstractions.Schema.SchemaColumn? DeclaredColumn(EntityInfo on, string field)
        {
            var current = on;
            var segments = field.Split('.');
            for (var i = 0; ; i++)
            {
                var rest = string.Join('.', segments[i..]);
                if (current.FindColumn(rest) is var column and >= 0)
                    return current.Table.Columns[column] is { StorageType: Abstractions.Schema.SpoStorageType.Decimal } decimalColumn ? decimalColumn : null;
                if (i == segments.Length - 1
                    || current.Metadata.Properties.FirstOrDefault(p => p.ClrName == segments[i]) is not { ReferencedType: { } type }
                    || findEntity(type) is not { } target)
                    return null;
                current = target;
            }
        }

        private SpoRemoteSort SortOf(MethodCallExpression call, bool descending)
        {
            var lambda = Lambda(call, 1);
            var body = lambda.Body;
            if (FilterBuilder.RegisteredFunction(body, lambda.Parameters[0]) is { } registered)
                return new SpoRemoteSort { Path = [], Descending = descending, Expression = FilterJsonWriter.WriteComputed(registered) };
            if (FilterBuilder.ChildTotal(body, lambda.Parameters[0]) is { } total)
            {
                if (total.Kind == SpoCollectionKind.Count)
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                return new SpoRemoteSort { Path = [], Descending = descending, Expression = FilterJsonWriter.WriteComputed(total) };
            }
            var functions = new List<SpoScalarFunction>();
            while (ScalarFunctions.FromExpression(body) is { } function)
            {
                if (functions.Count == ScalarFunctions.MaxChainLength)
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                functions.Add(function.Function);
                body = function.Operand;
            }
            var column = Resolve(body, lambda.Parameters[0], call.Method.Name, isSort: true);
            if (functions.Count > 0)
            {
                if (column.Path.Length != 1)
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                if (column.Property.IsProtected)
                    throw SpoQueryNotSupportedException.ForProtected(column.Property.ClrName);
                functions.Reverse();
            }
            return new SpoRemoteSort
            {
                Path = column.Path,
                Descending = descending,
                Functions = functions.Count == 0 ? null : functions.Select(static f => f.ToString()).ToArray(),
            };
        }

        // ---- Includes ----

        private void Include(MethodCallExpression call, bool then)
        {
            if (projection is not null || (then && lastInclude is null))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            var lambda = Lambda(call, 1);
            if (lambda.Body is not MemberExpression { Member: PropertyInfo property, Expression: var owner } || owner != lambda.Parameters[0])
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            var ownerInfo = then ? includeOwner! : info; // Safe: set with lastInclude below.
            var association = ownerInfo.Metadata.Associations.FirstOrDefault(a => a.Name == property.Name)
                ?? throw SpoQueryNotSupportedException.ForOperator(property.Name);
            var target = findEntity(association.TargetClrType) ?? throw SpoQueryNotSupportedException.ForOperator(property.Name);
            if (then)
                lastInclude!.Add(association.Name);
            else
            {
                lastInclude = [association.Name];
                includes.Add(lastInclude);
            }
            includeOwner = target;
        }

        // ---- Terminals ----

        private void Terminal(MethodCallExpression call, string name)
        {
            if (call.Arguments.Count == 2)
            {
                // A predicate is a Where; after Skip, Take or Select it would filter after the cut, which the database cannot.
                if (paged || projection is not null)
                    throw SpoQueryNotSupportedException.ForOperator(name);
                AddFilter(FilterOf(call));
            }
            else if (call.Arguments.Count != 1)
            {
                throw SpoQueryNotSupportedException.ForOperator(name);
            }
            terminal = Enum.Parse<SpoRemoteTerminal>(name);
            terminated = true;
        }

        // The selector must be one stored field of the entity read as it is: a conversion would change the type of the result.
        private void Aggregate(MethodCallExpression call, string name)
        {
            if (projection is not null)
                throw SpoQueryNotSupportedException.ForOperator(name);
            var lambda = Lambda(call, 1);
            var column = Resolve(lambda.Body, lambda.Parameters[0], name, isSort: false);
            var property = column.Property;
            var type = lambda.Body.Type;
            var summed = name is nameof(Queryable.Sum) or nameof(Queryable.Average);
            if (column.Path.Length != 1 || property.ReferencedType is not null || property.EnumUnderlyingType is not null
                || (type != property.ClrType && Nullable.GetUnderlyingType(type) != property.ClrType) || !Aggregatable(property.ClrType, summed))
                throw SpoQueryNotSupportedException.ForOperator(name);
            terminal = Enum.Parse<SpoRemoteTerminal>(name);
            terminalPath = column.Path;
            terminated = true;
        }

        private static bool Aggregatable(Type type, bool summed) =>
            type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(decimal)
            || (!summed && (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly)));

        // ---- Member paths ----

        private sealed record Column(int[] Path, PropertyMetadata Property, bool ThroughReference);

        /// <summary>
        /// Resolves <c>x.Name</c> or <c>x.Reference.Name</c> (up to three references) to the field numbers outwards. <c>x.Reference.Id</c> is the
        /// reference's own field, which stores the key. A member of a complex value type (<c>x.ShipTo.City</c>, also through <c>.Value</c>) is its
        /// column, by its packed field number (card P1.F26.23). A computed member, a collection, a whole complex value or a hierarchy target is SPO1013.
        /// </summary>
        private Column Resolve(Expression body, ParameterExpression x, string operatorName, bool isSort)
        {
            var e = body;
            // Only the lift of a field to its nullable type, and a conversion to its own type (a built lambda's, as ToLookupList builds its sort),
            // are conversions that change nothing.
            if (e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } && (Nullable.GetUnderlyingType(e.Type) == operand.Type || e.Type == operand.Type))
                e = operand;
            if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
                e = inner;
            var names = new List<string>();
            while (e is MemberExpression { Member: PropertyInfo property, Expression: { } owner })
            {
                names.Insert(0, property.Name);
                e = owner;
                if (e is MemberExpression { Member.Name: "Value", Expression: { } nullable } && Nullable.GetUnderlyingType(nullable.Type) is not null)
                    e = nullable;
            }
            // A cast of the parameter to a narrower class without OfType names the member it reads, as the local translator does (card P1.F26.24b).
            if (names.Count > 0 && e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var cast } && cast == x)
                throw SpoQueryNotSupportedException.ForOperator(names[0]);
            if (e != x || names.Count == 0)
                throw SpoQueryNotSupportedException.ForOperator(operatorName);
            // x.Reference.Id and the reference's [SpoKeyOf] property (x.ReferenceId) read the reference's own column, its target's key (D-83).
            var keyRead = false;
            if (names.Count > 1 && names[^1] == "Id" && typeof(SPOLiteObject).IsAssignableFrom(OwnerType(body)))
            {
                names.RemoveAt(names.Count - 1);
                keyRead = true;
            }
            if (names.Count - 1 > MaxReferenceHops)
                throw SpoQueryNotSupportedException.ForOperator(names[^1]);

            var numbers = new int[names.Count];
            var current = info;
            PropertyMetadata? last = null;
            for (var hop = 0; hop < names.Count; hop++)
            {
                var name = names[hop];
                var property = current.Metadata.Properties.FirstOrDefault(p => p.ClrName == name);
                if (property is null && hop == names.Count - 1 && KeyOfReference(current, name) is { } reference)
                {
                    property = reference;
                    keyRead = true;
                }
                if (property is { ValueType: not null } && hop == 0 && names.Count == 2 && info.FindColumn(name + "." + names[1]) is var member and >= 0)
                {
                    var memberProperty = info.PropertyAt(member);
                    return new Column([memberProperty.Number], memberProperty, false);
                }
                if (property is null || property.ValueType is not null)
                    throw property is null ? SpoQueryNotSupportedException.ForOperator(name) : SpoQueryNotSupportedException.ForValueType(name);
                numbers[hop] = property.Number;
                last = property;
                if (hop == names.Count - 1)
                    break;
                // Any class of a hierarchy reads from more than one table: a path through it is refused, as locally.
                var target = property.ReferencedType is { } type ? findEntity(type) : null;
                if (target is null || target.Levels is not null)
                    throw SpoQueryNotSupportedException.ForOperator(name);
                current = target;
            }
            var field = last!; // Safe: names has at least one entry.
            var plainType = Nullable.GetUnderlyingType(body.Type) ?? body.Type;
            if (!isSort && !keyRead && field.ReferencedType is not null && plainType != field.ClrType)
                throw SpoQueryNotSupportedException.ForOperator(field.ClrName); // a reference's object would have to be loaded
            return new Column(numbers, field, names.Count > 1);
        }

        // The reference whose [SpoKeyOf] property is <name>: the same stored column, as EntityInfo.FindColumn resolves it (card P1.F26.24b).
        private static PropertyMetadata? KeyOfReference(EntityInfo owner, string name)
        {
            var at = owner.FindColumn(name);
            return at >= 0 && owner.PropertyAt(at) is { ReferencedType: not null } reference && reference.ClrName != name ? reference : null;
        }

        private static Type OwnerType(Expression body) => body is MemberExpression { Expression: { } owner } ? owner.Type : typeof(object);

        // ---- Projection ----

        private RemoteProjection ProjectionOf(LambdaExpression lambda)
        {
            var shape = ProjectionShape.Of(lambda);
            return shape.Cacheable ? info.Projections.GetOrCreateRemote(shape, () => CompileProjection(lambda)) : CompileProjection(lambda);
        }

        private RemoteProjection CompileProjection(LambdaExpression lambda)
        {
            var columns = new List<RemoteProjectionColumn>();
            var x = lambda.Parameters[0];
            var values = Expression.Parameter(typeof(object?[]), "values");

            Expression Read(Expression e)
            {
                // SpoFilterContext.RowTenant reads a hidden column of the stored table: never remote.
                if (e is MemberExpression { Expression: null, Member.DeclaringType: var marker } && marker == typeof(SpoFilterContext))
                    throw Refused("RowTenant");
                if (WholeValue(e) is { } whole)
                    return whole;
                if ((FilterBuilder.ChildTotal(e, x) as SpoValueExpression ?? FilterBuilder.Computed(e, x, ValueTypeOf)) is { } computed)
                {
                    var wireType = SpoWireType.Of(e.Type);
                    if (computed is SpoRegisteredFunctionOperand or SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered })
                    {
                        // The client has the marker's type. The server alone can bind the registered name to its template.
                        if (computed.StorageType != QueryTranslator.StorageTypeOf(e.Type))
                            throw SpoQueryNotSupportedException.ForOperator("Select");
                    }
                    else
                    {
                        var bound = FilterRenderer.BindComputed(computed, info, null, "Remote", findEntity);
                        var schema = Frelis.SPO.Core.Sql.SqlRenderer.SchemaOfExpression(info.Table, bound);
                        if (schema.StorageType != QueryTranslator.StorageTypeOf(e.Type) || (schema.IsNullable && !wireType.IsNullable))
                            throw SpoQueryNotSupportedException.ForOperator("Select");
                    }
                    var slot = columns.FindIndex(c => Equals(c.Expression, computed) && c.ComputedType == wireType);
                    if (slot < 0)
                    {
                        slot = columns.Count;
                        columns.Add(new RemoteProjectionColumn([], null, computed, wireType));
                    }
                    return Expression.Convert(Expression.ArrayIndex(values, Expression.Constant(slot)), e.Type);
                }
                // x.Rating.Value would unbox a null on the client: refused as the local projection refuses it (card P1.F26.23). A member read through
                // Value (x.BillTo.Value.City) is a column and stays.
                var read = e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var lifted } && Nullable.GetUnderlyingType(e.Type) == lifted.Type ? lifted : e;
                if (read is MemberExpression { Member.Name: "Value", Expression: { } nullable } && Nullable.GetUnderlyingType(nullable.Type) is not null)
                    throw SpoQueryNotSupportedException.ForOperator("Select");
                var column = Resolve(e, x, "Select", isSort: false);
                // A field behind a reference reads as null when the reference is missing, so its result type must take null.
                if (column.ThroughReference && e.Type.IsValueType && Nullable.GetUnderlyingType(e.Type) is null)
                    throw SpoQueryNotSupportedException.ForOperator(column.Property.ClrName);
                var at = columns.FindIndex(c => c.Path.SequenceEqual(column.Path));
                if (at < 0)
                {
                    at = columns.Count;
                    columns.Add(new RemoteProjectionColumn(column.Path, column.Property));
                }
                return Expression.Convert(Expression.ArrayIndex(values, Expression.Constant(at)), e.Type);
            }

            int Slot(PropertyMetadata property)
            {
                var at = columns.FindIndex(c => c.Path is [var number] && number == property.Number);
                if (at < 0)
                {
                    at = columns.Count;
                    columns.Add(new RemoteProjectionColumn([property.Number], property));
                }
                return at;
            }

            // x.ShipTo (card P1.F26.23): the whole value, built from its member columns as a local Select builds it; a nullable one is null when all
            // of them are.
            Expression? WholeValue(Expression e)
            {
                var read = e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var lifted } && Nullable.GetUnderlyingType(e.Type) == lifted.Type ? lifted : e;
                if (read is not MemberExpression { Expression: var owner, Member: PropertyInfo member } || owner != x || !QueryTranslator.IsValueType(read.Type))
                    return null;
                var property = info.Metadata.Properties.FirstOrDefault(p => p.ValueType is not null && p.ClrName == member.Name);
                if (property?.ValueType?.Create is not { } create || info.ValueTypeColumns(member.Name) is not { Length: > 0 } members)
                    throw SpoQueryNotSupportedException.ForValueType(member.Name);
                var parts = members.Select(column => (Expression)Expression.ArrayIndex(values, Expression.Constant(Slot(info.PropertyAt(column))))).ToList();
                return Expression.Convert(Expression.Call(BuildValueMethod, Expression.Constant(create), Expression.Constant(property.IsNullable), ObjectArray(parts)), e.Type);
            }

            NewExpression Create(NewExpression n)
            {
                if (n.Constructor is null)
                    throw SpoQueryNotSupportedException.ForOperator("Select");
                var arguments = n.Arguments.Select(Read).ToList();
                return n.Update(arguments); // the user's own constructor and members, so nothing new for trimming
            }

            Expression body = lambda.Body switch
            {
                NewExpression n => Create(n),
                MemberInitExpression init => Expression.MemberInit(Create(init.NewExpression), init.Bindings.Select(b => b is MemberAssignment a
                    ? Expression.Bind(a.Member, Read(a.Expression))
                    : throw SpoQueryNotSupportedException.ForOperator("Select"))),
                var other => Read(other),
            };
            if (columns.Count == 0)
                throw SpoQueryNotSupportedException.ForOperator("Select");
            var build = Expression.Lambda<Func<object?[], object?>>(Expression.Convert(body, typeof(object)), values).Compile();
            return new RemoteProjection(columns, build);
        }
    }
}
