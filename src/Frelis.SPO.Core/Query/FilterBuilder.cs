using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>Turns a filter lambda into a <see cref="SpoFilter"/> (card P1.F10.6a, D-32, D-46, D-88).</summary>
/// <remarks>
/// It accepts the subset of <see cref="QueryTranslator"/>'s <c>Where</c> and shares its expression walk (members, captured values), plus
/// membership in a set and the markers of <see cref="SpoFilterContext"/>. Everything else fails here, when the filter is built, with
/// SPO1013 naming the operator or member. What depends on the model or the provider (columns, storage formats) is checked when the
/// filter is rendered (<see cref="FilterRenderer"/>). A stored field is a property with <see cref="SpoFieldAttribute"/> or
/// <see cref="SpoKeyOfAttribute"/>, the attributes the source generator reads.
/// </remarks>
internal static class FilterBuilder
{
    public static SpoFilter Build<T>(Expression<Func<T, bool>> predicate)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new SpoFilter(typeof(T), new Walker(predicate.Parameters[0]).Node(predicate.Body));
    }

    /// <summary>The same for a lambda whose entity type is known only at run time (the remote query encoder, card P1.F26.3).</summary>
    /// <param name="predicate">The lambda of a <c>Where</c> or of a terminal's predicate.</param>
    /// <param name="valueTypes">
    /// The complex value types of the lambda's class by property name (card P1.F26.23), so a remote <c>Where</c> takes the value-type forms the local
    /// translator takes: a whole value compared for equality or null (<c>x.ShipTo == value</c>, <c>x.BillTo == null</c>, <c>x.BillTo.HasValue</c>)
    /// becomes the conditions on its members that the translator renders (every member equal, every member null), and a member of a nullable value
    /// is read through <c>.Value</c> (<c>x.BillTo.Value.City</c>). Null keeps the forms of <see cref="Build{T}"/>.
    /// </param>
    public static SpoFilter Build(LambdaExpression predicate, Func<string, ValueTypeMetadata?>? valueTypes = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate.Parameters.Count != 1 || predicate.ReturnType != typeof(bool)
            || (!typeof(SPOLiteObject).IsAssignableFrom(predicate.Parameters[0].Type) && !FilterFields.IsViewType(predicate.Parameters[0].Type)))
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Where));
        return Build(predicate.Body, predicate.Parameters[0], valueTypes);
    }

    internal static SpoFilter Build(Expression body, ParameterExpression parameter, Func<string, ValueTypeMetadata?>? valueTypes) =>
        new(parameter.Type, new Walker(parameter, valueTypes).Node(body));

    internal static SpoFilterNode BuildAlias(LambdaExpression lambda) => new Walker(lambda.Parameters[0], inAlias: true).Node(lambda.Body);

    /// <summary>A stored field read by the lambda: its name, type, reference flag and optional declaring member for protection checks.</summary>
    private sealed record Field(string Name, Type Type, bool IsReference, MemberInfo? Member = null)
    {
        public bool IsProtected => Member is not null && (Attribute.IsDefined(Member, typeof(SpoPrivacyAttribute), true)
            || Attribute.IsDefined(Member, typeof(SpoGdprAttribute), true));
    }

    internal static SpoCollectionValueExpression? ChildTotal(Expression expression, ParameterExpression parameter) =>
        new Walker(parameter).ChildTotal(expression);

    internal static SpoCollectionValueExpression? RegisteredAggregate(Expression expression, ParameterExpression parameter) =>
        new Walker(parameter).RegisteredAggregate(expression);

    internal static SpoRegisteredFunctionOperand? RegisteredFunction(Expression expression, ParameterExpression parameter) =>
        new Walker(parameter).RegisteredFunction(expression);

    internal static SpoValueExpression? Computed(Expression expression, ParameterExpression parameter, Func<string, ValueTypeMetadata?>? valueTypes) =>
        new Walker(parameter, valueTypes).Computed(expression);

    private sealed class Walker(ParameterExpression x, Func<string, ValueTypeMetadata?>? valueTypes = null, bool inSubtype = false, bool inAlias = false)
    {
        public SpoFilterNode Node(Expression e)
        {
            switch (e)
            {
                case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } b when b.Type == typeof(bool) && Downcasts.Any(b, x):
                    return Conjunction(b);
                case TypeBinaryExpression { NodeType: ExpressionType.TypeIs } test when Strip(test.Expression) == x:
                    return new SpoFilterSubtype(Subtype(test), null);
                case MemberExpression { Member.Name: "HasValue", Expression: { } whole } when Nullable.GetUnderlyingType(whole.Type) is not null
                    && WholeValueOf(whole) is { } value:
                    // A nullable value type has a value when any of its member columns has one (QueryTranslator).
                    return new SpoFilterNot(ValueMatch(value, null));
                case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } b when b.Type == typeof(bool):
                    return new SpoFilterAnd(Node(b.Left), Node(b.Right));
                case BinaryExpression { NodeType: ExpressionType.OrElse or ExpressionType.Or } b when b.Type == typeof(bool):
                    return new SpoFilterOr(Node(b.Left), Node(b.Right));
                case UnaryExpression { NodeType: ExpressionType.Not } u when u.Type == typeof(bool):
                    return new SpoFilterNot(Node(u.Operand));
                case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
                    or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } b:
                    return Comparison(b);
                case MethodCallExpression { Method.Name: nameof(Enumerable.Any) or nameof(Enumerable.All) } call
                    when call.Method.DeclaringType == typeof(Enumerable) && CollectionNameOf(call) is { } collection:
                    return Collection(call, collection, call.Method.Name == nameof(Enumerable.All) ? SpoCollectionKind.All : SpoCollectionKind.Any,
                        SpoComparisonOperator.Equal, 0);
                case MethodCallExpression { Type: var aggregateResult, Method.DeclaringType: var aggregateOwner } call
                    when aggregateResult == typeof(bool) && aggregateOwner == typeof(SpoQueryFunctions) && RegisteredAggregate(call) is { } aggregate:
                    return new SpoFilterScalarComparison(aggregate, SpoComparisonOperator.Equal, new SpoConstantValueExpression(true, SpoStorageType.Boolean));
                case MethodCallExpression { Type: var result, Method.DeclaringType: var owner } call
                    when result == typeof(bool) && owner == typeof(SpoQueryFunctions) && RegisteredFunction(call) is { } registered:
                    return new SpoFilterScalarComparison(registered, SpoComparisonOperator.Equal, new SpoConstantValueExpression(true, SpoStorageType.Boolean));
                case MethodCallExpression { Method.Name: "Contains" } call when call.Method.DeclaringType != typeof(string):
                    return Membership(call);
                case MethodCallExpression call when call.Method.DeclaringType == typeof(string):
                    return StringMatch(call);
                case MemberExpression { Member.Name: "HasValue", Expression: { } inner } when Nullable.GetUnderlyingType(inner.Type) is not null
                    && FieldOf(inner) is { } nullable:
                    return new SpoFilterNullCheck(nullable.Name, false);
                case MemberExpression { Expression: { } owner, Member: PropertyInfo { PropertyType: var aliasType } alias } when owner == x && aliasType == typeof(bool)
                    && Attribute.IsDefined(alias, typeof(SpoAliasAttribute), false):
                    // Card P1.F5e.5: the alias is its name here; the renderer and the evaluator know the class and put its expression in.
                    return new SpoFilterAlias(alias.Name);
                case var _ when e.Type == typeof(bool) && !QueryTranslator.Uses(e, x) && !HasMarker(e):
                    // Safe: e.Type is bool (not bool?), so the value is never null.
                    return new SpoFilterConstant((bool)QueryTranslator.Evaluate(e)!);
                case var _ when FieldOf(e) is { } flag && flag.Type == typeof(bool):
                    return new SpoFilterComparison(flag.Name, SpoComparisonOperator.Equal, new SpoFilterLiteral(true));
                default:
                    throw Unsupported(e);
            }
        }

        // Card P1.F18.25: x is T, for T the lambda's class or a class below it; a nested subtype condition is refused (the probe is one level).
        private Type Subtype(TypeBinaryExpression test)
        {
            var type = test.TypeOperand;
            if (inSubtype)
                throw SpoQueryNotSupportedException.ForOperator(nameof(ExpressionType.TypeIs));
            if (!typeof(SPOLiteObject).IsAssignableFrom(type) || !x.Type.IsAssignableFrom(type))
                throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.TypeNotInHierarchy,
                    Resources.CoreMessages.QueryTypeNotInHierarchy(type.Name, x.Type.Name));
            return type;
        }

        // Card P1.F18.25 (and card P1.F2b.7's rule): a member read through a cast, ((T)x).Field, only in a conjunction that also says x is T. Every
        // conjunct that reads through the cast becomes the condition of that subtype condition, read on the subtype; any other cast is SPO1013.
        private SpoFilterNode Conjunction(BinaryExpression b)
        {
            var conjuncts = new List<Expression>();
            Flatten(b, conjuncts);
            var guards = new Dictionary<Type, int>();
            for (var i = 0; i < conjuncts.Count; i++)
                if (conjuncts[i] is TypeBinaryExpression { NodeType: ExpressionType.TypeIs } test && Strip(test.Expression) == x)
                    guards.TryAdd(Subtype(test), i);
            var groups = new Dictionary<Type, List<Expression>>();
            var owner = new Type?[conjuncts.Count];
            for (var i = 0; i < conjuncts.Count; i++)
            {
                var casts = Downcasts.Of(conjuncts[i], x);
                if (casts.Types.Count == 0)
                    continue;
                if (inSubtype || casts.Types.Count > 1 || !guards.ContainsKey(casts.Types[0]))
                    throw SpoQueryNotSupportedException.ForOperator(casts.Member ?? nameof(ExpressionType.Convert));
                owner[i] = casts.Types[0];
                (groups.TryGetValue(casts.Types[0], out var list) ? list : groups[casts.Types[0]] = []).Add(conjuncts[i]);
            }
            SpoFilterNode? result = null;
            for (var i = 0; i < conjuncts.Count; i++)
            {
                if (owner[i] is not null)
                    continue;
                SpoFilterNode node;
                if (conjuncts[i] is TypeBinaryExpression test && guards.TryGetValue(test.TypeOperand, out var at) && at == i && groups.TryGetValue(test.TypeOperand, out var group))
                {
                    // The subtype's walk reads x as the subtype: ((T)x).Reason and x.Name are both fields of T.
                    var y = Expression.Parameter(test.TypeOperand, x.Name);
                    var inner = new Walker(y, null, inSubtype: true);
                    SpoFilterNode? condition = null;
                    foreach (var part in group)
                    {
                        var read = inner.Node(new AsSubtype(x, y).Visit(part));
                        condition = condition is null ? read : new SpoFilterAnd(condition, read);
                    }
                    node = new SpoFilterSubtype(test.TypeOperand, condition);
                }
                else
                {
                    node = Node(conjuncts[i]);
                }
                result = result is null ? node : new SpoFilterAnd(result, node);
            }
            return result!; // Safe: the guard of every cast is a conjunct that stays.
        }

        private static void Flatten(Expression e, List<Expression> conjuncts)
        {
            if (e is BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.And } b && b.Type == typeof(bool))
            {
                Flatten(b.Left, conjuncts);
                Flatten(b.Right, conjuncts);
            }
            else
            {
                conjuncts.Add(e);
            }
        }

        // x.Lines.Any(…): the collection's property name; the model checks that it is a collection when the filter is rendered.
        private string? CollectionNameOf(MethodCallExpression call)
        {
            var source = Strip(call.Arguments[0]);
            return source is MemberExpression { Expression: var owner, Member: PropertyInfo property } && owner == x
                && typeof(SpoCollection).IsAssignableFrom(property.PropertyType) ? property.Name : null;
        }

        private SpoFilterNode Collection(MethodCallExpression call, string collection, SpoCollectionKind kind, SpoComparisonOperator op, int count)
        {
            if (inSubtype)
                throw SpoQueryNotSupportedException.ForOperator(collection);
            SpoFilterNode? inner = null;
            if (call.Arguments.Count == 2)
            {
                var lambda = call.Arguments[1] is UnaryExpression { NodeType: ExpressionType.Quote } quote ? (LambdaExpression)quote.Operand : call.Arguments[1] as LambdaExpression;
                if (lambda is not { Parameters.Count: 1 })
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                inner = new Walker(lambda.Parameters[0]).Node(lambda.Body);
            }
            else if (kind == SpoCollectionKind.All)
            {
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            }
            return new SpoFilterCollection(collection, kind, inner, op, count);
        }

        private MethodCallExpression? CountCall(Expression e)
        {
            e = Strip(e);
            return e is MethodCallExpression { Method.Name: nameof(Enumerable.Count) } call && call.Method.DeclaringType == typeof(Enumerable)
                && call.Arguments.Count is 1 or 2 && CollectionNameOf(call) is not null ? call : null;
        }

        public SpoCollectionValueExpression? ChildTotal(Expression expression) =>
            RegisteredAggregate(expression) ?? CollectionConditions.ValueOf(expression, CollectionNameOf);

        public SpoCollectionValueExpression? RegisteredAggregate(Expression expression)
        {
            if (Strip(expression) is not MethodCallExpression call || call.Method.DeclaringType != typeof(SpoQueryFunctions)
                || call.Method.Name != nameof(SpoQueryFunctions.Aggregate))
                return null;
            const string operation = "registered child aggregate";
            if (inSubtype || CollectionNameOf(call) is not { } collection || HasMarker(call.Arguments[1]) || QueryTranslator.Uses(call.Arguments[1], x)
                || QueryTranslator.Evaluate(call.Arguments[1]) is not string name || !SpoQueryFunctionRegistration.IsAvailableName(name)
                || !SpoQueryFunctionRegistration.IsScalar(call.Type) || call.Arguments[2] is not LambdaExpression { Parameters.Count: 1 } selector
                || selector.Body is not NewArrayExpression { NodeType: ExpressionType.NewArrayInit } list || QueryTranslator.Uses(list, x))
                throw SpoQueryNotSupportedException.ForOperator(operation);
            var child = new Walker(selector.Parameters[0]);
            var storage = QueryTranslator.StorageTypeOf(call.Type);
            return new SpoCollectionValueExpression(collection, SpoCollectionKind.Registered, null, storage)
            {
                RegisteredAggregate = new SpoRegisteredFunctionOperand(name, child.RegisteredOperands(list, operation), storage),
            };
        }

        private (MethodCallExpression Call, string Collection, SpoCollectionKind Kind)? ChildAggregate(Expression expression)
        {
            expression = Strip(expression);
            return expression is MethodCallExpression call && CollectionConditions.AggregateKind(call) is { } kind
                && CollectionNameOf(call) is { } collection ? (call, collection, kind) : null;
        }

        private SpoFilterNode Comparison(BinaryExpression b)
        {
            // x == entity / x != entity: the element itself compared with an entity (or null) is the key comparison (card P1.F5c.11, D-179 (3)).
            if (ElementEntity(b) is { } element)
                return element;
            var leftAggregate = ChildAggregate(b.Left);
            if ((leftAggregate ?? ChildAggregate(b.Right)) is { } aggregate)
            {
                var limitExpression = leftAggregate is not null ? b.Right : b.Left;
                if (inSubtype || QueryTranslator.Uses(limitExpression, x) || HasMarker(limitExpression))
                    throw SpoQueryNotSupportedException.ForOperator(aggregate.Collection);
                var childField = CollectionConditions.AggregateField(aggregate.Call);
                NumericComparisons.CheckConversion(leftAggregate is null ? b.Right : b.Left, childField, constantComparison: false);
                var limit = FilterValues.Time(childField, QueryTranslator.Evaluate(limitExpression));
                var aggregateType = Underlying(aggregate.Call.Type);
                if (limit is not null && NumericComparisons.NeedsRewrite(aggregateType, limit))
                {
                    if (!NumericComparisons.TryMember(childField, aggregateType, limit, out var exact))
                        throw SpoQueryNotSupportedException.ForColumn(childField, aggregateType.Name);
                    limit = exact;
                }
                return new SpoFilterCollection(aggregate.Collection, aggregate.Kind, null, QueryTranslator.Operator(b.NodeType, leftAggregate is null))
                {
                    AggregateField = childField,
                    AggregateLimit = limit,
                };
            }
            // x.Lines.Count() > 3 (card P1.F18.11)
            var counted = CountCall(b.Left) ?? CountCall(b.Right);
            if (counted is not null)
            {
                var flip = CountCall(b.Left) is null;
                NumericComparisons.CheckConversion(flip ? b.Right : b.Left, nameof(Enumerable.Count), constantComparison: false);
                var limit = flip ? b.Left : b.Right;
                if (QueryTranslator.Uses(limit, x) || HasMarker(limit) || QueryTranslator.Evaluate(limit) is not { } number || number is not (int or short or byte))
                    throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
                return Collection(counted, CollectionNameOf(counted)!, SpoCollectionKind.Count, QueryTranslator.Operator(b.NodeType, flip), Convert.ToInt32(number, System.Globalization.CultureInfo.InvariantCulture));
            }
            // A whole value compared with a value or null (card P1.F26.23): all its members at once, so only equality and inequality have a meaning.
            var wholeLeft = WholeValueOf(b.Left);
            if ((wholeLeft ?? WholeValueOf(b.Right)) is { } value)
            {
                var other = wholeLeft is null ? b.Left : b.Right;
                if (b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
                    throw SpoQueryNotSupportedException.ForValueType(value.Name);
                if (QueryTranslator.Uses(other, x) || HasMarker(other))
                    throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
                var match = ValueMatch(value, QueryTranslator.Evaluate(other));
                return b.NodeType == ExpressionType.Equal ? match : new SpoFilterNot(match);
            }
            var leftRegistered = RegisteredAggregate(b.Left);
            var rightRegistered = RegisteredAggregate(b.Right);
            if ((leftRegistered ?? rightRegistered) is { } registeredAggregate)
            {
                NumericComparisons.CheckConversion(leftRegistered is null ? b.Right : b.Left, registeredAggregate.Collection, constantComparison: false);
                var limit = ScalarOperand(leftRegistered is null ? b.Left : b.Right, registeredAggregate.StorageType);
                if (limit is not SpoConstantValueExpression)
                    throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
                return new SpoFilterScalarComparison(registeredAggregate, QueryTranslator.Operator(b.NodeType, flip: leftRegistered is null), limit);
            }
            var leftFunction = Computed(b.Left);
            var rightFunction = Computed(b.Right);
            if ((leftFunction ?? rightFunction) is { } function)
            {
                if (QueryTranslator.Uses(b.Left, x) && NumericComparisons.HasNumericConversion(b.Left))
                    NumericComparisons.CheckConversion(b.Left, FieldOf(b.Left)?.Name ?? b.Left.NodeType.ToString(), constantComparison: false);
                if (QueryTranslator.Uses(b.Right, x) && NumericComparisons.HasNumericConversion(b.Right))
                    NumericComparisons.CheckConversion(b.Right, FieldOf(b.Right)?.Name ?? b.Right.NodeType.ToString(), constantComparison: false);
                var leftOperand = leftFunction ?? ScalarOperand(b.Left, function.StorageType);
                var rightOperand = rightFunction ?? ScalarOperand(b.Right, function.StorageType);
                if (leftOperand.StorageType != rightOperand.StorageType)
                    throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
                return new SpoFilterScalarComparison(leftOperand, QueryTranslator.Operator(b.NodeType, flip: false), rightOperand);
            }
            var left = FieldOf(b.Left);
            var right = FieldOf(b.Right);
            if (left is not null && right is not null)
            {
                NumericComparisons.CheckConversion(b.Left, left.Name, constantComparison: false);
                NumericComparisons.CheckConversion(b.Right, right.Name, constantComparison: false);
                return ColumnComparison(left, right, QueryTranslator.Operator(b.NodeType, flip: false));
            }
            var op = QueryTranslator.Operator(b.NodeType, flip: left is null);
            if (left is null && right is null)
                return ContextNullCheck(b, op);

            var field = (left ?? right)!; // Safe: the checks above ruled out both being null.
            var fieldExpression = left is not null ? b.Left : b.Right;
            if (NumericComparisons.HasNumericConversion(fieldExpression) && field.IsProtected)
                throw SpoQueryNotSupportedException.ForProtected(field.Name);
            NumericComparisons.CheckConversion(fieldExpression, field.Name, constantComparison: true);
            var operand = left is not null ? b.Right : b.Left;
            if (QueryTranslator.Uses(operand, x))
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
            var equality = op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual;
            // Bytes compare exactly on every provider: == and != only; order stays refused (D-153).
            if (!equality && field.Type == typeof(byte[]))
                throw SpoQueryNotSupportedException.ForColumn(field.Name, "byte[]");
            // Guid order differs between providers and memory, and a reference has no order: only equality (and membership) is kept.
            if (!equality && field.Type == typeof(Guid))
                throw SpoQueryNotSupportedException.ForColumn(field.Name, nameof(Guid));
            if (!equality && field.IsReference)
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());

            if (ContextOf(operand) is { } context)
            {
                if (context.Kind is SpoFilterContextKind.ActiveCompanyIds or SpoFilterContextKind.Roles || field.IsReference || context.ValueType != field.Type)
                    throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
                return new SpoFilterComparison(field.Name, op, context);
            }
            if (HasMarker(operand))
                throw SpoQueryNotSupportedException.ForOperator(nameof(SpoFilterContext));

            var raw = QueryTranslator.Evaluate(operand);
            // x.Reference == entity compares the reference's stored key with the entity's key (D-83); an entity is a value for nothing else.
            if (raw is SPOLiteObject target)
                raw = field.IsReference && equality ? target.SpoKeyObject : throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
            raw = FilterValues.Time(field.Name, raw);
            if (!field.IsReference && NumericComparisons.NeedsRewrite(field.Type, raw))
            {
                if (field.IsProtected)
                    throw SpoQueryNotSupportedException.ForProtected(field.Name);
                return NumericComparisons.Rewrite(field.Name, field.Type, op, raw)!;
            }
            if (raw is byte[] bytes)
                raw = bytes.Clone(); // the filter keeps the value it was built with, whatever the caller does with the array later
            return raw is null
                ? op switch
                {
                    SpoComparisonOperator.Equal => new SpoFilterNullCheck(field.Name, true),
                    SpoComparisonOperator.NotEqual => new SpoFilterNullCheck(field.Name, false),
                    _ => SpoFilterConstant.FalseNode, // in C# an ordering comparison with null is false
                }
                : new SpoFilterComparison(field.Name, op, new SpoFilterLiteral(raw));
        }

        public SpoRegisteredFunctionOperand? RegisteredFunction(Expression expression)
        {
            if (Strip(expression) is not MethodCallExpression call || call.Method.DeclaringType != typeof(SpoQueryFunctions)
                || call.Method.Name != nameof(SpoQueryFunctions.Call))
                return null;

            const string operation = "registered scalar function";
            if (QueryTranslator.Uses(call.Arguments[0], x) || HasMarker(call.Arguments[0])
                || QueryTranslator.Evaluate(call.Arguments[0]) is not string name || !SpoQueryFunctionRegistration.IsLogicalName(name)
                || !SpoQueryFunctionRegistration.IsScalar(call.Type)
                || call.Arguments[1] is not NewArrayExpression { NodeType: ExpressionType.NewArrayInit } list)
                throw SpoQueryNotSupportedException.ForOperator(operation);

            return new SpoRegisteredFunctionOperand(name, RegisteredOperands(list, operation), QueryTranslator.StorageTypeOf(call.Type));
        }

        private SpoValueExpression[] RegisteredOperands(NewArrayExpression list, string operation)
        {
            var operands = new SpoValueExpression[list.Expressions.Count];
            for (var i = 0; i < operands.Length; i++)
            {
                var operand = list.Expressions[i];
                if (operand is UnaryExpression { NodeType: ExpressionType.Convert } boxed && boxed.Type == typeof(object))
                    operand = boxed.Operand;
                if (!SpoQueryFunctionRegistration.IsScalar(operand.Type))
                    throw SpoQueryNotSupportedException.ForOperator(operation);
                var scalar = ScalarOperand(operand, QueryTranslator.StorageTypeOf(operand.Type));
                operands[i] = scalar is SpoConstantValueExpression { Value: byte[] bytes } constant
                    ? constant with { Value = bytes.Clone() }
                    : scalar;
            }
            return operands;
        }

        public SpoValueExpression? Computed(Expression expression)
        {
            if (((SpoValueExpression?)RegisteredFunction(expression) ?? Function(expression)) is { } function)
                return function;
            if (Strip(expression) is not BinaryExpression binary || !QueryTranslator.Uses(binary, x))
                return null;
            if (inAlias && (binary.NodeType == ExpressionType.Coalesce || binary is { NodeType: ExpressionType.Add, Type: var text } && text == typeof(string)))
            {
                var storage = QueryTranslator.StorageTypeOf(binary.Type);
                var a = Computed(binary.Left) ?? ScalarOperand(binary.Left, storage);
                var b = Computed(binary.Right) ?? ScalarOperand(binary.Right, storage);
                return binary.NodeType == ExpressionType.Coalesce
                    ? new SpoCoalesceValueExpression(a, b, storage)
                    : new SpoArithmeticValueExpression(SpoArithmeticOperator.Add, a, b, storage);
            }
            if (!ScalarFunctions.IsNumeric(binary.Type) || ScalarFunctions.ArithmeticOperator(binary.NodeType) is not { } op)
                return null;
            ScalarFunctions.RequireArithmeticConversions(expression);
            var type = QueryTranslator.StorageTypeOf(binary.Type);
            ScalarFunctions.RequireArithmeticConversions(binary.Left);
            ScalarFunctions.RequireArithmeticConversions(binary.Right);
            var left = Computed(binary.Left) ?? ScalarOperand(binary.Left, QueryTranslator.StorageTypeOf(binary.Left.Type));
            var right = Computed(binary.Right) ?? ScalarOperand(binary.Right, QueryTranslator.StorageTypeOf(binary.Right.Type));
            if (ScalarFunctions.Promote(left.StorageType, right.StorageType) != type)
                throw SpoQueryNotSupportedException.ForOperator(binary.NodeType.ToString());
            return new SpoArithmeticValueExpression(op, left, right, type) { CheckStorage = true };
        }

        private SpoFunctionValueExpression? Function(Expression expression, int depth = 1)
        {
            expression = Strip(expression);
            if (ScalarFunctions.FromExpression(expression) is not { } function || !QueryTranslator.Uses(expression, x))
                return null;
            if (depth > ScalarFunctions.MaxChainLength)
                throw SpoQueryNotSupportedException.ForOperator(function.Function.ToString());
            var operand = Function(function.Operand, depth + 1) ?? (SpoValueExpression?)ScalarField(function.Operand);
            if (operand is null && inAlias)
                operand = Computed(function.Operand);
            if (operand is null || ScalarFunctions.ResultType(function.Function, operand.StorageType) is not { } resultType)
                throw SpoQueryNotSupportedException.ForOperator(function.Function.ToString());
            return new SpoFunctionValueExpression(function.Function, operand, resultType);
        }

        private SpoColumnValueExpression? ScalarField(Expression expression)
        {
            if (FieldOf(expression) is not { IsReference: false } field)
                return null;
            return new SpoColumnValueExpression(field.Name, QueryTranslator.StorageTypeOf(field.Type));
        }

        private SpoValueExpression ScalarOperand(Expression expression, SpoStorageType type)
        {
            if (ScalarField(expression) is { } field)
                return field;
            if (QueryTranslator.Uses(expression, x) || HasMarker(expression))
                throw SpoQueryNotSupportedException.ForOperator(expression.NodeType.ToString());
            var value = QueryTranslator.Evaluate(expression);
            if (value is not null && QueryTranslator.StorageTypeOf(value.GetType()) != type)
                throw SpoQueryNotSupportedException.ForOperator(expression.NodeType.ToString());
            if (value is not null && type == SpoStorageType.Int32)
                value = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            return new SpoConstantValueExpression(FilterValues.Time("scalar operand", value), type);
        }

        // x == entity / entity == x / x != entity: the element itself, compared with an entity or null, is the key field ("Id") compared
        // with the entity's key. The element is a row, never null, so x == null is false and x != null true. Null for any other shape.
        private SpoFilterNode? ElementEntity(BinaryExpression b)
        {
            var leftElement = Strip(b.Left) == x;
            var rightElement = Strip(b.Right) == x;
            if (!leftElement && !rightElement)
                return null;
            if (b.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());
            var other = leftElement ? b.Right : b.Left;
            if (QueryTranslator.Uses(other, x) || HasMarker(other))
                return null; // the element against a row-dependent or context side: the normal path handles it
            var raw = QueryTranslator.Evaluate(other);
            var op = QueryTranslator.Operator(b.NodeType, flip: false);

            if (raw is null)
                return new SpoFilterConstant(op == SpoComparisonOperator.NotEqual);

            if (raw is not SPOLiteObject target)
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());

            // Only the element's class or a class of its hierarchy compares by key; another class would compare unrelated keys.
            var element = x.Type;
            if (!element.IsAssignableFrom(target.GetType()) && !target.GetType().IsAssignableFrom(element))
                throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString());

            var key = target.SpoKeyObject;
            return key is null
                ? op switch
                {
                    SpoComparisonOperator.Equal => new SpoFilterNullCheck("Id", true),
                    SpoComparisonOperator.NotEqual => new SpoFilterNullCheck("Id", false),
                    _ => throw SpoQueryNotSupportedException.ForOperator(b.NodeType.ToString()),
                }
                : new SpoFilterComparison("Id", op, new SpoFilterLiteral(key));
        }

        // Neither side reads the row: a context value compared with null, or a constant condition.
        private SpoFilterNode ContextNullCheck(BinaryExpression b, SpoComparisonOperator op)
        {
            var context = ContextOf(b.Left) ?? ContextOf(b.Right);
            var other = ContextOf(b.Left) is null ? b.Left : b.Right;
            if (context is not null && op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual
                && context.Kind is not (SpoFilterContextKind.ActiveCompanyIds or SpoFilterContextKind.Roles)
                && !QueryTranslator.Uses(other, x) && !HasMarker(other) && QueryTranslator.Evaluate(other) is null)
                return new SpoFilterContextNullCheck(context, op == SpoComparisonOperator.Equal);
            // x.Title.Length, x.Title.ToUpper(): the error names the member or method that reads the row.
            if (QueryTranslator.Uses(b.Left, x))
                throw Unsupported(Strip(b.Left));
            if (QueryTranslator.Uses(b.Right, x))
                throw Unsupported(Strip(b.Right));
            if (HasMarker(b))
                throw SpoQueryNotSupportedException.ForOperator(nameof(SpoFilterContext));
            // Safe: a comparison of two non-column operands has type bool here, never null.
            return new SpoFilterConstant((bool)QueryTranslator.Evaluate(b)!);
        }

        private SpoFilterNode StringMatch(MethodCallExpression call)
        {
            var kind = call.Method.Name switch
            {
                nameof(string.StartsWith) => SpoStringMatchKind.StartsWith,
                nameof(string.EndsWith) => SpoStringMatchKind.EndsWith,
                nameof(string.Contains) => SpoStringMatchKind.Contains,
                _ => throw SpoQueryNotSupportedException.ForOperator(call.Method.Name),
            };
            // Only the ordinal forms: the one-argument StartsWith/EndsWith are culture-sensitive in .NET, which SQL cannot match (D-45).
            var parameters = call.Method.GetParameters();
            var supported = call.Object is not null && parameters.Length >= 1 && parameters[0].ParameterType == typeof(string)
                && (parameters.Length == 1 || (parameters.Length == 2 && parameters[1].ParameterType == typeof(StringComparison)
                    && !QueryTranslator.Uses(call.Arguments[1], x) && QueryTranslator.Evaluate(call.Arguments[1]) is StringComparison.Ordinal));
            var field = supported ? FieldOf(call.Object!) : null;
            var argument = call.Arguments.Count > 0 ? call.Arguments[0] : null;
            if (field is null || field.Type != typeof(string) || argument is null || QueryTranslator.Uses(argument, x))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            if (ContextOf(argument) is { } context)
                return context.Kind is SpoFilterContextKind.UserId || (context.Kind == SpoFilterContextKind.Item && context.ValueType == typeof(string))
                    ? new SpoFilterStringMatch(field.Name, kind, context)
                    : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            if (HasMarker(argument) || QueryTranslator.Evaluate(argument) is not string text)
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            return new SpoFilterStringMatch(field.Name, kind, new SpoFilterLiteral(text));
        }

        // set.Contains(x.Field), Enumerable.Contains(set, x.Field), the span form C# 14 binds for an array, and a context set.
        private SpoFilterNode Membership(MethodCallExpression call)
        {
            var (set, item) = call switch
            {
                { Object: { } instance, Arguments.Count: 1 } => (instance, call.Arguments[0]),
                { Object: null, Arguments.Count: 2 } => (QueryTranslator.Unspan(call.Arguments[0]), call.Arguments[1]),
                { Object: null, Arguments.Count: 3 } when call.Arguments[2] is ConstantExpression { Value: null } => (QueryTranslator.Unspan(call.Arguments[0]), call.Arguments[1]),
                _ => throw SpoQueryNotSupportedException.ForOperator(call.Method.Name),
            };
            var context = ContextOf(set);
            if (context is not null && context.Kind is not (SpoFilterContextKind.ActiveCompanyIds or SpoFilterContextKind.Roles))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            if (FieldOf(item) is not { } field)
            {
                // SpoFilterContext.Roles.Contains("Admin"): a condition on the context only.
                if (context is null || QueryTranslator.Uses(item, x) || HasMarker(item) || QueryTranslator.Evaluate(item) is not { } constant)
                    throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
                return new SpoFilterContextContains(context, constant);
            }
            if (NumericComparisons.HasNumericConversion(item) && field.IsProtected)
                throw SpoQueryNotSupportedException.ForProtected(field.Name);
            NumericComparisons.CheckConversion(item, field.Name, constantComparison: true);
            if (field.IsReference || !FilterValues.IsListType(field.Type))
                throw SpoQueryNotSupportedException.ForColumn(field.Name, field.Type.Name);
            if (context is not null)
                return context.ValueType == field.Type ? new SpoFilterIn(field.Name, context) : throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            if (QueryTranslator.Uses(set, x) || HasMarker(set) || QueryTranslator.Evaluate(set) is not IEnumerable values)
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);

            var list = new List<object>();
            var hasNull = false;
            var dropped = false;
            foreach (var value in values)
            {
                if (value is null)
                    hasNull = true;
                else if (value.GetType() == field.Type)
                    list.Add(LiteralTyping.Promoted(FilterValues.Time(field.Name, value)!)); // Safe: Time gives null for null only.
                else if (!NumericComparisons.NeedsRewrite(field.Type, value))
                    throw SpoQueryNotSupportedException.ForColumn(field.Name, field.Type.Name);
                else if (field.IsProtected)
                    throw SpoQueryNotSupportedException.ForProtected(field.Name);
                else if (NumericComparisons.TryMember(field.Name, field.Type, value, out var exact))
                    list.Add(exact);
                else
                    dropped = true;
            }
            if (dropped && list.Count == 0)
                return hasNull ? new SpoFilterNullCheck(field.Name, true) : NumericComparisons.Constant(field.Name, false);
            var membership = new SpoFilterIn(field.Name, FilterValues.Set(list));
            // C#: a set with null contains a null field.
            return hasNull ? new SpoFilterOr(membership, new SpoFilterNullCheck(field.Name, true)) : membership;
        }

        // Card P1.F18.1: two fields of the row of one type; an order only where both SQL and C# have one. The stored forms are checked
        // when the filter is rendered, where the columns are known.
        private static SpoFilterColumnComparison ColumnComparison(Field left, Field right, SpoComparisonOperator op)
        {
            if (left.IsReference || right.IsReference || left.Type != right.Type)
                throw SpoQueryNotSupportedException.ForOperator("column comparison");
            var ordered = op is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual);
            if (ordered && (left.Type == typeof(string) || left.Type == typeof(bool) || left.Type == typeof(Guid) || left.Type == typeof(byte[])))
                throw SpoQueryNotSupportedException.ForOperator("column comparison");
            return new SpoFilterColumnComparison(left.Name, op, right.Name);
        }

        /// <summary>The complex value type property that <paramref name="e"/> reads whole (<c>x.ShipTo</c>), when the walk knows the value types; null otherwise.</summary>
        private (string Name, ValueTypeMetadata Type)? WholeValueOf(Expression e)
        {
            if (valueTypes is null)
                return null;
            while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } u)
                e = u.Operand;
            return e is MemberExpression { Expression: var owner, Member: PropertyInfo property } read && owner == x && QueryTranslator.IsValueType(read.Type)
                && valueTypes(property.Name) is { } type
                ? (property.Name, type)
                : null;
        }

        // All member fields equal the member values of the value; a null value means all member fields are null (QueryTranslator.ValueMatch).
        private static SpoFilterNode ValueMatch((string Name, ValueTypeMetadata Type) owner, object? value)
        {
            var parts = value is null ? null : (owner.Type.Split ?? throw SpoQueryNotSupportedException.ForValueType(owner.Name))(value);
            SpoFilterNode? all = null;
            for (var i = 0; i < owner.Type.Members.Count; i++)
            {
                var field = owner.Name + "." + owner.Type.Members[i].ClrName;
                var part = parts is null ? null : FilterValues.Time(field, parts[i]);
                if (part is byte[] bytes)
                    part = bytes.Clone();
                SpoFilterNode leaf = part is null
                    ? new SpoFilterNullCheck(field, true)
                    : new SpoFilterComparison(field, SpoComparisonOperator.Equal, new SpoFilterLiteral(part));
                all = all is null ? leaf : new SpoFilterAnd(all, leaf);
            }
            return all ?? throw SpoQueryNotSupportedException.ForValueType(owner.Name);
        }

        /// <summary>The stored field behind <c>x.Prop</c> or <c>x.Reference.Id</c> (through conversions and <c>.Value</c>); null if <paramref name="e"/> is not one.</summary>
        private Field? FieldOf(Expression e)
        {
            e = Strip(e);
            // x.BillTo.Value.City: a member of a nullable value type, read through Value, when the walk knows the value types (card P1.F26.23).
            if (valueTypes is not null && e is MemberExpression { Expression: MemberExpression { Member.Name: "Value", Expression: MemberExpression { Expression: var nullableOwner, Member: var nullableProperty } nullableHolder }, Member: var nullableMember } nullableRead
                && nullableOwner == x && Nullable.GetUnderlyingType(nullableHolder.Type) is { } underlying && QueryTranslator.IsValueType(underlying))
                return Stored(nullableProperty) && Stored(nullableMember)
                    ? new Field(nullableProperty.Name + "." + nullableMember.Name, Underlying(nullableRead.Type), false, nullableMember)
                    : throw SpoQueryNotSupportedException.ForOperator(nullableMember.Name);
            // x.Reference.Id is the reference's own column: it stores the target's Id, so nothing is joined (D-83).
            if (e is MemberExpression { Member.Name: "Id", Expression: MemberExpression { Expression: var owner, Member: var reference } target }
                && owner == x && typeof(SPOLiteObject).IsAssignableFrom(target.Type))
                return Stored(reference) ? new Field(reference.Name, Underlying(e.Type), false) : throw SpoQueryNotSupportedException.ForOperator(reference.Name);
            // x.ShipTo.City (card P1.F2b.12): a member of a complex value type is the owner's column, named Owner.Member.
            if (e is MemberExpression { Expression: MemberExpression { Expression: var valueOwner, Member: var valueProperty } holder, Member: var valueMember } valueRead
                && valueOwner == x && QueryTranslator.IsValueType(holder.Type))
                return Stored(valueProperty) && Stored(valueMember)
                    ? new Field(valueProperty.Name + "." + valueMember.Name, Underlying(valueRead.Type), false, valueMember)
                    : throw SpoQueryNotSupportedException.ForOperator(valueMember.Name);
            if (e is MemberExpression { Expression: var o, Member: var member } read && o == x)
                return Stored(member)
                    ? new Field(member.Name, Underlying(read.Type), typeof(SPOLiteObject).IsAssignableFrom(read.Type), member)
                    : throw SpoQueryNotSupportedException.ForOperator(member.Name);
            return PathOf(e);
        }

        // x.Customer.Country.Name (card P1.F18.2): a field read through up to three references, named with its path; x.A.B.Id is A's
        // column B. Whether each step is a stored reference with a target is checked against the model when the filter is rendered.
        private Field? PathOf(Expression e)
        {
            if (e is not MemberExpression { Member: var last, Expression: { } owner } read)
                return null;
            var names = new List<string>();
            var references = new List<MemberInfo>();
            var reached = false;
            for (var at = owner; at is MemberExpression { Member: var reference, Expression: { } next } step && typeof(SPOLiteObject).IsAssignableFrom(step.Type); at = next)
            {
                names.Insert(0, reference.Name);
                references.Add(reference);
                if (next == x)
                {
                    reached = true;
                    break;
                }
            }
            // A chain that does not start at the parameter is a captured value (other.Id of an object the caller holds), read as a value
            // (card P1.F26.24b); only a path from the parameter must be stored references.
            if (!reached)
                return null;
            if (references.Exists(r => !Stored(r)))
                throw SpoQueryNotSupportedException.ForOperator(last.Name);
            if (last.Name == "Id")
                return names.Count - 1 > ReferencePaths.MaxDepth ? throw SpoQueryNotSupportedException.ForOperator(names[^1])
                    : new Field(string.Join('.', names), Underlying(read.Type), false);
            if (!Stored(last) || names.Count > ReferencePaths.MaxDepth)
                throw SpoQueryNotSupportedException.ForOperator(last.Name);
            return new Field(string.Join('.', names) + "." + last.Name, Underlying(read.Type), typeof(SPOLiteObject).IsAssignableFrom(read.Type), last);
        }

        private static Expression Strip(Expression e)
        {
            while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
                e = u.Operand;
            if (e is MemberExpression { Member.Name: "Value", Expression: { } inner } && Nullable.GetUnderlyingType(inner.Type) is not null)
                e = inner;
            return e;
        }

        private static bool Stored(MemberInfo member) => member is PropertyInfo property && FilterFields.Stored(property);


        private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        /// <summary>The context value a marker of <see cref="SpoFilterContext"/> names, or null when <paramref name="e"/> is not one.</summary>
        private SpoFilterContextValue? ContextOf(Expression e)
        {
            e = Strip(e);
            if (e is MemberExpression { Expression: null, Member: PropertyInfo property } && property.DeclaringType == typeof(SpoFilterContext))
            {
                return property.Name switch
                {
                    nameof(SpoFilterContext.UserId) => new(SpoFilterContextKind.UserId, typeof(string)),
                    // Card P1.F14.2: the user's Guid key is the reserved item of a context sealed for built-in users; it reads null in any other.
                    nameof(SpoFilterContext.UserKey) => new(SpoFilterContextKind.Item, typeof(Guid), SpoExecutionContext.UserKeyItem),
                    nameof(SpoFilterContext.TenantId) => new(SpoFilterContextKind.TenantId, typeof(Guid)),
                    nameof(SpoFilterContext.CurrentCompanyId) => new(SpoFilterContextKind.CurrentCompanyId, typeof(Guid)),
                    nameof(SpoFilterContext.ActiveCompanyIds) => new(SpoFilterContextKind.ActiveCompanyIds, typeof(Guid)),
                    nameof(SpoFilterContext.Roles) => new(SpoFilterContextKind.Roles, typeof(string)),
                    _ => throw SpoQueryNotSupportedException.ForOperator(property.Name),
                };
            }
            if (e is MethodCallExpression { Object: null, Method: { Name: nameof(SpoFilterContext.Item), IsGenericMethod: true } method } call
                && method.DeclaringType == typeof(SpoFilterContext))
            {
                var key = call.Arguments[0];
                if (QueryTranslator.Uses(key, x) || HasMarker(key) || QueryTranslator.Evaluate(key) is not string name)
                    throw SpoQueryNotSupportedException.ForOperator(nameof(SpoFilterContext.Item));
                return new(SpoFilterContextKind.Item, Underlying(method.GetGenericArguments()[0]), name);
            }
            return null;
        }

        private static bool HasMarker(Expression e)
        {
            var finder = new MarkerFinder();
            finder.Visit(e);
            return finder.Found;
        }

        private static SpoQueryNotSupportedException Unsupported(Expression e) => e switch
        {
            MethodCallExpression call => SpoQueryNotSupportedException.ForOperator(call.Method.Name),
            MemberExpression member => SpoQueryNotSupportedException.ForOperator(member.Member.Name),
            _ => SpoQueryNotSupportedException.ForOperator(e.NodeType.ToString()),
        };
    }

    /// <summary>The downcasts of the lambda's parameter in an expression (card P1.F18.25): the classes below it that it is cast to, and the first member read through one.</summary>
    private sealed class Downcasts : ExpressionVisitor
    {
        private readonly ParameterExpression x;
        private readonly List<Type> types = [];
        private string? member;

        private Downcasts(ParameterExpression x) => this.x = x;

        public static bool Any(Expression e, ParameterExpression x) => Of(e, x).Types.Count > 0;

        public static (IReadOnlyList<Type> Types, string? Member) Of(Expression e, ParameterExpression x)
        {
            var finder = new Downcasts(x);
            finder.Visit(e);
            return (finder.types, finder.member);
        }

        private bool IsDowncast(Expression e) => e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var operand } u
            && operand == x && u.Type != x.Type && !u.Type.IsAssignableFrom(x.Type);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is { } owner && IsDowncast(owner))
                member ??= node.Member.Name;
            return base.VisitMember(node);
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (IsDowncast(node) && !types.Contains(node.Type))
                types.Add(node.Type);
            return base.VisitUnary(node);
        }
    }

    /// <summary>Puts the subtype's parameter in place of the lambda's parameter and of its casts to the subtype (card P1.F18.25).</summary>
    private sealed class AsSubtype(ParameterExpression x, ParameterExpression y) : ExpressionVisitor
    {
        protected override Expression VisitUnary(UnaryExpression node) =>
            node is { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var operand } && operand == x && node.Type == y.Type
                ? y
                : base.VisitUnary(node);

        protected override Expression VisitParameter(ParameterExpression node) => node == x ? y : node;
    }

    private sealed class MarkerFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            Found |= node.Member.DeclaringType == typeof(SpoFilterContext);
            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Found |= node.Method.DeclaringType == typeof(SpoFilterContext);
            return base.VisitMethodCall(node);
        }
    }
}
