using System.Linq.Expressions;

namespace Frelis.SPO.Core.Query;

// Shared expression and offset rules. The two translators still enforce their own provider and wire capabilities.
internal static class TerminalOperands
{
    internal static string? Name(Expression expression) =>
        expression is MethodCallExpression { Method.DeclaringType: var declaring } call && declaring == typeof(Queryable)
            ? call.Method.Name
            : null;

    internal static (Expression Body, ParameterExpression Parameter) Predicate(MethodCallExpression call, LambdaExpression? projection)
    {
        if (call.Arguments.Count != 2)
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        if (call.Method.Name == nameof(Queryable.All))
        {
            if (call.Arguments[1] is not UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } all })
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            if (projection is null)
                return (Expression.Not(all.Body), all.Parameters[0]);
            var body = new ReplaceParameter(all.Parameters[0], projection.Body).Visit(all.Body);
            return (Expression.Not(body), projection.Parameters[0]);
        }

        // Contains over an entity uses its key via the ordinary entity equality translator. A scalar Select supplies its own operand.
        var parameter = projection?.Parameters[0] ?? Expression.Parameter(QueryTranslator.ElementTypeOf(call.Arguments[0]), "row");
        var operand = projection?.Body ?? parameter;
        try
        {
            return (Expression.Equal(operand, call.Arguments[1]), parameter);
        }
        catch (InvalidOperationException)
        {
            throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : node;
    }

    internal static LambdaExpression? ScalarProjection(Expression expression) =>
        expression is MethodCallExpression { Method.Name: nameof(Queryable.Select), Arguments.Count: 2 } select
            && select.Method.DeclaringType == typeof(Queryable)
            && select.Arguments[1] is UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } lambda }
            ? lambda
            : null;

    internal static (int Skip, int? Take) At(int skip, int? take, object? index, string name)
    {
        var offset = index switch
        {
            int value => value,
            Index { IsFromEnd: false } value => value.Value,
            _ => throw SpoQueryNotSupportedException.ForOperator(name),
        };
        if (offset < 0 || (take is { } limit && offset >= limit))
            return (skip, 0);
        return ((int)Math.Min(int.MaxValue, (long)skip + offset), take is { } max ? max - offset : null);
    }
}
