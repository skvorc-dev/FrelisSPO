using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>A projection reader and its value-free select expressions. The per-call operand array binds the selected values.</summary>
internal sealed class ProjectionPlan
{
    private readonly Func<IReadOnlyList<object?>, Projection> bind;

    private ProjectionPlan(Func<IReadOnlyList<object?>, Projection> bind) => this.bind = bind;

    public Projection Bind(IReadOnlyList<object?> operands) => bind(operands);

    public static ProjectionPlan? TryCreate(Projection projection, IReadOnlyList<object?> operands)
    {
        if (projection.Expressions is not { } expressions)
            return operands.Count == 0 ? new ProjectionPlan(_ => projection) : null;

        var index = 0;
        var templateExpressions = new SpoValueExpression?[expressions.Count];
        for (var i = 0; i < expressions.Count; i++)
            if (expressions[i] is { } expression && (templateExpressions[i] = Strip(expression, operands, ref index)) is null)
                return null;
        if (index != operands.Count)
            return null;

        return ForExpressions(projection.WithExpressions(templateExpressions), templateExpressions);
    }

    private static ProjectionPlan ForExpressions(Projection template, SpoValueExpression?[] expressions) => new(operands =>
    {
        var index = 0;
        var rebound = new SpoValueExpression?[expressions.Length];
        for (var i = 0; i < expressions.Length; i++)
            if (expressions[i] is { } expression)
                rebound[i] = BindExpression(expression, operands, ref index);
        return template.WithExpressions(rebound);
    });

    private static SpoValueExpression? Strip(SpoValueExpression expression, IReadOnlyList<object?> operands, ref int index)
    {
        switch (expression)
        {
            case SpoColumnValueExpression:
                return expression;
            case SpoConstantValueExpression constant when (constant.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64)
                && index < operands.Count && Equals(operands[index], constant.Value):
                index++;
                return constant with { Value = null };
            case SpoArithmeticValueExpression arithmetic when (arithmetic.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64)
                && arithmetic.Operator is SpoArithmeticOperator.Add or SpoArithmeticOperator.Subtract or SpoArithmeticOperator.Multiply:
                var left = Strip(arithmetic.Left, operands, ref index);
                var right = Strip(arithmetic.Right, operands, ref index);
                return left is not null && right is not null ? arithmetic with { Left = left, Right = right } : null;
            default:
                return null;
        }
    }

    private static SpoValueExpression BindExpression(SpoValueExpression expression, IReadOnlyList<object?> operands, ref int index) => expression switch
    {
        SpoConstantValueExpression literal => literal with { Value = operands[index++] },
        SpoArithmeticValueExpression arithmetic => arithmetic with
        {
            Left = BindExpression(arithmetic.Left, operands, ref index),
            Right = BindExpression(arithmetic.Right, operands, ref index),
        },
        _ => expression,
    };
}
