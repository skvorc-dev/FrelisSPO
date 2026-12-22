using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>Records the bound members and positions in a projection, group key or grouped aggregate selector.</summary>
internal static class PlanSelectorShape
{
    internal static bool Scan(LambdaExpression lambda, EntityInfo info, FindShape shape, List<object?>? operands, bool grouped, bool predicate = false)
    {
        if (operands is not null && !QueryTranslator.Uses(lambda.Body, lambda.Parameters[0]))
            return false;
        List<ParameterExpression> parameters = [];
        var computedProjection = false;
        return WalkLambda(lambda);

        bool WalkLambda(LambdaExpression expression)
        {
            if (expression.Parameters.Count != 1)
                return false;
            var parameter = expression.Parameters[0];
            parameters.Add(parameter);
            shape.Mark("(" + Id(parameter.Type) + ";");
            var described = Walk(expression.Body);
            parameters.RemoveAt(parameters.Count - 1);
            shape.Mark(")");
            return described;
        }

        bool Walk(Expression expression, bool arithmeticOperand = false)
        {
            if (operands is not null && (predicate ? IsPredicateOperand(expression)
                : arithmeticOperand && ProjectionShape.IsLiftedInteger(expression)))
            {
                if (!shape.Tape.TryScan(expression, out var value))
                    return false;
                shape.Mark((predicate && value is null ? "VN:" : "V:") + Id(expression.Type) + ";");
                operands.Add(value);
                return true;
            }

            switch (expression)
            {
                case ParameterExpression parameter when parameters.IndexOf(parameter) is >= 0 and var position:
                    shape.Mark("P:" + position + ";");
                    return true;
                case MemberExpression { Expression: { } owner } member:
                    // Entity operands must be mapped. Group keys and group-result members bind in the grouped translator.
                    var entity = parameters[^1];
                    if (!typeof(SPOLiteObject).IsAssignableFrom(entity.Type))
                        return Member(member.Member) && Walk(owner);
                    if (shape.ColumnOf(member, entity, info) is not { } column || !Member(member.Member))
                        return false;
                    shape.Mark(column.Key.Length + ":" + column.Key);
                    return true;
                case BinaryExpression binary when !grouped && operands is not null
                    && (binary.Type == typeof(int) || binary.Type == typeof(long))
                    // The translator folds a closed arithmetic operand as one value. Never scan its individual
                    // captured members: that would call a getter again during the actual translation.
                    && (ReferenceEquals(binary, lambda.Body) || QueryTranslator.Uses(binary, parameters[^1]))
                    && ScalarFunctions.ArithmeticOperator(binary.NodeType) is
                        SpoArithmeticOperator.Add or SpoArithmeticOperator.Subtract or SpoArithmeticOperator.Multiply:
                    // The translator deduplicates identical SQL expressions. A single computed output keeps its SQL
                    // column layout independent of whether two operands happen to be equal on this call.
                    if (!arithmeticOperand && computedProjection)
                        return false;
                    computedProjection = true;
                    shape.Mark("X:" + (int)binary.NodeType + ":" + Id(binary.Type) + ";");
                    return Walk(binary.Left, arithmeticOperand: true) && Walk(binary.Right, arithmeticOperand: true);
                case BinaryExpression binary when predicate && binary.NodeType is ExpressionType.AndAlso or ExpressionType.And
                    or ExpressionType.OrElse or ExpressionType.Or or ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
                    or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual:
                    shape.Mark("B:" + (int)binary.NodeType + ";");
                    return Walk(binary.Left) && Walk(binary.Right);
                case UnaryExpression { NodeType: ExpressionType.Not } unary when predicate:
                    shape.Mark("!");
                    return Walk(unary.Operand);
                case UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
                    when Nullable.GetUnderlyingType(expression.Type) == operand.Type:
                    shape.Mark("N:" + Id(expression.Type) + ";");
                    return Walk(operand);
                case UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand }
                    when grouped && expression.Type.IsAssignableFrom(operand.Type):
                    shape.Mark("U:" + Id(expression.Type) + ";");
                    return Walk(operand);
                case UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression quoted } when grouped:
                    return WalkLambda(quoted);
                case NewExpression created:
                    return Constructor(created);
                case MemberInitExpression initialized:
                    if (!Constructor(initialized.NewExpression))
                        return false;
                    shape.Mark("I:" + initialized.Bindings.Count + ";");
                    foreach (var binding in initialized.Bindings)
                        if (binding is not MemberAssignment assignment || !Member(assignment.Member) || !Walk(assignment.Expression))
                            return false;
                    return true;
                case MethodCallExpression { Method.DeclaringType: var owner } call when grouped && owner == typeof(Enumerable)
                    && call.Method.Name is nameof(Enumerable.Count) or nameof(Enumerable.LongCount) or nameof(Enumerable.Sum)
                        or nameof(Enumerable.Min) or nameof(Enumerable.Max) or nameof(Enumerable.Average):
                    return Member(call.Method) && Arguments(call.Arguments);
                case LambdaExpression nested when grouped:
                    return WalkLambda(nested);
                default:
                    return false;
            }
        }

        bool Constructor(NewExpression expression)
        {
            if (expression.Constructor is not { } ctor || !Member(ctor) || !Arguments(expression.Arguments))
                return false;
            shape.Mark("M:" + (expression.Members?.Count ?? -1) + ";");
            if (expression.Members is { } members)
                foreach (var member in members)
                    if (!Member(member))
                        return false;
            return true;
        }

        bool Arguments(IReadOnlyList<Expression> arguments)
        {
            shape.Mark("A:" + arguments.Count + ";");
            foreach (var argument in arguments)
                if (!Walk(argument))
                    return false;
            return true;
        }

        bool Member(MemberInfo member)
        {
            if (member.DeclaringType is not { } declaring || member.Module.Assembly.IsDynamic)
                return false;
            int token;
            try
            {
                token = member.MetadataToken;
            }
            catch (Exception failure) when (failure is InvalidOperationException or NotSupportedException)
            {
                return false; // Some runtime metadata representations cannot supply a stable token.
            }
            if (token == 0)
                return false;
            shape.Mark("m:" + Id(declaring) + ";" + token + ";");
            if (member is MethodInfo { IsGenericMethod: true } method)
                foreach (var argument in method.GetGenericArguments())
                    shape.Mark(Id(argument) + ";");
            return true;
        }
    }

    private static bool IsPredicateOperand(Expression expression)
    {
        var type = Nullable.GetUnderlyingType(expression.Type) ?? expression.Type;
        if (Type.GetTypeCode(type) == TypeCode.Object && type != typeof(Guid) && type != typeof(DateOnly)
            && type != typeof(TimeOnly) && type != typeof(DateTimeOffset) && type != typeof(TimeSpan))
            return false;
        while (expression is MemberExpression { Expression: { } owner })
            expression = owner;
        return expression is ConstantExpression;
    }

    // Exact type identity for a cache that lives only in this process, including generic arguments and the load context.
    private static string Id(Type type) => type.TypeHandle.Value.ToString("X");
}
