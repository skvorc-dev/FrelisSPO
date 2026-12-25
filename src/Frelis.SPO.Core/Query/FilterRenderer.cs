using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>Turns a <see cref="SpoFilter"/> into the neutral <see cref="SpoPredicate"/> the SQL renderer takes (card P1.F10.6a, D-46, D-88).</summary>
/// <remarks>
/// Columns come from the entity's metadata only, and every value, context values included, becomes a predicate value, which the SQL
/// renderer sends as a parameter; an item key is never rendered. The rules that keep SQL and memory equal (P1.F10.6b): strings ordinal,
/// a column whose stored form does not compare exactly on the provider is refused naming the provider (decimal text on SQLite), an enum
/// stored as text takes only <c>==</c> and <c>!=</c>, a <see cref="DateTime"/> context value is UTC (local converted, unspecified refused),
/// a null context value is a null check, an empty set is false. The caller checks that the filter belongs to the entity: fields are
/// matched by name. Anything that cannot be rendered fails with SPO1013 and nothing is evaluated in memory.
/// </remarks>
internal static class FilterRenderer
{
    /// <summary>Renders <paramref name="filter"/> for <paramref name="info"/> with the values of <paramref name="context"/>.</summary>
    /// <param name="filter">The filter.</param>
    /// <param name="info">The entity whose table the predicate reads.</param>
    /// <param name="context">The ObjectSpace's execution context; null reads every context value as null and every set as empty.</param>
    /// <param name="dialect">The provider's dialect, for what its stored forms can compare; null for the provider-neutral rules.</param>
    /// <param name="provider">The provider's name, for the message of a refused column.</param>
    /// <param name="slots">
    /// When given, every constant the predicate takes is recorded with its node, in the order <see cref="Scan"/> reads them, so the
    /// predicate can serve as a cached plan (card P1.F18.5b).
    /// </param>
    /// <param name="hasher">Hashes the constant of an equality on a searchable protected field (card P1.F16.5); without it such a field is SPO1013.</param>
    /// <remarks>A field of a reference path (<c>Customer.Name</c>, card P1.F18.2) needs <paramref name="joins"/>, where its joins are added,
    /// and <paramref name="findEntity"/>; without them (a predicate on its own, as FindObject reads it) a path is SPO1013. In a
    /// <paramref name="rowFilter"/>, a filter that decides which rows a context sees, it is SPO1649, which names it.</remarks>
    public static SpoPredicate Render(SpoFilter filter, EntityInfo info, ISpoExecutionContext? context, ISqlDialect? dialect, string provider,
        List<FindSlot>? slots = null, List<Abstractions.Query.SpoReferenceJoin>? joins = null, Func<Type, EntityInfo?>? findEntity = null,
        ISearchHasher? hasher = null, bool rowFilter = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(info);
        return new Renderer(info, context, dialect, provider, slots, joins, findEntity, hasher) { RowFilter = rowFilter }.Node(filter.Root);
    }

    internal static SpoValueExpression BindComputed(SpoValueExpression expression, EntityInfo info, ISqlDialect? dialect, string provider,
        Func<Type, EntityInfo?>? findEntity = null) =>
        expression is SpoCollectionValueExpression total
            ? CollectionConditions.BindValue(info, total, findEntity, dialect)
            : new Renderer(info, null, dialect, provider, null, null, null).ScalarOperand(expression);

    internal static RegisteredQueryFunctionExpression BindChildAggregate(SpoRegisteredFunctionOperand aggregate, EntityInfo child) =>
        new Renderer(child, null, null, "", null, null, null).BindRegistered(aggregate, SpoQueryFunctionKind.Aggregate);

    /// <summary>The structural key and the values in binding order for a filter that can use a cached plan.</summary>
    internal static (string Key, List<object?> Values)? Scan(SpoFilter filter, EntityInfo info, ISqlDialect? dialect, Func<Type, EntityInfo?> findEntity, bool allowReferences = true)
    {
        var key = new StringBuilder();
        var values = new List<object?>();
        return Collect(filter.Root) ? (key.ToString(), values) : null;

        bool Collect(SpoFilterNode node)
        {
            switch (node)
            {
                case SpoFilterAnd andNode:
                    key.Append('&');
                    return Collect(andNode.Left) && Collect(andNode.Right);
                case SpoFilterOr orNode:
                    key.Append('|');
                    return Collect(orNode.Left) && Collect(orNode.Right);
                case SpoFilterNot notNode:
                    key.Append('!');
                    return Collect(notNode.Operand);
                case SpoFilterComparison { Value: SpoFilterLiteral literal } comparison when Field(comparison.Field) is { } compared
                    && !NumericComparisons.NeedsRewrite(NumericComparisons.IntegerType(compared, isEnum: false), literal.Value):
                    key.Append('C').Append((int)comparison.Operator).Append(';');
                    Value(literal.Value);
                    return true;
                case SpoFilterStringMatch { Text: SpoFilterLiteral { Value: string text } } match when Field(match.Field) is not null:
                    key.Append('S').Append((int)match.Kind).Append(';');
                    Value(text);
                    return true;
                case SpoFilterIn { Set: SpoFilterLiteralSet set } membership when Field(membership.Field) is { } column
                    && !NumericComparisons.NeedsMembershipRewrite(NumericComparisons.IntegerType(column, isEnum: false), set.Values):
                    key.Append('I').Append(KeyListBuckets.Shape(dialect, column, set.Values.Count)).Append(';');
                    if (set.Values.Count > 0)
                    {
                        Atom(set.Values[0].GetType().FullName ?? "");
                        values.Add(set.Values);
                    }
                    return true;
                case SpoFilterNullCheck check when Field(check.Field) is not null:
                    key.Append(check.IsNull ? "N1;" : "N0;");
                    return true;
                case SpoFilterColumnComparison comparison when Field(comparison.Field) is not null && Field(comparison.Other) is not null:
                    key.Append('D').Append((int)comparison.Operator).Append(';');
                    return true;
                case SpoFilterConstant constant:
                    key.Append(constant.Value ? "B1;" : "B0;");
                    return true;
                default:
                    return false; // Context values, aliases and other operations need their ordinary binding path.
            }
        }

        SchemaColumn? Field(string name)
        {
            var index = info.FindColumn(name);
            if (index >= 0)
            {
                if (info.IsProtectedColumn(index))
                    return null;
                Atom(name);
                return info.Table.Columns[index];
            }
            if (!allowReferences || name.LastIndexOf('.') is not (> 0 and var dot))
                return null;
            try
            {
                List<SpoReferenceJoin> joins = [];
                var (column, _) = ReferencePaths.Resolve(info, name[..dot].Split('.'), name[(dot + 1)..], findEntity, joins);
                Atom(name);
                key.Append(joins.Count).Append(';');
                foreach (var join in joins)
                    Atom((join.HierarchyTarget ?? join.Table).Name);
                return column;
            }
            catch (SpoQueryNotSupportedException)
            {
                return null;
            }
        }

        void Value(object value)
        {
            Atom(value.GetType().FullName ?? "");
            values.Add(value);
        }

        void Atom(string text) => key.Append(text.Length).Append(':').Append(text);
    }

    private sealed class Renderer(EntityInfo info, ISpoExecutionContext? context, ISqlDialect? dialect, string provider, List<FindSlot>? slots,
        List<Abstractions.Query.SpoReferenceJoin>? joins, Func<Type, EntityInfo?>? findEntity, ISearchHasher? hasher = null)
    {
        public bool RowFilter { get; init; }

        public SpoPredicate Node(SpoFilterNode node) => node switch
        {
            SpoFilterConstant c => new SpoConstantPredicate(c.Value),
            SpoFilterAnd a => new SpoAndPredicate(Node(a.Left), Node(a.Right)),
            SpoFilterOr o => new SpoOrPredicate(Node(o.Left), Node(o.Right)),
            SpoFilterNot n => new SpoNotPredicate(Node(n.Operand)),
            SpoFilterNullCheck n => NullCheck(n),
            SpoFilterAlias a => Alias(a),
            SpoFilterComparison c => Comparison(c),
            SpoFilterScalarComparison c => ScalarComparison(c),
            SpoFilterColumnComparison c => ColumnComparison(c),
            SpoFilterStringMatch s => StringMatch(s),
            SpoFilterIn i => Membership(i),
            SpoFilterCollection c => Collection(c),
            SpoFilterSubtype t => Subtype(t),
            SpoFilterCompanyIn c => CompanyIn(c),
            SpoFilterContextNullCheck n => new SpoConstantPredicate(Read(n.Value) is null == n.IsNull),
            SpoFilterContextContains c => new SpoConstantPredicate(c.Set.Kind switch
            {
                SpoFilterContextKind.ActiveCompanyIds => c.Item is Guid company && (context?.ActiveCompanyIds.Contains(company) ?? false),
                _ => c.Item is string role && (context?.Roles.Contains(role) ?? false),
            }),
            _ => throw new ArgumentException(node.GetType().Name, nameof(node)),
        };

        // Card P1.F5e.5: the alias's expression, as the filter builder reads a lambda, rendered with the rules of every other node (field access, tenant and
        // the read filter apply to its inputs as to the fields themselves); what cannot be rendered is SPO1458, never a calculation in memory.
        private SpoPredicate Alias(SpoFilterAlias node)
        {
            if (slots is not null)
                throw SpoQueryNotSupportedException.ForOperator(node.Name); // a FindObject plan records its constants by node; an alias has none of its own
            try
            {
                return Node(AliasNodes.Expand(info, node.Name));
            }
            catch (SpoQueryNotSupportedException failure)
            {
                throw new SpoObjectSpaceException(SpoObjectSpaceException.AliasNotTranslated, Resources.CoreMessages.QueryAliasNotTranslated(node.Name, failure.Message));
            }
        }

        // Card P1.F14.6: the hidden company column of the class's table, which no field names; typed Guid parameters, an empty set false (D-88).
        private SpoPredicate CompanyIn(SpoFilterCompanyIn node)
        {
            if (info.Table.CompanyColumn is not { } column || slots is not null)
                throw SpoQueryNotSupportedException.ForOperator("Company");
            return node.Companies.Count == 0
                ? new SpoConstantPredicate(false)
                : new SpoKeyInPredicate([column], [.. node.Companies.Select(static c => (IReadOnlyList<object>)[c])]);
        }

        // Card P1.F18.11: the same node the LINQ translator builds; the row scope scopes it. The child's fields are the child's own columns.
        private SpoPredicate Collection(SpoFilterCollection node)
        {
            if (slots is not null)
                throw SpoQueryNotSupportedException.ForOperator(node.Collection); // a FindObject plan has no form for children
            var collection = CollectionConditions.CollectionOf(info, node.Collection) ?? throw SpoQueryNotSupportedException.ForOperator(node.Collection);
            var child = CollectionConditions.ChildOf(collection, findEntity);
            if (node.AggregateField is { } field)
                return CollectionConditions.Aggregate(info, collection, child, node.Kind, field, node.CountOperator, node.AggregateLimit, dialect);
            var condition = node.Inner is null ? null
                : new Renderer(child, context, dialect, provider, null, null, findEntity, hasher) { RowFilter = RowFilter }.Node(node.Inner);
            if (node.Kind == SpoCollectionKind.All && condition is null)
                return new SpoConstantPredicate(true);
            return CollectionConditions.Create(info, collection, child, node.Kind, condition, node.CountOperator, node.CountValue);
        }

        // Card P1.F18.25: the subtype's condition over the subtype's own columns; the row scope turns the node into a probe of the subtype's read
        // with its scope, read filters and type condition (and refuses a node it did not scope). Never a plan: its predicate is not a slot list.
        private SpoPredicate Subtype(SpoFilterSubtype node)
        {
            if (slots is not null)
                throw SpoQueryNotSupportedException.ForOperator(node.Subtype.Name);
            var target = SubtypeConditions.TargetOf(info, node.Subtype, findEntity);
            SubtypeConditions.CheckInner(node.Inner);
            // No reference path inside: the probe has no joins of its own (SPO1013 naming the field, as without joins anywhere).
            var condition = node.Inner is null ? null : new Renderer(target, context, dialect, provider, null, null, null, hasher).Node(node.Inner);
            return new SpoSubtypePredicate(target.Metadata.ClrName, target.Table, info.Table.Columns[info.KeyColumns[0]].Name, condition);
        }

        // The protected column of a searchable field named on its own, or null (card P1.F16.5).
        private ProtectedColumn? Searchable(string field) =>
            info.FindColumn(field) is var index and >= 0 ? info.Protected.FirstOrDefault(c => c.Column == index && c.HashColumn is not null) : null;

        // The hash of a constant for an equality on a searchable field; null when the tenant has no search key yet. Refuses a context that cannot hash.
        private byte[]? Hash(ProtectedColumn searchable, object? value)
        {
            if (hasher is null || slots is not null || value is null)
                throw SpoQueryNotSupportedException.ForProtected(searchable.Property.ClrName);
            try
            {
                return hasher.Hash(info, searchable.Property.ClrName, value);
            }
            catch (ArgumentException)
            {
                throw SpoQueryNotSupportedException.ForProtected(searchable.Property.ClrName);
            }
        }

        private SpoPredicate SearchComparison(ProtectedColumn searchable, SpoFilterComparison comparison)
        {
            if (comparison.Operator is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
                throw SpoQueryNotSupportedException.ForProtected(comparison.Field);
            var equal = comparison.Operator == SpoComparisonOperator.Equal;
            var raw = comparison.Value switch
            {
                SpoFilterLiteral literal => literal.Value,
                SpoFilterContextValue named => FilterValues.Time(comparison.Field, Read(named)),
                _ => throw new ArgumentException(comparison.Value.GetType().Name, nameof(comparison)),
            };
            if (raw is null)
                return new SpoNullCheckPredicate(info.Table.Columns[searchable.Column].Name, equal);
            var hash = Hash(searchable, raw);
            return hash is null ? new SpoConstantPredicate(!equal)
                : new SpoComparisonPredicate(searchable.HashColumn!, equal ? SpoComparisonOperator.Equal : SpoComparisonOperator.NotEqual, hash);
        }

        private SpoPredicate SearchMembership(ProtectedColumn searchable, SpoFilterIn membership)
        {
            if (membership.Set is not SpoFilterLiteralSet set)
                throw SpoQueryNotSupportedException.ForProtected(membership.Field);
            var hashes = new List<IReadOnlyList<object>>();
            foreach (var value in set.Values)
                if (Hash(searchable, value) is { } hash)
                    hashes.Add([hash]);
            // An empty set, or no search key yet, matches nothing (D-88).
            return hashes.Count == 0 ? new SpoConstantPredicate(false) : new SpoKeyInPredicate([searchable.HashColumn!], hashes);
        }

        private SpoPredicate NullCheck(SpoFilterNullCheck node)
        {
            if (info.FindColumn(node.Field) < 0 && info.Alias(node.Field) is { } aliasTree)
                return new SpoExpressionNullCheckPredicate(QueryTranslator.ExpandValueAliasStatic(info, dialect, node.Field, aliasTree, findEntity), node.IsNull);
            return new SpoNullCheckPredicate(Searchable(node.Field) is { } nullable ? info.Table.Columns[nullable.Column].Name : Column(node.Field).Column.Name, node.IsNull);
        }

        private SpoPredicate Comparison(SpoFilterComparison comparison)
        {
            if (Searchable(comparison.Field) is { } searchable)
                return SearchComparison(searchable, comparison);
            if (info.FindColumn(comparison.Field) < 0 && info.Alias(comparison.Field) is { } aliasTree)
            {
                var expr = QueryTranslator.ExpandValueAliasStatic(info, dialect, comparison.Field, aliasTree, findEntity);
                var exprSchema = SqlRenderer.SchemaOfExpression(info.Table, expr);
                var opExpr = comparison.Operator;
                if (!QueryTranslator.CanCompare(dialect, exprSchema, opExpr))
                    throw SpoQueryNotSupportedException.ForProvider(comparison.Field, QueryTranslator.TypeName(exprSchema), provider);
                var rawExpr = comparison.Value switch
                {
                    SpoFilterLiteral literal => literal.Value,
                    SpoFilterContextValue named => FilterValues.Time(comparison.Field, Read(named)),
                    _ => throw new ArgumentException(comparison.Value.GetType().Name, nameof(comparison)),
                };
                var isEnumAlias = (Nullable.GetUnderlyingType(aliasTree.ReturnType) ?? aliasTree.ReturnType).IsEnum;
                var valExpr = QueryTranslator.ComparisonValue(exprSchema, isEnumAlias, rawExpr);
                if (valExpr is null)
                    return opExpr switch
                    {
                        SpoComparisonOperator.Equal => new SpoExpressionNullCheckPredicate(expr, true),
                        SpoComparisonOperator.NotEqual => new SpoExpressionNullCheckPredicate(expr, false),
                        _ => new SpoConstantPredicate(false),
                    };
                return new SpoExpressionComparisonPredicate(expr, opExpr, new SpoConstantValueExpression(valExpr, exprSchema.StorageType));
            }
            var (column, isEnum) = Column(comparison.Field);
            var op = comparison.Operator;
            if (!QueryTranslator.CanCompare(dialect, column, op))
                throw SpoQueryNotSupportedException.ForProvider(comparison.Field, QueryTranslator.TypeName(column), provider);
            // Text order is not the value order for any enum stored as text, so a filter keeps equality only (memory compares values).
            if (column.EnumFormat.IsText() && op is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
                throw SpoQueryNotSupportedException.ForColumn(comparison.Field, "enum");
            var raw = comparison.Value switch
            {
                SpoFilterLiteral literal => literal.Value,
                SpoFilterContextValue named => FilterValues.Time(comparison.Field, Read(named)),
                _ => throw new ArgumentException(comparison.Value.GetType().Name, nameof(comparison)),
            };
            if (NumericComparisons.Rewrite(column.Name, NumericComparisons.IntegerType(column, isEnum), op, raw) is { } rewritten)
                return NumericComparisons.Predicate(rewritten);
            var value = QueryTranslator.ComparisonValue(column, isEnum, raw);
            if (value is null)
                return op switch
                {
                    SpoComparisonOperator.Equal => new SpoNullCheckPredicate(column.Name, true),
                    SpoComparisonOperator.NotEqual => new SpoNullCheckPredicate(column.Name, false),
                    _ => new SpoConstantPredicate(false), // in C# an ordering comparison with null is false
                };
            var node = new SpoComparisonPredicate(column.Name, op, value);
            if (comparison.Value is SpoFilterLiteral)
                slots?.Add(new FindSlot(node, column, isEnum, raw));
            return node;
        }

        private SpoPredicate ScalarComparison(SpoFilterScalarComparison comparison)
        {
            if (slots is not null)
                throw SpoQueryNotSupportedException.ForOperator("scalar comparison");
            if (comparison.Left is SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered } leftAggregate)
                return RegisteredAggregateComparison(leftAggregate, comparison.Operator, comparison.Right);
            if (comparison.Right is SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered } rightAggregate)
                return RegisteredAggregateComparison(rightAggregate, FilterNodes.Reverse(comparison.Operator), comparison.Left);
            var left = comparison.Left is DeferredFilterOperand ? null : ScalarOperand(comparison.Left);
            var right = comparison.Right is DeferredFilterOperand ? null : ScalarOperand(comparison.Right);
            left ??= BindComparisonOperand(comparison.Left, right);
            right ??= BindComparisonOperand(comparison.Right, left);
            if ((left is RegisteredQueryFunctionExpression || right is RegisteredQueryFunctionExpression)
                && left.StorageType != right.StorageType)
                throw SpoQueryNotSupportedException.ForOperator(RegisteredScalar);
            var op = comparison.Operator;
            var equality = op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual;
            if (right is SpoConstantValueExpression { Value: null })
                return equality ? new SpoExpressionNullCheckPredicate(left, op == SpoComparisonOperator.Equal) : new SpoConstantPredicate(false);
            if (left is SpoConstantValueExpression { Value: null })
                return equality ? new SpoExpressionNullCheckPredicate(right, op == SpoComparisonOperator.Equal) : new SpoConstantPredicate(false);

            var leftColumn = SqlRenderer.SchemaOfExpression(info.Table, left);
            var rightColumn = SqlRenderer.SchemaOfExpression(info.Table, right);
            if (!QueryTranslator.CanCompare(dialect, leftColumn, op) || !QueryTranslator.CanCompare(dialect, rightColumn, op))
                throw SpoQueryNotSupportedException.ForProvider("scalar comparison", QueryTranslator.TypeName(leftColumn), provider);
            if (left is SpoConstantValueExpression l)
                left = l with { Value = QueryTranslator.ComparisonValue(rightColumn, isEnum: false, l.Value) };
            if (right is SpoConstantValueExpression r)
                right = r with { Value = QueryTranslator.ComparisonValue(leftColumn, isEnum: false, r.Value) };
            return new SpoExpressionComparisonPredicate(left, op, right);
        }

        public SpoValueExpression ScalarOperand(SpoValueExpression expression)
        {
            switch (expression)
            {
                case SpoColumnValueExpression field when info.FindColumn(field.Column) >= 0:
                {
                    var (column, isEnum) = Column(field.Column);
                    if (isEnum || column.StorageType != field.StorageType)
                        throw SpoQueryNotSupportedException.ForColumn(field.Column, QueryTranslator.TypeName(column));
                    return new SpoColumnValueExpression(column.Name, column.StorageType);
                }
                case SpoFunctionValueExpression function:
                    return function with { Operand = ScalarOperand(function.Operand) };
                case SpoRegisteredFunctionOperand registered:
                    return BindRegistered(registered);

                case SpoArithmeticValueExpression arithmetic:
                    return arithmetic with { Left = ScalarOperand(arithmetic.Left), Right = ScalarOperand(arithmetic.Right) };
                case SpoCoalesceValueExpression coalesce:
                    return coalesce with { Left = ScalarOperand(coalesce.Left), Right = ScalarOperand(coalesce.Right) };
                case SpoConstantValueExpression:
                    return expression;
                default:
                    throw SpoQueryNotSupportedException.ForOperator("scalar operand");
            }
        }

        private SpoPredicate RegisteredAggregateComparison(SpoCollectionValueExpression aggregate, SpoComparisonOperator op, SpoValueExpression limit)
        {
            var bound = CollectionConditions.BindValue(info, aggregate, findEntity, dialect);
            var binding = bound.Binding!; // Safe: a successfully bound child total has a child scope to apply.
            var registered = (RegisteredQueryFunctionExpression)binding.RegisteredAggregate!;
            var result = BindRegisteredOperand(limit, registered.Function.Registration.ResultType, allowNull: true, operation: RegisteredAggregate);
            if (result is not SpoConstantValueExpression constant)
                throw SpoQueryNotSupportedException.ForOperator(RegisteredAggregate);
            return CollectionConditions.CompareRegistered(bound, op, constant.Value, dialect);
        }

        private const string RegisteredScalar = "registered scalar function";
        private const string RegisteredAggregate = "registered child aggregate";

        public RegisteredQueryFunctionExpression BindRegistered(SpoRegisteredFunctionOperand registered, SpoQueryFunctionKind kind = SpoQueryFunctionKind.Scalar)
        {
            var operation = kind == SpoQueryFunctionKind.Scalar ? RegisteredScalar : RegisteredAggregate;
            if (!SpoQueryFunctionRegistration.IsLogicalName(registered.Name) || info.QueryFunctions is not { } functions
                || !functions.TryGetValue(registered.Name, out var function) || function.Registration.Kind != kind
                || function.Registration.OperandTypes.Count != registered.Operands.Count)
                throw SpoQueryNotSupportedException.ForOperator(operation);
            var result = QueryTranslator.StorageTypeOf(function.Registration.ResultType);
            if (registered.DeclaredType is { } declared && declared != result)
                throw SpoQueryNotSupportedException.ForOperator(operation);

            var operands = new SpoValueExpression[registered.Operands.Count];
            for (var i = 0; i < operands.Length; i++)
                operands[i] = BindRegisteredOperand(registered.Operands[i], function.Registration.OperandTypes[i], operation: operation);
            return new RegisteredQueryFunctionExpression(function, operands, result);
        }

        private SpoValueExpression BindComparisonOperand(SpoValueExpression operand, SpoValueExpression? other)
        {
            if (other is not RegisteredQueryFunctionExpression function)
                throw SpoQueryNotSupportedException.ForOperator(RegisteredScalar);
            return BindRegisteredOperand(operand, function.Function.Registration.ResultType, allowNull: true);
        }

        private SpoValueExpression BindRegisteredOperand(SpoValueExpression operand, Type expected, bool allowNull = false, string operation = RegisteredScalar)
        {
            var underlying = Nullable.GetUnderlyingType(expected);
            var scalarType = underlying ?? expected;
            var storage = QueryTranslator.StorageTypeOf(expected);
            if (operand is DeferredFilterOperand deferred)
            {
                if (deferred.Kind == SpoFilterTokenKind.Name)
                {
                    operand = new SpoColumnValueExpression(deferred.Text, storage);
                }
                else
                {
                    try
                    {
                        var token = new FilterToken(deferred.Kind, 0, deferred.Text,
                            deferred.Kind == SpoFilterTokenKind.Keyword ? deferred.Text : null);
                        var value = LiteralTyping.FromToken(new FilterField("", scalarType, false, null), token);
                        operand = new SpoConstantValueExpression(value, storage);
                    }
                    catch (SpoFilterSyntaxException)
                    {
                        throw SpoQueryNotSupportedException.ForOperator(operation);
                    }
                }
            }
            if (operand.StorageType != storage)
                throw SpoQueryNotSupportedException.ForOperator(operation);
            switch (operand)
            {
                case SpoColumnValueExpression field when info.FindColumn(field.Column) is var index && index >= 0:
                    var mapped = info.PropertyAt(index);
                    if (mapped.IsProtected)
                        throw SpoQueryNotSupportedException.ForProtected(mapped.ClrName);
                    if (mapped.ClrType != scalarType || mapped.ReferencedType is not null)
                        break;
                    return ScalarOperand(field);
                case SpoConstantValueExpression { Value: null } when allowNull || !expected.IsValueType || underlying is not null:
                case SpoConstantValueExpression { Value: { } value } when value.GetType() == scalarType:
                    return operand;
            }
            throw SpoQueryNotSupportedException.ForOperator(operation);
        }

        private SpoPredicate ColumnComparison(SpoFilterColumnComparison comparison)
        {
            var leftAlias = info.FindColumn(comparison.Field) < 0 ? info.Alias(comparison.Field) : null;
            var rightAlias = info.FindColumn(comparison.Other) < 0 ? info.Alias(comparison.Other) : null;
            if (leftAlias is not null || rightAlias is not null)
            {
                var leftExpr = leftAlias is not null
                    ? QueryTranslator.ExpandValueAliasStatic(info, dialect, comparison.Field, leftAlias, findEntity)
                    : new SpoColumnValueExpression(Column(comparison.Field).Column.Name, Column(comparison.Field).Column.StorageType);
                var rightExpr = rightAlias is not null
                    ? QueryTranslator.ExpandValueAliasStatic(info, dialect, comparison.Other, rightAlias, findEntity)
                    : new SpoColumnValueExpression(Column(comparison.Other).Column.Name, Column(comparison.Other).Column.StorageType);
                var ls = SqlRenderer.SchemaOfExpression(info.Table, leftExpr);
                var rs = SqlRenderer.SchemaOfExpression(info.Table, rightExpr);
                return new SpoExpressionComparisonPredicate(leftExpr, QueryTranslator.ColumnOperator(dialect, ls, rs, comparison.Operator), rightExpr);
            }
            var (left, _) = Column(comparison.Field);
            var (right, _) = Column(comparison.Other);
            return new SpoColumnComparisonPredicate(left.Name, QueryTranslator.ColumnOperator(dialect, left, right, comparison.Operator), right.Name);
        }

        private SpoPredicate StringMatch(SpoFilterStringMatch match)
        {
            var (column, _) = Column(match.Field);
            if (column.StorageType != SpoStorageType.String || column.EnumFormat.IsText())
                throw SpoQueryNotSupportedException.ForOperator(match.Kind.ToString());
            var text = match.Text switch
            {
                SpoFilterLiteral literal => literal.Value as string,
                SpoFilterContextValue value => Read(value) as string,
                _ => null,
            };
            // A missing context text matches nothing; .NET would throw for a null argument, and a filter never throws on a row.
            if (text is null)
                return new SpoConstantPredicate(false);
            var node = new SpoStringMatchPredicate(column.Name, match.Kind, text);
            if (match.Text is SpoFilterLiteral)
                slots?.Add(new FindSlot(node, column, false, text));
            return node;
        }

        private SpoPredicate Membership(SpoFilterIn membership)
        {
            if (Searchable(membership.Field) is { } searchable)
                return SearchMembership(searchable, membership);
            var (column, isEnum) = Column(membership.Field);
            Comparable(membership.Field, column);
            IReadOnlyList<object> values = membership.Set switch
            {
                SpoFilterLiteralSet set => set.Values,
                SpoFilterContextValue { Kind: SpoFilterContextKind.ActiveCompanyIds } => FilterValues.Set(context?.ActiveCompanyIds.Cast<object>() ?? []).Values,
                SpoFilterContextValue { Kind: SpoFilterContextKind.Roles } => FilterValues.Set((IEnumerable<object>?)context?.Roles ?? []).Values,
                _ => throw new ArgumentException(membership.Set.GetType().Name, nameof(membership)),
            };
            var integerType = NumericComparisons.IntegerType(column, isEnum);
            if (NumericComparisons.NeedsMembershipRewrite(integerType, values))
            {
                var exact = new List<object>();
                foreach (var value in values)
                    if (NumericComparisons.TryMember(column.Name, integerType, value, out var member))
                        exact.Add(member);
                if (exact.Count == 0)
                    return NumericComparisons.Predicate(NumericComparisons.Constant(column.Name, false));
                values = exact;
            }
            // An empty set is false, never IN () (D-88).
            if (values.Count == 0)
                return new SpoConstantPredicate(false);
            var keyIn = new SpoKeyInPredicate([column.Name],
                [.. values.Select(v => (IReadOnlyList<object>)[QueryTranslator.ComparisonValue(column, isEnum, v)!])]);
            if (membership.Set is SpoFilterLiteralSet literals)
                slots?.Add(new FindSlot(keyIn, column, isEnum, literals.Values));
            // IN on a null column is unknown in SQL; the explicit check keeps the result two-valued, also under NOT (D-46).
            return column.IsNullable ? new SpoAndPredicate(new SpoNullCheckPredicate(column.Name, false), keyIn) : keyIn;
        }

        private (SchemaColumn Column, bool IsEnum) Column(string field)
        {
            // A field without a column here (a switched-off system column, a field of another class) cannot be filtered.
            var index = info.FindColumn(field);
            if (index < 0 && joins is not null && field.LastIndexOf('.') is > 0 and var dot)
            {
                var (column, property) = ReferencePaths.Resolve(info, field[..dot].Split('.'), field[(dot + 1)..], findEntity, joins);
                return (column, property?.EnumUnderlyingType is not null);
            }
            if (index < 0 && RowFilter && field.IndexOf('.', StringComparison.Ordinal) is > 0 and var first
                && info.Metadata.Associations.Any(a => string.Equals(a.Name, field[..first], StringComparison.Ordinal)))
                throw new SpoModelException(SpoModelException.RowFilterPath, Resources.CoreMessages.ModelRowFilterPath(info.Metadata.ClrName, field));
            if (index < 0)
                throw SpoQueryNotSupportedException.ForOperator(field);
            // Only the null check, the equality and the membership of a searchable field are rendered, and they never come here (card P1.F16.5).
            if (info.IsProtectedColumn(index))
                throw SpoQueryNotSupportedException.ForProtected(field);
            return (info.Table.Columns[index], info.PropertyAt(index).EnumUnderlyingType is not null);
        }

        private void Comparable(string field, SchemaColumn column)
        {
            if (!(dialect?.IsComparable(column) ?? QueryTranslator.DefaultIsComparable(column)))
                throw SpoQueryNotSupportedException.ForProvider(field, QueryTranslator.TypeName(column), provider);
        }

        private object? Read(SpoFilterContextValue value)
        {
            if (context is null)
                return null;
            return value.Kind switch
            {
                SpoFilterContextKind.UserId => context.UserId,
                SpoFilterContextKind.TenantId => context.TenantId,
                SpoFilterContextKind.CurrentCompanyId => context.CurrentCompanyId,
                // A value of another type is "not there", as TryGetItem defines it. Safe: the builder gives every item value its key.
                SpoFilterContextKind.Item => context.TryGetItem<object>(value.Key!, out var item) && value.ValueType.IsInstanceOfType(item) ? item : null,
                _ => throw new ArgumentException(value.Kind.ToString(), nameof(value)),
            };
        }
    }
}
