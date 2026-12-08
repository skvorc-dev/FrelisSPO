using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

// GroupBy with aggregates (G-01, D-66): one GROUP BY statement, never grouped on the client.
// Supported: GroupBy(x => x.Key) or GroupBy(x => new { x.A, x.B }), then Where / OrderBy / Skip / Take over the group (g.Key, g.Count(), g.Sum(x => x.C) ...)
// or over the members of the Select result, and one Select into a DTO of keys and aggregates. Everything else is SPO1013.
internal sealed partial class QueryTranslator
{
    private sealed record KeyColumn(string? Member, SchemaColumn Schema, PropertyMetadata? Property, SpoValueExpression? Expression = null);

    /// <summary>One value a group query returns or filters on: the output, the schema column it reads back as, and the property it comes from.</summary>
    private sealed record GroupValue(SpoGroupOutput Output, SchemaColumn Schema, PropertyMetadata? Property, bool DecimalAverage);

    private sealed class GroupShape(List<SpoGroupOutput> outputs, Dictionary<string, GroupValue> members, GroupValue? scalar, Func<IReadOnlyList<object?>, object?> build)
    {
        /// <summary>The value of a Select that returns one key or aggregate itself, or null for a result type.</summary>
        public GroupValue? Scalar { get; } = scalar;

        public List<SpoGroupOutput> Outputs { get; } = outputs;

        public Dictionary<string, GroupValue> Members { get; } = members;

        public Func<IReadOnlyList<object?>, object?> Build { get; } = build;

        /// <summary>For a view definition (card P1.F19.2): the members assigned from <c>SpoViewKey.Of</c> with the group values of their parts.</summary>
        public Dictionary<string, IReadOnlyList<GroupValue>> KeyParts { get; init; } = [];
    }

    private sealed class GroupPlan(List<KeyColumn> keys, bool composite)
    {
        public List<KeyColumn> Keys { get; } = keys;

        public bool Composite { get; } = composite;

        public SpoPredicate? Having { get; set; }

        public GroupShape? Shape { get; set; }

        // Groups themselves cannot be enumerated: a result needs a Select into keys and aggregates, except for Count and Any, which count groups.
        public void Validate(QueryTerminal terminal)
        {
            if (Shape is null && terminal is not (QueryTerminal.Count or QueryTerminal.LongCount or QueryTerminal.Any))
                throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.GroupBy));
        }
    }

    private void GroupBy(MethodCallExpression call)
    {
        // Rows are grouped as they are: ordering, paging, a projection, a join or an include before the group would change what a group holds.
        if (call.Arguments.Count != 2 || projection is not null || includes.Count > 0 || ordering.Count > 0 || paged || terminal != QueryTerminal.List || join is not null)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var lambda = Selector(call, 1, 1);
        var x = lambda.Parameters[0];
        var keys = new List<KeyColumn>();
        switch (lambda.Body)
        {
            case NewExpression { Arguments.Count: > 0 } n:
                var names = ArgumentMembers(n, call.Method.Name);
                for (var i = 0; i < names.Count; i++)
                    keys.Add(KeyOf(n.Arguments[i], x, names[i], call.Method.Name));
                break;
            case MemberInitExpression init when init.NewExpression.Arguments.Count == 0 && init.Bindings.Count > 0:
                foreach (var binding in init.Bindings)
                    keys.Add(binding is MemberAssignment a
                        ? KeyOf(a.Expression, x, a.Member.Name, call.Method.Name)
                        : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name));
                break;
            default:
                keys.Add(KeyOf(lambda.Body, x, null, call.Method.Name));
                break;
        }
        group = new GroupPlan(keys, lambda.Body is NewExpression or MemberInitExpression);
    }

    // A key is a column (or value alias) read as it is (or lifted to its nullable type) that SQL compares exactly.
    private KeyColumn KeyOf(Expression e, ParameterExpression x, string? member, string operatorName)
    {
        if (viewDefinition && e is MemberExpression { Expression: null, Member: PropertyInfo { Name: nameof(SpoFilterContext.RowCompany) } marker }
            && marker.DeclaringType == typeof(SpoFilterContext))
        {
            if (info.Table.StoredTable is not { CompanyColumn: { } company } stored)
                throw SpoQueryNotSupportedException.ForOperator(nameof(SpoFilterContext.RowCompany));
            return new KeyColumn(member, stored.Columns.First(c => string.Equals(c.Name, company, StringComparison.Ordinal)), null);
        }
        if (IsAliasMember(e, x, out var aliasName, out var aliasTree))
        {
            var expr = ExpandValueAlias(aliasName, aliasTree, x);
            if (CollectionConditions.ContainsValue(expr))
                throw SpoQueryNotSupportedException.ForOperator(operatorName);
            var exprSchema = SqlRenderer.SchemaOfExpression(info.Table, expr) with { Name = "$expr:" + aliasName };
            if (!IsComparable(exprSchema))
                throw SpoQueryNotSupportedException.ForColumn(aliasName, TypeName(exprSchema));
            return new KeyColumn(member, exprSchema, null, expr);
        }
        if (ComputedExpression(e, x) is { } computed)
        {
            var operation = ComputedOperator(computed);
            var resultSchema = SqlRenderer.SchemaOfExpression(info.Table, computed) with { Name = "$function:" + (member ?? operation) };
            if (!IsComparable(resultSchema) || (resultSchema.IsNullable && e.Type.IsValueType && Nullable.GetUnderlyingType(e.Type) is null))
                throw SpoQueryNotSupportedException.ForOperator(operation);
            return new KeyColumn(member, resultSchema, null, computed);
        }
        var column = EntityColumn(e, x);
        if (column is null || !KeyReadAsStored(e, column))
            throw SpoQueryNotSupportedException.ForOperator(operatorName);
        // Card P1.F18.2: a key through references is null without a target, so a value type must be read as nullable.
        if (column.Index < 0 && e.Type.IsValueType && Nullable.GetUnderlyingType(e.Type) is null)
            throw SpoQueryNotSupportedException.ForOperator(column.Property?.ClrName ?? operatorName);
        var schema = SchemaOf(column);
        if (!IsComparable(schema))
            throw SpoQueryNotSupportedException.ForColumn(schema.Name, TypeName(schema));
        return new KeyColumn(member, schema, column.Property!);
    }

    // The member each constructor argument of a key or result type stands for: the anonymous type's own, or the property of the same name.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "n.Type is the type the user's own expression constructs; a property the query reads later (g.Key.Name) is kept through that expression, and a missing one fails closed with SPO1013, never with a wrong result.")]
    private static IReadOnlyList<string> ArgumentMembers(NewExpression n, string operatorName)
    {
        if (n.Members is not null)
            return [.. n.Members.Select(m => m.Name)];
        var parameters = n.Constructor?.GetParameters() ?? throw SpoQueryNotSupportedException.ForOperator(operatorName);
        var properties = n.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        return [.. parameters.Select(p => properties.FirstOrDefault(pr => string.Equals(pr.Name, p.Name, StringComparison.OrdinalIgnoreCase))?.Name
            ?? throw SpoQueryNotSupportedException.ForOperator(operatorName))];
    }

    private void ApplyGrouped(MethodCallExpression call)
    {
        var name = call.Method.Name;
        var plan = group!;
        switch (name)
        {
            case nameof(Queryable.Where) when !paged:
                plan.Having = Combine(plan.Having, GroupedPredicate(Selector(call, 1, 1)));
                return;
            case nameof(Queryable.OrderBy) when !paged:
            case nameof(Queryable.OrderByDescending) when !paged:
                ordering.Clear();
                ordering.Add(Resolving(GroupResolver(plan), () => Order(call, name.EndsWith("Descending", StringComparison.Ordinal))));
                return;
            case nameof(Queryable.ThenBy) when !paged:
            case nameof(Queryable.ThenByDescending) when !paged:
                ordering.Add(Resolving(GroupResolver(plan), () => Order(call, name.EndsWith("Descending", StringComparison.Ordinal))));
                return;
            case nameof(Queryable.Skip) when take is null:
                skip = (int)Math.Min((long)skip + Math.Max(0, Count(call.Arguments[1])), int.MaxValue);
                paged = true;
                return;
            case nameof(Queryable.Take):
                var wanted = Math.Max(0, Count(call.Arguments[1]));
                take = take is { } current ? Math.Min(current, wanted) : wanted;
                paged = true;
                return;
            case nameof(Queryable.Select) when plan.Shape is null:
                plan.Shape = CompileShape(plan, Selector(call, 1, 1), viewDefinition: viewDefinition);
                return;
        }

        if (Terminals.TryGetValue(name, out var found))
        {
            if (call.Arguments.Count == 2)
            {
                if (paged)
                    throw SpoQueryNotSupportedException.ForOperator(name);
                plan.Having = Combine(plan.Having, GroupedPredicate(Selector(call, 1, 1)));
            }
            else if (call.Arguments.Count != 1)
            {
                throw SpoQueryNotSupportedException.ForOperator(name);
            }
            terminal = found;
            return;
        }
        throw SpoQueryNotSupportedException.ForOperator(name);
    }

    private static SpoPredicate Combine(SpoPredicate? left, SpoPredicate right) => left is null ? right : new SpoAndPredicate(left, right);

    private SpoPredicate GroupedPredicate(LambdaExpression lambda) =>
        Resolving(GroupResolver(group!), () => Predicate(lambda.Body, lambda.Parameters[0]));

    private T Resolving<T>(Func<Expression, ParameterExpression, ColumnRef?> by, Func<T> action)
    {
        resolver = by;
        try
        {
            return action();
        }
        finally
        {
            resolver = null;
        }
    }

    // Before the Select a lambda reads the group (g.Key, g.Count(), g.Sum(x => x.C)); after it, the members of the result.
    private Func<Expression, ParameterExpression, ColumnRef?> GroupResolver(GroupPlan plan) => (e, x) =>
    {
        while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
            e = u.Operand;
        if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
            e = inner;
        var value = plan.Shape is null ? ResolveGroupValue(plan, e, x)
            : e == x ? plan.Shape.Scalar
            : e is MemberExpression { Expression: var owner, Member: var member } && owner == x && plan.Shape.Members.TryGetValue(member.Name, out var found) ? found : null;
        if (value is null)
            return null;
        // The mean of a decimal is SUM / COUNT as decimal, which SQL cannot filter or order on exactly.
        if (value.DecimalAverage)
            throw SpoQueryNotSupportedException.ForColumn(value.Schema.Name, "decimal average");
        return new ColumnRef(-1, value.Property, value.Schema);
    };

    // g.Key, g.Key.A, g.Count(), g.LongCount(), g.Sum/Min/Max/Average(x => x.Column); null for anything else.
    private GroupValue? ResolveGroupValue(GroupPlan plan, Expression e, ParameterExpression g)
    {
        if (e is MemberExpression { Member.Name: "Key", Expression: var key } && key == g)
            return plan.Composite ? throw SpoQueryNotSupportedException.ForOperator("Key") : KeyValue(plan.Keys[0]);
        if (e is MemberExpression { Member: var member, Expression: MemberExpression { Member.Name: "Key", Expression: var keyOwner } } && keyOwner == g && plan.Composite)
            return KeyValue(plan.Keys.FirstOrDefault(k => k.Member == member.Name) ?? throw SpoQueryNotSupportedException.ForOperator(member.Name));
        if (e is not MethodCallExpression { Method.DeclaringType: var declaring, Arguments.Count: > 0 } call || declaring != typeof(Enumerable) && declaring != typeof(Queryable))
            return null; // Queryable: the totals of a page read the whole query as one group (card P1.F18.3)
        var target = call.Arguments[0];
        while (target is UnaryExpression { NodeType: ExpressionType.Convert } c)
            target = c.Operand;
        if (target != g)
            return null;

        switch (call.Method.Name)
        {
            case nameof(Enumerable.Count) or nameof(Enumerable.LongCount) when call.Arguments.Count == 1:
                return ValueOf(new SpoGroupOutput(SpoGroupFunction.Count), null);
            case nameof(Enumerable.Sum) or nameof(Enumerable.Min) or nameof(Enumerable.Max) or nameof(Enumerable.Average) when call.Arguments.Count == 2:
                var selector = (call.Arguments[1] as UnaryExpression)?.Operand as LambdaExpression ?? call.Arguments[1] as LambdaExpression;
                if (selector is not { Parameters.Count: 1 })
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                var function = Enum.Parse<SpoGroupFunction>(call.Method.Name);
                var asTerminal = function switch
                {
                    SpoGroupFunction.Sum => QueryTerminal.Sum,
                    SpoGroupFunction.Average => QueryTerminal.Average,
                    SpoGroupFunction.Min => QueryTerminal.Min,
                    _ => QueryTerminal.Max,
                };
                if (IsAliasMember(selector.Body, selector.Parameters[0], out var aggAliasName, out var aggAliasTree))
                {
                    var expr = ExpandValueAlias(aggAliasName, aggAliasTree, selector.Parameters[0]);
                    if (CollectionConditions.ContainsValue(expr))
                        throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                    var exprSchema = SqlRenderer.SchemaOfExpression(info.Table, expr);
                    var exprClr = Nullable.GetUnderlyingType(aggAliasTree.ReturnType) ?? aggAliasTree.ReturnType;
                    if (exprClr.IsEnum || !(dialect?.IsComparable(exprSchema) ?? DefaultIsComparable(exprSchema)))
                        throw SpoQueryNotSupportedException.ForColumn(aggAliasName, TypeName(exprSchema));
                    var number = exprSchema.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double;
                    var date = exprSchema.StorageType is SpoStorageType.DateTime or SpoStorageType.DateTimeOffset or SpoStorageType.DateOnly or SpoStorageType.TimeOnly;
                    var dec = exprSchema.StorageType == SpoStorageType.Decimal;
                    var ok = asTerminal is QueryTerminal.Sum or QueryTerminal.Average ? number || dec : number || date || dec;
                    if (!ok)
                        throw SpoQueryNotSupportedException.ForColumn(aggAliasName, TypeName(exprSchema));
                    return ValueOf(new SpoGroupOutput(function, "$expr:" + aggAliasName) { Expression = expr }, null);
                }
                var column = EntityColumn(selector.Body, selector.Parameters[0]);
                var type = selector.Body.Type;
                // An aggregate through a reference path is not supported yet (card P1.F18.2 keeps it to keys).
                if (column is null || column.Index < 0 || (type != column.Property!.ClrType && Nullable.GetUnderlyingType(type) != column.Property.ClrType))
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                var schema = info.Table.Columns[column.Index];
                if (!Aggregatable(dialect, asTerminal, schema, column.Property))
                    throw SpoQueryNotSupportedException.ForColumn(schema.Name, TypeName(schema));
                return ValueOf(new SpoGroupOutput(function, schema.Name), column.Property);
            default:
                // First, ToList, Select, Where, GroupBy ... inside a group would enumerate its elements.
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        }
    }

    private GroupValue KeyValue(KeyColumn key) =>
        new(new SpoGroupOutput(SpoGroupFunction.Key, key.Schema.Name) { Expression = key.Expression }, key.Schema, key.Property, false);

    private GroupValue ValueOf(SpoGroupOutput output, PropertyMetadata? property)
    {
        var isDecimalAvg = output.Function == SpoGroupFunction.Average && (output.Expression is { } expr
            ? SqlRenderer.SchemaOfExpression(info.Table, expr).StorageType == SpoStorageType.Decimal
            : GroupSchema.Source(info.Table, output.Column, output.Function, references).StorageType == SpoStorageType.Decimal);
        return new(output, GroupSchema.ColumnOf(info.Table, output, references), property, isDecimalAvg);
    }

    private SpoQuery BuildGrouped(SpoPredicate? predicate)
    {
        var plan = group!;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keyNames = new List<string>(plan.Keys.Count);
        var keyExprs = new List<SpoValueExpression?>(plan.Keys.Count);
        var hasKeyExprs = false;
        foreach (var k in plan.Keys)
        {
            if (seen.Add(k.Schema.Name))
            {
                keyNames.Add(k.Schema.Name);
                keyExprs.Add(k.Expression);
                if (k.Expression is not null)
                    hasKeyExprs = true;
            }
        }
        // The keys last make the order of groups, and so Skip and Take, deterministic; an unordered, unpaged grouping has no order.
        var orderBy = new List<SpoOrdering>(ordering);
        if (paged || ordering.Count > 0)
        {
            for (var i = 0; i < keyNames.Count; i++)
                if (!orderBy.Any(o => o.Column == keyNames[i]))
                    orderBy.Add(new SpoOrdering(keyNames[i], false) { Expression = keyExprs[i] });
        }
        return new SpoQuery(info.Table, predicate, orderBy, skip > 0 ? skip : null, take)
        {
            Grouping = new SpoGrouping(keyNames, plan.Shape?.Outputs ?? [], plan.Having)
            {
                KeyExpressions = hasKeyExprs ? keyExprs : null,
            },
            // Card P1.F18.2: keys through references group the joined rows.
            Alias = references.Count > 0 ? PathAlias : null,
            References = references.Count > 0 ? [.. references] : null,
        };
    }

    // g => new Dto(g.Key, g.Count(), g.Sum(x => x.C)): each argument is one key or aggregate, read from the group's row and given its CLR type.
    private GroupShape CompileShape(GroupPlan plan, LambdaExpression lambda, bool withCount = false, bool viewDefinition = false)
    {
        var g = lambda.Parameters[0];
        var leaves = new List<(Expression Original, GroupValue Value)>();
        var members = new Dictionary<string, GroupValue>(StringComparer.Ordinal);
        var keyParts = new Dictionary<string, IReadOnlyList<GroupValue>>(StringComparer.Ordinal);

        GroupValue Leaf(Expression e)
        {
            var inner = e;
            // Only the lift of a value to its nullable type is a conversion that changes nothing.
            if (e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } && Nullable.GetUnderlyingType(e.Type) == operand.Type)
                inner = operand;
            var value = ResolveGroupValue(plan, inner, g) ?? throw SpoQueryNotSupportedException.ForOperator(
                e is MethodCallExpression m ? m.Method.Name : e is MemberExpression me ? me.Member.Name : e.NodeType.ToString());
            leaves.Add((e, value));
            return value;
        }

        switch (lambda.Body)
        {
            case NewExpression n:
                var names = n.Arguments.Count == 0 ? [] : ArgumentMembers(n, nameof(Queryable.Select));
                for (var i = 0; i < n.Arguments.Count; i++)
                    members[names[i]] = Leaf(n.Arguments[i]);
                break;
            case MemberInitExpression init:
                var created = init.NewExpression.Arguments.Count == 0 ? [] : ArgumentMembers(init.NewExpression, nameof(Queryable.Select));
                for (var i = 0; i < init.NewExpression.Arguments.Count; i++)
                    members[created[i]] = Leaf(init.NewExpression.Arguments[i]);
                foreach (var binding in init.Bindings)
                {
                    if (binding is not MemberAssignment a)
                        throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
                    // A view's combined key (card P1.F19.2): each part is one key of the group; the dialect joins them.
                    if (viewDefinition && a.Expression is MethodCallExpression { Method.DeclaringType: var keyType, Arguments.Count: >= 2 } keyCall
                        && keyType == typeof(Frelis.SPO.Abstractions.Entities.SpoViewKey))
                    {
                        var parts = keyCall.Arguments.Select(Leaf).ToArray();
                        if (parts.Any(static part => part.Output.Function != SpoGroupFunction.Key))
                            throw SpoQueryNotSupportedException.ForOperator(keyCall.Method.Name);
                        keyParts[binding.Member.Name] = parts;
                        continue;
                    }
                    members[binding.Member.Name] = Leaf(a.Expression);
                }
                break;
            default:
                Leaf(lambda.Body);
                break;
        }
        if (leaves.Count == 0)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));

        // Each distinct output once; a decimal average takes two row columns, the sum and then the count.
        var outputs = new List<SpoGroupOutput>();
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        var width = 0;
        foreach (var (_, value) in leaves)
        {
            if (offsets.TryAdd(value.Output.Name, width))
            {
                outputs.Add(value.Output);
                width += value.DecimalAverage ? 2 : 1;
            }
        }

        // Totals of a page also read COUNT(*) from the same statement, which becomes the page's TotalCount.
        var countOffset = -1;
        if (withCount)
        {
            var count = new SpoGroupOutput(SpoGroupFunction.Count);
            if (offsets.TryAdd(count.Name, width))
            {
                outputs.Add(count);
                width++;
            }
            countOffset = offsets[count.Name];
        }

        // A view definition is never run on the client: it needs the outputs and the member of each column, not a result builder.
        if (viewDefinition)
            return new GroupShape(outputs, members, null, static _ => throw new InvalidOperationException()) { KeyParts = keyParts };

        var readers = leaves.Select(l => Reader(l.Value, l.Original.Type, offsets[l.Value.Output.Name])).ToArray();
        var values = Expression.Parameter(typeof(object?[]), "values");
        var slot = 0;
        Expression Replace(Expression e) => Expression.Convert(Expression.ArrayIndex(values, Expression.Constant(slot++)), e.Type);

        // Rebuilt in the same traversal order as the leaves were collected.
        Expression body = lambda.Body switch
        {
            NewExpression n => RebuildNew(n, Replace),
            MemberInitExpression init => Expression.MemberInit(RebuildNew(init.NewExpression, Replace),
                init.Bindings.Select(b => Expression.Bind(b.Member, Replace(((MemberAssignment)b).Expression)))),
            var other => Replace(other),
        };
        var construct = Expression.Lambda<Func<object?[], object?>>(Expression.Convert(body, typeof(object)), values).Compile();
        object? Build(IReadOnlyList<object?> row)
        {
            var result = new object?[readers.Length];
            for (var i = 0; i < result.Length; i++)
                result[i] = readers[i](row);
            var built = construct(result);
            return withCount ? new TotalsResult(built, (long)row[countOffset]!) : built;
        }
        return new GroupShape(outputs, members, lambda.Body is NewExpression or MemberInitExpression ? null : leaves[0].Value, Build);
    }

    private static NewExpression RebuildNew(NewExpression n, Func<Expression, Expression> replace)
    {
        if (n.Constructor is null)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
        var arguments = n.Arguments.Select(replace).ToList();
        return n.Update(arguments); // the user's own constructor and members, so nothing new for trimming
    }

    // The CLR value of one output from a row: the stored value turned into what LINQ-to-objects would return for the same call.
    private static Func<IReadOnlyList<object?>, object?> Reader(GroupValue value, Type type, int offset)
    {
        var read = ReaderOf(value, type, offset);
        // An aggregate of no rows is null; a value type cannot hold it, and LINQ throws the same error (only a totals query has an empty group).
        return type.IsValueType && Nullable.GetUnderlyingType(type) is null
            ? row => read(row) ?? throw new InvalidOperationException(Resources.CoreMessages.QuerySequenceEmpty)
            : read;
    }

    private static Func<IReadOnlyList<object?>, object?> ReaderOf(GroupValue value, Type type, int offset)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        switch (value.Output.Function)
        {
            case SpoGroupFunction.Key:
                var enumType = value.Property?.EnumUnderlyingType is not null ? value.Property.ClrType : null;
                return enumType is null ? row => row[offset] : row => row[offset] is null ? null : Enum.ToObject(enumType, row[offset]!);
            case SpoGroupFunction.Count:
                return target == typeof(int) ? row => checked((int)(long)row[offset]!) : row => (long)row[offset]!;
            case SpoGroupFunction.Sum:
                // A sum of nothing (every value NULL) is zero, as in LINQ; an integer sum that does not fit an int throws OverflowException.
                return row =>
                {
                    var raw = row[offset];
                    if (target == typeof(int))
                        return raw is null ? 0 : checked((int)(long)raw);
                    if (target == typeof(long))
                        return raw is null ? 0L : (long)raw;
                    if (target == typeof(double))
                        return raw is null ? 0d : (double)raw;
                    return raw is null ? 0m : (decimal)raw;
                };
            case SpoGroupFunction.Average when value.DecimalAverage:
                return row => row[offset] is decimal sum && row[offset + 1] is long count && count > 0 ? DecimalStorage.Average(sum, count) : null;
            default:
                return row => row[offset];
        }
    }
}
