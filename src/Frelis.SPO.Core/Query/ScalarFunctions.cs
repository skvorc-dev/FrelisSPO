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
