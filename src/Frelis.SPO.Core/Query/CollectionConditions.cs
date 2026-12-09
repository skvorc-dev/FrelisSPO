using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using System.Linq.Expressions;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Builds the unscoped <see cref="SpoCollectionPredicate"/> of a condition over a collection (card P1.F18.11, D-165), for the LINQ translator
/// and the filter renderer alike, so both ask the same questions of the model.
/// </summary>
/// <remarks>
/// The child must be a plain class: a class of a hierarchy reads from several tables, and its rows cannot be probed here yet (SPO1013 naming
/// the collection). Soft-deleted children are never counted, as a collection load hides them. The row scope scopes the node.
/// </remarks>
internal static class CollectionConditions
{
    /// <summary>The deepest nesting of collection conditions: <c>Any</c> inside <c>Any</c>; one more is SPO1013.</summary>
    public const int MaxDepth = 2;

    /// <summary>The collection <paramref name="name"/> of <paramref name="owner"/> as an association, or null when it is no collection.</summary>
    public static AssociationMetadata? CollectionOf(EntityInfo owner, string name) =>
        owner.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Collection && a.Name == name);

    /// <summary>The child class of <paramref name="collection"/>, or SPO1013.</summary>
    public static EntityInfo ChildOf(AssociationMetadata collection, Func<Type, EntityInfo?>? find)
    {
        var child = find?.Invoke(collection.TargetClrType);
        if (child is null || child.Levels is not null || child.Table.ReadAs is not null || child.Table.Shape is not null || child.Table.TypeFilter is not null)
            throw SpoQueryNotSupportedException.ForOperator(collection.Name);
        return child;
    }

    /// <summary>The node for <paramref name="collection"/>; <paramref name="condition"/> is the inner condition over the child's columns, or null.</summary>
    public static SpoCollectionPredicate Create(EntityInfo owner, AssociationMetadata collection, EntityInfo child, SpoCollectionKind kind, SpoPredicate? condition,
        SpoComparisonOperator countOperator = SpoComparisonOperator.Equal, int countValue = 0)
    {
        string? childColumn = null;
        if (collection.ForeignKeyFieldNumbers.Count != 0)
        {
            var reference = child.Metadata.Properties.FirstOrDefault(p => p.Number == collection.ForeignKeyFieldNumbers[0]);
            var at = reference is null ? -1 : child.FindColumn(reference.ClrName);
            if (at < 0)
                throw SpoQueryNotSupportedException.ForOperator(collection.Name);
            childColumn = child.Table.Columns[at].Name;
        }
        // A soft-deleted child is no child, as in a collection load; the owner's IncludeDeleted() never reaches it.
        SpoPredicate? rows = child.HasSoftDelete
            ? child.DeletedRows(false)
            : null;
        return new SpoCollectionPredicate(kind, collection.Name, child.Table, childColumn, owner.Table.PrimaryKey[0], owner.Metadata.ClrName, condition, rows)
        {
            CountOperator = countOperator,
            CountValue = countValue,
        };
    }

    internal static bool IsAliasAggregate(Expression expression) =>
        expression is MethodCallExpression call && call.Method.DeclaringType == typeof(Enumerable)
        && ((call.Method.Name == nameof(Enumerable.Count) && call.Arguments.Count == 1)
            || (call.Method.Name == nameof(Enumerable.Sum) && call.Arguments.Count == 2));

    internal static SpoCollectionKind? AggregateKind(MethodCallExpression call) =>
        call.Method.DeclaringType == typeof(Enumerable) && call.Arguments.Count == 2 ? call.Method.Name switch
        {
            nameof(Enumerable.Sum) => SpoCollectionKind.Sum,
            nameof(Enumerable.Min) => SpoCollectionKind.Min,
            nameof(Enumerable.Max) => SpoCollectionKind.Max,
            _ => null,
        } : null;

    internal static string AggregateField(MethodCallExpression call)
    {
        if (call.Arguments[1] is not LambdaExpression { Parameters.Count: 1 } selector)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        var body = selector.Body;
        if (body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
            && Nullable.GetUnderlyingType(body.Type) == operand.Type)
            body = operand;
        if (body is not MemberExpression { Expression: { } owner, Member: System.Reflection.PropertyInfo property }
            || owner != selector.Parameters[0] || !FilterFields.Stored(property))
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        return property.Name;
    }

    internal static SpoCollectionPredicate Aggregate(EntityInfo owner, AssociationMetadata collection, EntityInfo child,
        SpoCollectionKind kind, string field, SpoComparisonOperator op, object? limit, ISqlDialect? dialect)
    {
        var index = child.FindColumn(field);
        if (index < 0)
            throw SpoQueryNotSupportedException.ForOperator(field);
        var property = child.PropertyAt(index);
        if (property.IsProtected)
            throw SpoQueryNotSupportedException.ForProtected(field);
        var column = child.Table.Columns[index];
        var terminal = kind switch
        {
            SpoCollectionKind.Sum => QueryTerminal.Sum,
            SpoCollectionKind.Min => QueryTerminal.Min,
            SpoCollectionKind.Max => QueryTerminal.Max,
            _ => throw SpoQueryNotSupportedException.ForOperator(kind.ToString()),
        };
        if (property.ReferencedType is not null || !QueryTranslator.Aggregatable(dialect, terminal, column, property))
            throw SpoQueryNotSupportedException.ForColumn(field, QueryTranslator.TypeName(column));
        return Create(owner, collection, child, kind, condition: null, op) with
        {
            AggregateColumn = column.Name,
            AggregateLimit = QueryTranslator.ComparisonValue(column, isEnum: false, FilterValues.Time(field, limit)),
        };
    }

    internal static SpoCollectionValueExpression? ValueOf(Expression expression, Func<MethodCallExpression, string?> collectionOf)
    {
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
            && Nullable.GetUnderlyingType(expression.Type) == operand.Type)
            expression = operand;
        if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Enumerable))
            return null;
        var kind = call.Method.Name == nameof(Enumerable.Count) && call.Arguments.Count == 1
            ? SpoCollectionKind.Count : AggregateKind(call);
        if (kind is not { } aggregate || collectionOf(call) is not { } collection)
            return null;
        var field = aggregate == SpoCollectionKind.Count ? null : AggregateField(call);
        return new SpoCollectionValueExpression(collection, aggregate, field, QueryTranslator.StorageTypeOf(call.Type));
    }

    internal static SpoCollectionValueExpression BindValue(EntityInfo owner, SpoCollectionValueExpression value,
        Func<Type, EntityInfo?>? findEntity, ISqlDialect? dialect)
    {
        var collection = CollectionOf(owner, value.Collection) ?? throw SpoQueryNotSupportedException.ForOperator(value.Collection);
        var child = ChildOf(collection, findEntity);
        if (value.Kind == SpoCollectionKind.Registered && value.RegisteredAggregate is { } registration)
        {
            var aggregateFunction = FilterRenderer.BindChildAggregate(registration, child);
            return value with
            {
                StorageType = aggregateFunction.StorageType,
                Binding = Create(owner, collection, child, SpoCollectionKind.Registered, condition: null) with
                {
                    RegisteredAggregate = aggregateFunction,
                },
                Result = SqlRenderer.SchemaOfExpression(child.Table, aggregateFunction),
            };
        }
        if (value.Kind == SpoCollectionKind.Count && value.Field is null)
        {
            return value with
            {
                Binding = Create(owner, collection, child, value.Kind, condition: null),
                Result = new SchemaColumn("__v", SpoStorageType.Int32, IsNullable: false),
            };
        }
        if (value.Field is not { } field)
            throw SpoQueryNotSupportedException.ForOperator(value.Collection);
        var aggregate = Aggregate(owner, collection, child, value.Kind, field, SpoComparisonOperator.Equal, limit: null, dialect);
        var source = child.Table.Columns.Single(c => c.Name == aggregate.AggregateColumn);
        if (source.StorageType != value.StorageType)
            throw SpoQueryNotSupportedException.ForOperator(value.Collection);
        return value with
        {
            Binding = aggregate,
            Result = source with { Name = "__v", IsNullable = value.Kind != SpoCollectionKind.Sum },
        };
    }

    internal static SpoCollectionPredicate CompareRegistered(SpoCollectionValueExpression aggregate, SpoComparisonOperator op,
        object? limit, ISqlDialect? dialect)
    {
        if (aggregate.Binding?.RegisteredAggregate is not RegisteredQueryFunctionExpression function || aggregate.Result is not { } result
            || !QueryTranslator.CanCompare(dialect, result, op)
            || limit is not null && limit.GetType() != (Nullable.GetUnderlyingType(function.Function.Registration.ResultType) ?? function.Function.Registration.ResultType))
            throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
        return aggregate.Binding with
        {
            CountOperator = op,
            AggregateLimit = QueryTranslator.ComparisonValue(result, isEnum: false, FilterValues.Time("registered child aggregate", limit)),
        };
    }

    /// <summary>Whether the predicate holds a collection condition anywhere.</summary>
    public static bool Contains(SpoPredicate? predicate) => predicate switch
    {
        SpoCollectionPredicate => true,
        SpoAndPredicate a => Contains(a.Left) || Contains(a.Right),
        SpoOrPredicate o => Contains(o.Left) || Contains(o.Right),
        SpoNotPredicate n => Contains(n.Operand),
        SpoExpressionComparisonPredicate comparison => ContainsValue(comparison.Left) || ContainsValue(comparison.Right),
        SpoExpressionNullCheckPredicate check => ContainsValue(check.Expression),
        _ => false,
    };

    internal static bool ContainsValue(SpoValueExpression? expression) => expression switch
    {
        SpoCollectionValueExpression => true,
        SpoArithmeticValueExpression arithmetic => ContainsValue(arithmetic.Left) || ContainsValue(arithmetic.Right),
        SpoCoalesceValueExpression coalesce => ContainsValue(coalesce.Left) || ContainsValue(coalesce.Right),
        SpoNegateValueExpression negate => ContainsValue(negate.Operand),
        SpoFunctionValueExpression function => ContainsValue(function.Operand),
        SpoConditionalValueExpression choice => Contains(choice.Condition) || ContainsValue(choice.WhenTrue) || ContainsValue(choice.WhenFalse),
        _ => false,
    };
}
