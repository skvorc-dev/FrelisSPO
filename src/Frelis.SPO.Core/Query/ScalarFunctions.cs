using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>The closed set of CLR members translated as built-in scalar functions.</summary>
internal static class ScalarFunctions
{
    internal const int MaxChainLength = 8;

    internal static bool TryParse(string? name, out SpoScalarFunction function) =>
        Enum.TryParse(name, out function) && Enum.IsDefined(function) && function.ToString() == name;

    internal static bool TryParseArithmetic(string? name, out SpoArithmeticOperator op) =>
        Enum.TryParse(name, out op) && Enum.IsDefined(op) && op.ToString() == name;

    internal static bool IsNumeric(SpoStorageType type) =>
        type is SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double or SpoStorageType.Decimal;

    internal static SpoStorageType? Promote(SpoStorageType left, SpoStorageType right)
    {
        if (!IsNumeric(left) || !IsNumeric(right))
            return null;
        if (left == right)
            return left;
        if (left == SpoStorageType.Decimal || right == SpoStorageType.Decimal)
            return left == SpoStorageType.Double || right == SpoStorageType.Double ? null : SpoStorageType.Decimal;
        if (left == SpoStorageType.Double || right == SpoStorageType.Double)
            return SpoStorageType.Double;
        return SpoStorageType.Int64;
    }

    internal static SpoArithmeticOperator? ArithmeticOperator(ExpressionType type) => type switch
    {
        ExpressionType.Add => SpoArithmeticOperator.Add,
        ExpressionType.Subtract => SpoArithmeticOperator.Subtract,
        ExpressionType.Multiply => SpoArithmeticOperator.Multiply,
        ExpressionType.Divide => SpoArithmeticOperator.Divide,
        ExpressionType.Modulo => SpoArithmeticOperator.Remainder,
        _ => null,
    };

    internal static bool IsNumeric(Type type)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        return plain == typeof(int) || plain == typeof(long) || plain == typeof(double) || plain == typeof(decimal);
    }

    internal static void RequireArithmeticConversions(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
        {
            var operand = conversion.Operand;
            if (!IsNumeric(operand.Type) || !IsNumeric(conversion.Type))
                throw SpoQueryNotSupportedException.ForOperator(conversion.NodeType.ToString());
            var target = QueryTranslator.StorageTypeOf(conversion.Type);
            if (Promote(QueryTranslator.StorageTypeOf(operand.Type), target) != target)
                throw SpoQueryNotSupportedException.ForOperator(conversion.NodeType.ToString());
            expression = operand;
        }
    }

    internal static (SpoScalarFunction Function, Expression Operand)? FromExpression(Expression expression)
    {
        if (expression is MethodCallExpression { Object: { } operand, Arguments.Count: 0 } call
            && call.Method.DeclaringType == typeof(string))
        {
            return call.Method.Name switch
            {
                nameof(string.ToUpper) or nameof(string.ToUpperInvariant) => (SpoScalarFunction.ToUpper, operand),
                nameof(string.ToLower) or nameof(string.ToLowerInvariant) => (SpoScalarFunction.ToLower, operand),
                nameof(string.Trim) => (SpoScalarFunction.Trim, operand),
                _ => null,
            };
        }

        if (expression is not MemberExpression { Expression: { } owner } member)
            return null;

        var type = member.Member.DeclaringType;
        return member.Member.Name switch
        {
            nameof(string.Length) when type == typeof(string) => (SpoScalarFunction.Length, owner),
            nameof(DateTime.Year) when type == typeof(DateTime) || type == typeof(DateOnly) => (SpoScalarFunction.Year, owner),
            nameof(DateTime.Month) when type == typeof(DateTime) || type == typeof(DateOnly) => (SpoScalarFunction.Month, owner),
            nameof(DateTime.Day) when type == typeof(DateTime) || type == typeof(DateOnly) => (SpoScalarFunction.Day, owner),
            nameof(DateTime.Hour) when type == typeof(DateTime) || type == typeof(TimeOnly) => (SpoScalarFunction.Hour, owner),
            nameof(DateTime.Minute) when type == typeof(DateTime) || type == typeof(TimeOnly) => (SpoScalarFunction.Minute, owner),
            nameof(DateTime.Second) when type == typeof(DateTime) || type == typeof(TimeOnly) => (SpoScalarFunction.Second, owner),
            nameof(DateTime.Date) when type == typeof(DateTime) => (SpoScalarFunction.Date, owner),
            _ => null,
        };
    }

    internal static SpoStorageType? ResultType(SpoScalarFunction function, SpoStorageType input) => function switch
    {
        SpoScalarFunction.ToUpper or SpoScalarFunction.ToLower or SpoScalarFunction.Trim when input == SpoStorageType.String => SpoStorageType.String,
        SpoScalarFunction.Length when input == SpoStorageType.String => SpoStorageType.Int32,
        SpoScalarFunction.Year or SpoScalarFunction.Month or SpoScalarFunction.Day when input is SpoStorageType.DateTime or SpoStorageType.DateOnly => SpoStorageType.Int32,
        SpoScalarFunction.Hour or SpoScalarFunction.Minute or SpoScalarFunction.Second when input is SpoStorageType.DateTime or SpoStorageType.TimeOnly => SpoStorageType.Int32,
        SpoScalarFunction.Date when input == SpoStorageType.DateTime => SpoStorageType.DateTime,
        _ => null,
    };
}
