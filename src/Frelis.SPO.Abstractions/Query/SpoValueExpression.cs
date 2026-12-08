using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>An arithmetic operator in a <see cref="SpoValueExpression"/> (cards P1.F5e.2b and P1.F18.26b).</summary>
internal enum SpoArithmeticOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
}

/// <summary>
/// A provider-neutral scalar value expression in a query (card P1.F5e.2b, D-83): a stored column, a parameterized constant, arithmetic,
/// negation, conditional (<c>?:</c>) or null-coalescing (<c>?? </c>). Never carries raw SQL text; every constant value is bound as a parameter.
/// </summary>
internal abstract record SpoValueExpression(SpoStorageType StorageType);

/// <summary>A stored column of the queried table.</summary>
internal sealed record SpoColumnValueExpression(string Column, SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>A constant value bound as a parameter (or SQL <c>NULL</c> when <paramref name="Value"/> is null).</summary>
internal sealed record SpoConstantValueExpression(object? Value, SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>Binary arithmetic (<c>+</c>, <c>-</c>, <c>*</c>) over two value expressions.</summary>
internal sealed record SpoArithmeticValueExpression(
    SpoArithmeticOperator Operator,
    SpoValueExpression Left,
    SpoValueExpression Right,
    SpoStorageType StorageType) : SpoValueExpression(StorageType)
{
    internal bool CheckStorage { get; init; }
}

/// <summary>Unary negation (<c>-</c>) of a numeric value expression.</summary>
internal sealed record SpoNegateValueExpression(
    SpoValueExpression Operand,
    SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>Conditional expression (<c>CASE WHEN Condition THEN WhenTrue ELSE WhenFalse END</c>).</summary>
internal sealed record SpoConditionalValueExpression(
    SpoPredicate Condition,
    SpoValueExpression WhenTrue,
    SpoValueExpression WhenFalse,
    SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>Null-coalescing expression (<c>COALESCE(Left, Right)</c>).</summary>
internal sealed record SpoCoalesceValueExpression(
    SpoValueExpression Left,
    SpoValueExpression Right,
    SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>A built-in scalar function. Persisted filters and remote requests use explicit names for these functions.</summary>
internal enum SpoScalarFunction
{
    ToUpper,
    ToLower,
    Length,
    Trim,
    Year,
    Month,
    Day,
    Hour,
    Minute,
    Second,
    Date,
}

/// <summary>A built-in unary function with a typed result and a provider-neutral operand.</summary>
internal sealed record SpoFunctionValueExpression(
    SpoScalarFunction Function,
    SpoValueExpression Operand,
    SpoStorageType StorageType) : SpoValueExpression(StorageType);

/// <summary>Compares two value expressions with C# null semantics (card P1.F5e.2b, D-46).</summary>
internal sealed record SpoExpressionComparisonPredicate(
    SpoValueExpression Left,
    SpoComparisonOperator Operator,
    SpoValueExpression Right) : SpoPredicate;

/// <summary>Tests whether a value expression evaluates to NULL or NOT NULL (card P1.F5e.2b, D-46).</summary>
internal sealed record SpoExpressionNullCheckPredicate(
    SpoValueExpression Expression,
    bool IsNull) : SpoPredicate;
