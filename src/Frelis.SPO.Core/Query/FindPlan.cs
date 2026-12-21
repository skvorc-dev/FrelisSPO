using System.Linq.Expressions;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>One value a <c>FindObject</c> predicate takes: the predicate node it ends in, and what checks the value on every execution.</summary>
/// <param name="Node">The node the translator built for this value: a comparison, a string match, or what a null value turned into.</param>
/// <param name="Column">The column the value is compared with.</param>
/// <param name="IsEnum">Whether the property behind the column is an enum.</param>
/// <param name="Raw">The value as the first translation read it, before coercion; only used to check the scan against the translator.</param>
internal sealed record FindSlot(SpoPredicate Node, SchemaColumn Column, bool IsEnum, object? Raw);

/// <summary>The translated predicate of one expression shape: a template tree and its value slots, in the order the values are read.</summary>
/// <remarks>
/// Building a predicate from a plan runs the value checks of the translator again (coercion, UTC and microsecond rule, declared decimal
/// size), so a value that fails cold fails the same way on a cached plan. The key guarantees what the template cannot change per
/// execution: which values are null and what the entity-free boolean parts evaluated to.
/// </remarks>
internal sealed class FindPlan
{
    private readonly record struct Slot(int Index, SchemaColumn Column, bool IsEnum);

    private readonly SpoPredicate template;
    private readonly Dictionary<SpoPredicate, Slot> slotOf;

    private FindPlan(SpoPredicate template, Dictionary<SpoPredicate, Slot> slotOf, IReadOnlyList<SpoReferenceJoin>? references, SpoRenderSlot render)
    {
        this.template = template;
        this.slotOf = slotOf;
        References = references ?? [];
        Render = render;
    }

    /// <summary>The slot that keeps the SQL template of the statement made from this plan.</summary>
    public SpoRenderSlot Render { get; }

    /// <summary>The path joins before ObjectSpace scopes are applied.</summary>
    public IReadOnlyList<SpoReferenceJoin> References { get; }

    /// <summary>Makes a value-free copy of the translated predicate, or returns null for an unsupported node.</summary>
    public static FindPlan? TryCreate(SpoPredicate predicate, List<FindSlot> slots, IReadOnlyList<SpoReferenceJoin>? references, SpoRenderSlot render)
    {
        // The intermediate map is discarded. Only sanitized node identities and their slot indices reach the cache.
        var source = new Dictionary<SpoPredicate, Slot>(slots.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < slots.Count; i++)
            if (!source.TryAdd(slots[i].Node, new Slot(i, slots[i].Column, slots[i].IsEnum)))
                return null;
        var binding = new Dictionary<SpoPredicate, Slot>(slots.Count, ReferenceEqualityComparer.Instance);
        var clean = Strip(predicate, source, binding);
        return clean is not null && source.Count == 0 ? new FindPlan(clean, binding, references, render) : null;
    }

    private static SpoPredicate? Strip(SpoPredicate node, Dictionary<SpoPredicate, Slot> source, Dictionary<SpoPredicate, Slot> binding)
    {
        if (source.Remove(node, out var slot))
        {
            var clean = node switch
            {
                SpoComparisonPredicate comparison => comparison with { Value = null! },
                SpoStringMatchPredicate match => match with { Text = string.Empty },
                SpoKeyInPredicate list => list with { Keys = [] },
                SpoNullCheckPredicate or SpoConstantPredicate => node,
                _ => null,
            };
            if (clean is not null)
                binding.Add(clean, slot);
            return clean;
        }

        return node switch
        {
            SpoAndPredicate andNode when Strip(andNode.Left, source, binding) is { } left
                && Strip(andNode.Right, source, binding) is { } right => new SpoAndPredicate(left, right),
            SpoOrPredicate orNode when Strip(orNode.Left, source, binding) is { } left
                && Strip(orNode.Right, source, binding) is { } right => new SpoOrPredicate(left, right),
            SpoNotPredicate notNode when Strip(notNode.Operand, source, binding) is { } operand => new SpoNotPredicate(operand),
            SpoNullCheckPredicate or SpoConstantPredicate or SpoColumnComparisonPredicate => node,
            // A bare Boolean column and the soft-delete switch are structural. Explicit comparisons to an operand have slots.
            SpoComparisonPredicate { Operator: SpoComparisonOperator.Equal, Value: bool } => node,
            _ => null,
        };
    }

    /// <summary>The predicate for one execution: the template with this execution's values, each checked as the translator checks it.</summary>
    public SpoPredicate Build(List<object?> values) => Rebuild(template, values);

    private SpoPredicate Rebuild(SpoPredicate node, List<object?> values)
    {
        if (slotOf.TryGetValue(node, out var slot))
        {
            switch (node)
            {
                case SpoComparisonPredicate comparison:
                    // Safe: the key holds the null state of every value, so a plan with a comparison here never meets a null value.
                    return comparison with { Value = QueryTranslator.ComparisonValue(slot.Column, slot.IsEnum, values[slot.Index])! };
                case SpoStringMatchPredicate match:
                    // Safe: the scan refuses a text that is not a string before a plan is looked up.
                    return match with { Text = (string)values[slot.Index]! };
                case SpoKeyInPredicate keyIn:
                    // A filter's constant list (card P1.F18.5b); the shape key holds its size, so the SQL text stays the plan's.
                    return keyIn with
                    {
                        Keys = [.. ((IReadOnlyList<object>)values[slot.Index]!).Select(v => (IReadOnlyList<object>)[QueryTranslator.ComparisonValue(slot.Column, slot.IsEnum, v)!])],
                    };
                default:
                    return node; // a null value: the node is the null check or the constant it turned into
            }
        }

        return node switch
        {
            SpoAndPredicate and => new SpoAndPredicate(Rebuild(and.Left, values), Rebuild(and.Right, values)),
            SpoOrPredicate or => new SpoOrPredicate(Rebuild(or.Left, values), Rebuild(or.Right, values)),
            SpoNotPredicate not => new SpoNotPredicate(Rebuild(not.Operand, values)),
            _ => node,
        };
    }
}

/// <summary>What one scan of a <c>FindObject</c> predicate found: the shape key, the values in reading order, and a key-only comparison.</summary>
internal sealed class FindShape(Func<Type, EntityInfo?>? findEntity = null, ISqlDialect? dialect = null)
{
    private readonly StringBuilder key = new();

    /// <summary>The values this scan read, which the translator takes instead of evaluating them again (card P1.F6.5).</summary>
    public ValueTape Tape { get; } = new();

    /// <summary>The values the predicate takes, in the order the translator reads them.</summary>
    public List<object?> Values { get; } = [];

    /// <summary>The shape: everything that decides the predicate's structure. Two predicates with the same key differ in their values only.</summary>
    public string Key => key.ToString();

    /// <summary>The compared value when the whole predicate is <c>x.Id == value</c> with a value that is not null; otherwise null.</summary>
    public object? KeyValue { get; private set; }

    /// <summary>
    /// Scans a predicate. False when its key cannot be built (a part outside the supported subset): the caller then translates it
    /// each time, and the translator reports what is not supported.
    /// </summary>
    public static bool TryScan(LambdaExpression predicate, EntityInfo info, out FindShape shape, Func<Type, EntityInfo?>? findEntity = null, ISqlDialect? dialect = null)
    {
        shape = new FindShape(findEntity, dialect);
        var x = predicate.Parameters[0];
        if (!shape.Scan(predicate.Body, x, info))
            return false;
        if (predicate.Body is BinaryExpression { NodeType: ExpressionType.Equal } equal && shape.Values.Count == 1 && shape.Values[0] is { } value
            && info.KeyColumns.Count == 1
            && shape.ColumnOf(QueryTranslator.MemberOf(equal.Left, x) is null ? equal.Right : equal.Left, x, info)?.RootIndex == info.KeyColumns[0])
            shape.KeyValue = value;
        return true;
    }

    /// <summary>Scans the body of a predicate lambda into this shape (card P1.F6b.3): the same key and values a <c>FindObject</c> scan builds.</summary>
    internal bool ScanLambda(LambdaExpression lambda, EntityInfo info) => Scan(lambda.Body, lambda.Parameters[0], info);

    /// <summary>Adds a structural marker (an operator, an ordering, a flag) to the key.</summary>
    internal void Mark(string text) => key.Append(text);

    internal readonly record struct ColumnShape(SchemaColumn Schema, PropertyMetadata? Property, string Key, int? RootIndex);

    internal ColumnShape? ColumnOf(Expression expression, ParameterExpression parameter, EntityInfo info)
    {
        if (QueryTranslator.MemberOf(expression, parameter) is { } member)
        {
            var index = info.FindColumn(member);
            if (index < 0 || info.IsProtectedColumn(index))
                return null; // Protected and alias operations belong to the cold translator.
            return new ColumnShape(info.Table.Columns[index], info.PropertyAt(index), member, index);
        }
        if (findEntity is null || !ReferencePaths.TrySplit(expression, parameter, out var references, out var leaf))
            return null;
        try
        {
            List<SpoReferenceJoin> joins = [];
            var (schema, property) = ReferencePaths.Resolve(info, references, leaf, findEntity, joins);
            // A model fixes the tenant and company modes of every joined entity. The path names and the reached tables identify those entities.
            var path = string.Join('.', references) + "." + leaf;
            return new ColumnShape(schema, property, path + "/" + string.Join('/', joins.Select(static join => (join.HierarchyTarget ?? join.Table).Name)), null);
        }
        catch (SpoQueryNotSupportedException)
        {
            return null; // Let the cold translator report the first refusal in its ordinary evaluation order.
        }
    }

    // Mirrors QueryTranslator.Predicate case by case, in the same order, and reads the values in the same order.
    private bool Scan(Expression e, ParameterExpression x, EntityInfo info)
    {
        switch (e)
        {
            case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } b:
                return Pair('&', b, x, info);
            case BinaryExpression { NodeType: ExpressionType.OrElse or ExpressionType.Or } b:
                return Pair('|', b, x, info);
            case UnaryExpression { NodeType: ExpressionType.Not } u:
                key.Append("!(");
                if (!Scan(u.Operand, x, info))
                    return false;
                key.Append(')');
                return true;
            case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
                or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } b:
                return Comparison(b, x, info);
            case MethodCallExpression { Method.DeclaringType: var type } call when type == typeof(string):
                return StringMatch(call, x, info);
            case MemberExpression { Member.Name: "HasValue", Expression: { } nullable } when ColumnOf(nullable, x, info) is { } column:
                key.Append("H:").Append(column.Key).Append(';');
                return true;
            case var _ when !QueryTranslator.Uses(e, x) && e.Type == typeof(bool):
                // A folded boolean is part of the structure: true and false give different predicates.
                // Safe: the guard checked the type, and a non-nullable bool is never null.
                if (!Tape.TryScan(e, out var folded))
                    return false;
                key.Append((bool)folded! ? "B1;" : "B0;");
                return true;
            case var _ when ColumnOf(e, x, info) is { Schema.StorageType: SpoStorageType.Boolean } column:
                key.Append("T:").Append(column.Key).Append(';');
                return true;
            default:
                return false;
        }
    }

    private bool Pair(char op, BinaryExpression b, ParameterExpression x, EntityInfo info)
    {
        key.Append(op).Append('(');
        if (!Scan(b.Left, x, info))
            return false;
        key.Append(',');
        if (!Scan(b.Right, x, info))
            return false;
        key.Append(')');
        return true;
    }

    private bool Comparison(BinaryExpression b, ParameterExpression x, EntityInfo info)
    {
        var left = ColumnOf(b.Left, x, info);
        var right = ColumnOf(b.Right, x, info);
        if (left is not null && right is not null)
            return false;
        if ((left ?? right) is not { } field)
        {
            if (QueryTranslator.Uses(b, x))
                return false;
            if (!Tape.TryScan(b, out var decided))
                return false;
            key.Append((bool)decided! ? "B1;" : "B0;");
            return true;
        }

        // A reference column the provider cannot compare is refused by the cold translation before it reads any operand, so the scan must not read one either.
        if (field.RootIndex is null && !QueryTranslator.CanCompare(dialect, field.Schema,
                b.NodeType is ExpressionType.Equal or ExpressionType.NotEqual ? SpoComparisonOperator.Equal : SpoComparisonOperator.LessThan))
            return false;
        var operand = left is not null ? b.Right : b.Left;
        if (NumericComparisons.HasNumericConversion(left is not null ? b.Left : b.Right)
            || QueryTranslator.Uses(operand, x) || !Tape.TryScan(operand, out var value))
            return false;
        // x.Reference == entity: the entity's Id is the value (D-83).
        if (value is Frelis.SPO.Abstractions.Entities.SPOLiteObject target)
        {
            if (field.Property?.ReferencedType is null || b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
                return false;
            value = target.SpoKeyObject;
        }
        if (NumericComparisons.NeedsRewrite(NumericComparisons.IntegerType(field.Schema, field.Property?.EnumUnderlyingType is not null), value))
            return false;
        key.Append('C').Append((int)b.NodeType).Append(left is not null ? 'l' : 'r').Append(field.Key)
            .Append(value is null ? "N;" : "V;");
        Values.Add(value);
        return true;
    }

    private bool StringMatch(MethodCallExpression call, ParameterExpression x, EntityInfo info)
    {
        if (call.Method.Name is not (nameof(string.StartsWith) or nameof(string.EndsWith) or nameof(string.Contains)))
            return false;
        var parameters = call.Method.GetParameters();
        var supported = call.Object is not null && parameters.Length >= 1 && parameters[0].ParameterType == typeof(string);
        if (supported && parameters.Length == 2)
        {
            // Only the ordinal form is supported; a StringComparison read from a variable is read now, so any other value is not cached and the translator refuses it as cold.
            supported = parameters[1].ParameterType == typeof(StringComparison) && Tape.TryScan(call.Arguments[1], out var comparison) && comparison is StringComparison.Ordinal;
        }
        else if (parameters.Length > 2)
        {
            supported = false;
        }
        if (!supported)
            return false;
        // Safe: 'supported' checked that the call has an object.
        var column = ColumnOf(call.Object!, x, info);
        if (column is not { Schema.StorageType: SpoStorageType.String } field || QueryTranslator.Uses(call.Arguments[0], x))
            return false;
        if (!Tape.TryScan(call.Arguments[0], out var raw) || raw is not string text)
            return false;
        key.Append('S').Append(call.Method.Name[0]).Append(field.Key).Append(';');
        Values.Add(text);
        return true;
    }
}
