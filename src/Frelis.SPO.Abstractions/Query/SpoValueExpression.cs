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

// A saved text call keeps the lexical value until the model supplies its type.
internal sealed record DeferredFilterOperand(SpoFilterTokenKind Kind, string Text) : SpoValueExpression(StorageType: default);

// A saved filter carries a logical name, never the trusted provider template.
internal sealed record SpoRegisteredFunctionOperand(
    string Name,
    IReadOnlyList<SpoValueExpression> Operands,
    SpoStorageType? DeclaredType) : SpoValueExpression(DeclaredType.GetValueOrDefault())
{
    public bool Equals(SpoRegisteredFunctionOperand? other)
    {
        if (other is null || DeclaredType != other.DeclaredType || !string.Equals(Name, other.Name, StringComparison.Ordinal)
            || Operands.Count != other.Operands.Count)
            return false;
        for (var i = 0; i < Operands.Count; i++)
        {
            var left = Operands[i];
            var right = other.Operands[i];
            if (left is SpoConstantValueExpression { Value: byte[] first } && right is SpoConstantValueExpression { Value: byte[] second })
            {
                if (left.StorageType != right.StorageType || !first.AsSpan().SequenceEqual(second))
                    return false;
            }
            else if (!Equals(left, right))
            {
                return false;
            }
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(DeclaredType);
        foreach (var operand in Operands)
        {
            if (operand is SpoConstantValueExpression { Value: byte[] bytes })
            {
                hash.Add(operand.StorageType);
                hash.AddBytes(bytes);
            }
            else
            {
                hash.Add(operand);
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>A correlated total of the visible rows of a child collection (card P1.F18.24b).</summary>
internal sealed record SpoCollectionValueExpression(
    string Collection,
    SpoCollectionKind Kind,
    string? Field,
    SpoStorageType StorageType) : SpoValueExpression(StorageType)
{
    internal SpoRegisteredFunctionOperand? RegisteredAggregate { get; init; }
    internal SpoCollectionPredicate? Binding { get; init; }
    internal SchemaColumn? Result { get; init; }
}

/// <summary>Compares two value expressions with C# null semantics (card P1.F5e.2b, D-46).</summary>
internal sealed record SpoExpressionComparisonPredicate(
    SpoValueExpression Left,
    SpoComparisonOperator Operator,
    SpoValueExpression Right) : SpoPredicate;

/// <summary>Tests whether a value expression evaluates to NULL or NOT NULL (card P1.F5e.2b, D-46).</summary>
internal sealed record SpoExpressionNullCheckPredicate(
    SpoValueExpression Expression,
    bool IsNull) : SpoPredicate;
