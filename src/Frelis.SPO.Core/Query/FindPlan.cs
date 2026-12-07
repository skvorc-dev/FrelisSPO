using System.Linq.Expressions;
using System.Text;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;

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
    private readonly SpoPredicate template;
    private readonly FindSlot[] slots;
    private readonly Dictionary<SpoPredicate, int> slotOf;

    /// <summary>The slot that keeps the SQL template of the statement a query made from this plan renders (card P1.F6.15); null when none is attached.</summary>
    public Frelis.SPO.Abstractions.Query.SpoRenderSlot? Render { get; init; }

    public FindPlan(SpoPredicate template, List<FindSlot> slots)
    {
        this.template = template;
        this.slots = [.. slots];
        // By reference: two slots may hold equal nodes (records compare by value), and each must take its own value.
        slotOf = new Dictionary<SpoPredicate, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < this.slots.Length; i++)
            slotOf[this.slots[i].Node] = i;
    }

    public int SlotCount => slots.Length;

    /// <summary>The predicate for one execution: the template with this execution's values, each checked as the translator checks it.</summary>
    public SpoPredicate Build(List<object?> values) => Rebuild(template, values);

    private SpoPredicate Rebuild(SpoPredicate node, List<object?> values)
    {
        if (slotOf.TryGetValue(node, out var index))
        {
            var slot = slots[index];
            switch (node)
            {
                case SpoComparisonPredicate comparison:
                    // Safe: the key holds the null state of every value, so a plan with a comparison here never meets a null value.
                    return comparison with { Value = QueryTranslator.ComparisonValue(slot.Column, slot.IsEnum, values[index])! };
                case SpoStringMatchPredicate match:
                    // Safe: the scan refuses a text that is not a string before a plan is looked up.
                    return match with { Text = (string)values[index]! };
                case SpoKeyInPredicate keyIn:
                    // A filter's constant list (card P1.F18.5b); the shape key holds its size, so the SQL text stays the plan's.
                    return keyIn with
                    {
                        Keys = [.. ((IReadOnlyList<object>)values[index]!).Select(v => (IReadOnlyList<object>)[QueryTranslator.ComparisonValue(slot.Column, slot.IsEnum, v)!])],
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
internal sealed class FindShape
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
    public static bool TryScan(LambdaExpression predicate, EntityInfo info, out FindShape shape)
    {
        shape = new FindShape();
        var x = predicate.Parameters[0];
        if (!shape.Scan(predicate.Body, x, info))
            return false;
        if (predicate.Body is BinaryExpression { NodeType: ExpressionType.Equal } equal && shape.Values.Count == 1 && shape.Values[0] is { } value
            && info.KeyColumns.Count == 1
            && ColumnOf(QueryTranslator.MemberOf(equal.Left, x) is null ? equal.Right : equal.Left, x, info) == info.KeyColumns[0])
            shape.KeyValue = value;
        return true;
    }

    /// <summary>Scans the body of a predicate lambda into this shape (card P1.F6b.3): the same key and values a <c>FindObject</c> scan builds.</summary>
    internal bool ScanLambda(LambdaExpression lambda, EntityInfo info) => Scan(lambda.Body, lambda.Parameters[0], info);

    /// <summary>Adds a structural marker (an operator, an ordering, a flag) to the key.</summary>
    internal void Mark(string text) => key.Append(text);

    // The column index behind x.Prop; -1 when the expression is not a member of x, -2 when the member is not a column.
    private static int ColumnOf(Expression e, ParameterExpression x, EntityInfo info)
    {
        if (QueryTranslator.MemberOf(e, x) is not { } member)
            return -1;
        var index = info.FindColumn(member);
        // A searchable field is translated cold (its constant is hashed with a key, so no plan may keep it); any other protected field is refused.
        if (index >= 0 && info.PropertyAt(index).IsProtected)
            return info.PropertyAt(index).Protection is { Searchable: true } ? -2 : throw SpoQueryNotSupportedException.ForProtected(member);
        return index >= 0 ? index : -2;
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
            case MemberExpression { Member.Name: "HasValue" } m when ColumnOf(m.Expression!, x, info) is var column && column != -1:
                if (column < 0)
                    return false;
                key.Append("H:").Append(column).Append(';');
                return true;
            case var _ when !QueryTranslator.Uses(e, x) && e.Type == typeof(bool):
                // A folded boolean is part of the structure: true and false give different predicates.
                // Safe: the guard checked the type, and a non-nullable bool is never null.
                if (!Tape.TryScan(e, out var folded))
                    return false;
                key.Append((bool)folded! ? "B1;" : "B0;");
                return true;
            case var _ when ColumnOf(e, x, info) is var column && column >= 0 && info.Table.Columns[column].StorageType == SpoStorageType.Boolean:
                key.Append("T:").Append(column).Append(';');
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
        if (left == -2 || right == -2 || (left >= 0 && right >= 0))
            return false;
        if (left < 0 && right < 0)
        {
            if (QueryTranslator.Uses(b, x))
                return false;
            // Safe: a comparison of two entity-free sides has type bool, never null.
            if (!Tape.TryScan(b, out var decided))
                return false;
            key.Append((bool)decided! ? "B1;" : "B0;");
            return true;
        }

        var operand = left >= 0 ? b.Right : b.Left;
        if (QueryTranslator.Uses(operand, x))
            return false;
        if (!Tape.TryScan(operand, out var value))
            return false;
        // x.Reference == entity: the entity's Id is the value (D-83). Anything else with an entity is left to the translator, which refuses it.
        if (value is Frelis.SPO.Abstractions.Entities.SPOLiteObject target)
        {
            if (info.PropertyAt(left >= 0 ? left : right).ReferencedType is null || b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
                return false;
            value = target.SpoKeyObject;
        }
        // The operator, which side the column is on, the column, and whether the value is null (a null compares with IS NULL).
        key.Append('C').Append((int)b.NodeType).Append(left >= 0 ? 'l' : 'r').Append(left >= 0 ? left : right).Append(value is null ? 'N' : 'V').Append(';');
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
        if (column < 0 || QueryTranslator.Uses(call.Arguments[0], x) || info.Table.Columns[column].StorageType != SpoStorageType.String)
            return false;
        if (!Tape.TryScan(call.Arguments[0], out var raw) || raw is not string text)
            return false;
        key.Append('S').Append(call.Method.Name[0]).Append(column).Append(';');
        Values.Add(text);
        return true;
    }
}
