using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>Exact predicates for whole-number columns compared with a constant of another numeric type.</summary>
/// <remarks>The column stays bare. A comparison that is always true or false still mentions the field, so the normal column and grant checks apply.</remarks>
internal static class NumericComparisons
{
    internal static Type? IntegerType(SchemaColumn column, bool isEnum) => isEnum ? null : column.StorageType switch
    {
        SpoStorageType.Int32 => typeof(int),
        SpoStorageType.Int64 => typeof(long),
        _ => null,
    };

    internal static bool IsInteger(Type? type) => type == typeof(int) || type == typeof(long);

    internal static bool IsNumber(Type type) => !type.IsEnum && Type.GetTypeCode(type) is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16
        or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal or TypeCode.Char;

    internal static bool NeedsRewrite(Type? type, object? value) => IsInteger(type) && value is not null && value.GetType() != type && IsNumber(value.GetType());

    internal static bool NeedsMembershipRewrite(Type? type, IReadOnlyList<object> values)
    {
        if (!IsInteger(type))
            return false;
        for (var i = 0; i < values.Count; i++)
            if (NeedsRewrite(type, values[i]))
                return true;
        return false;
    }

    /// <summary>A converted field would otherwise be stripped of its conversion by the column walker and the plan cache.</summary>
    internal static bool HasNumericConversion(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } conversion)
        {
            var from = Underlying(conversion.Operand.Type);
            var to = Underlying(conversion.Type);
            if (IsNumericChange(from, to))
                return true;
            expression = conversion.Operand;
        }
        return false;
    }

    /// <summary>Allows a single value-preserving widening, or a whole-number promotion whose constant the exact comparison can handle.</summary>
    internal static void CheckConversion(Expression expression, string column, bool constantComparison)
    {
        var changed = false;
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } conversion)
        {
            var from = Underlying(conversion.Operand.Type);
            var to = Underlying(conversion.Type);
            if (IsNumericChange(from, to))
            {
                if (changed || !SupportedConversion(from, to, constantComparison))
                    throw SpoQueryNotSupportedException.ForColumn(column, from.Name);
                changed = true;
            }
            expression = conversion.Operand;
        }
    }

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsNumericChange(Type from, Type to) => from != to && !from.IsEnum && !to.IsEnum && (IsNumber(from) || IsNumber(to));

    private static bool SupportedConversion(Type from, Type to, bool constantComparison)
    {
        if (from == typeof(int))
            return to == typeof(long) || to == typeof(decimal) || to == typeof(double) || (constantComparison && to == typeof(float));
        if (from == typeof(long))
            return to == typeof(decimal) || (constantComparison && (to == typeof(double) || to == typeof(float)));
        if (from == typeof(float))
            return to == typeof(double);
        if (from == typeof(uint))
            return to == typeof(long) || to == typeof(ulong) || to == typeof(decimal) || to == typeof(double) || (constantComparison && to == typeof(float));
        if (from == typeof(ulong))
            return to == typeof(decimal) || (constantComparison && (to == typeof(double) || to == typeof(float)));
        if (from == typeof(byte) || from == typeof(ushort) || from == typeof(char))
            return to == typeof(int) || to == typeof(uint) || to == typeof(long) || to == typeof(ulong) || to == typeof(float) || to == typeof(double) || to == typeof(decimal);
        if (from == typeof(sbyte) || from == typeof(short))
            return to == typeof(int) || to == typeof(long) || to == typeof(float) || to == typeof(double) || to == typeof(decimal);
        return false;
    }

    /// <summary>Returns a canonical filter tree when the constant needs normalization; null means the ordinary comparison is unchanged.</summary>
    internal static SpoFilterNode? Rewrite(string name, Type? type, SpoComparisonOperator op, object? value)
    {
        if (!NeedsRewrite(type, value))
            return null;
        var int32 = type == typeof(int);
        if (value is double real)
            return Floating(name, int32, op, real, single: false);
        if (value is float single)
            return Floating(name, int32, op, single, single: true);

        // The remaining primitive integers and decimal convert to decimal exactly (including UInt64).
        var number = value is char character ? character : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        var min = int32 ? int.MinValue : long.MinValue;
        var max = int32 ? int.MaxValue : long.MaxValue;
        if (number < min || number > max)
            return Outside(name, op, above: number > max);
        var floor = decimal.Floor(number);
        return Within(name, int32, op, (long)floor, fractional: number != floor);
    }

    private static SpoFilterNode Floating(string name, bool int32, SpoComparisonOperator op, double number, bool single)
    {
        if (double.IsNaN(number))
            return Constant(name, op == SpoComparisonOperator.NotEqual);
        var min = int32 ? (double)int.MinValue : long.MinValue;
        // The nearest representable value to an Int64 maximum (or an Int32 maximum promoted to Single) lies just outside the integer range.
        // Equal to that value is ambiguous: C# can round the maximum column value to it. Only a strictly outside value is unambiguous.
        var max = int32 ? single ? (double)(float)int.MaxValue : int.MaxValue : (double)long.MaxValue;
        if (number < min || number > max)
            return Outside(name, op, above: number > max);
        if ((single && Math.Abs(number) >= 16_777_216d) || (!int32 && Math.Abs(number) >= 9_007_199_254_740_992d))
            throw SpoQueryNotSupportedException.ForColumn(name, int32 ? nameof(Int32) : nameof(Int64));
        var floor = Math.Floor(number);
        // Within these ranges every whole number is exactly representable. Convert directly to Int64; decimal conversion of a double can round.
        return Within(name, int32, op, (long)floor, fractional: number != floor);
    }

    private static SpoFilterNode Within(string name, bool int32, SpoComparisonOperator op, long floor, bool fractional)
    {
        if (fractional)
        {
            if (op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual)
                return Constant(name, op == SpoComparisonOperator.NotEqual);
            op = op is SpoComparisonOperator.GreaterThan or SpoComparisonOperator.GreaterThanOrEqual
                ? SpoComparisonOperator.GreaterThan : SpoComparisonOperator.LessThanOrEqual;
        }
        object value = int32 ? (object)(int)floor : floor;
        return new SpoFilterComparison(name, op, new SpoFilterLiteral(value));
    }

    private static SpoFilterNode Outside(string name, SpoComparisonOperator op, bool above)
    {
        if (op == SpoComparisonOperator.NotEqual)
            return Constant(name, true);
        var nonNull = above ? op is SpoComparisonOperator.LessThan or SpoComparisonOperator.LessThanOrEqual
            : op is SpoComparisonOperator.GreaterThan or SpoComparisonOperator.GreaterThanOrEqual;
        return nonNull ? new SpoFilterNullCheck(name, false) : Constant(name, false);
    }

    internal static SpoFilterNode Constant(string name, bool value)
    {
        var isNull = new SpoFilterNullCheck(name, true);
        var nonNull = new SpoFilterNullCheck(name, false);
        return value ? new SpoFilterOr(isNull, nonNull) : new SpoFilterAnd(isNull, nonNull);
    }

    /// <summary>Normalizes an equality-list element, or returns false if no stored whole number can equal it.</summary>
    internal static bool TryMember(string name, Type? type, object value, out object member)
    {
        var rewritten = Rewrite(name, type, SpoComparisonOperator.Equal, value);
        if (rewritten is null)
        {
            member = value;
            return true;
        }
        if (rewritten is SpoFilterComparison { Value: SpoFilterLiteral literal })
        {
            member = literal.Value;
            return true;
        }
        member = value;
        return false;
    }

    internal static SpoPredicate Predicate(SpoFilterNode node) => node switch
    {
        SpoFilterComparison { Value: SpoFilterLiteral literal } comparison => new SpoComparisonPredicate(comparison.Field, comparison.Operator, literal.Value),
        SpoFilterNullCheck check => new SpoNullCheckPredicate(check.Field, check.IsNull),
        SpoFilterAnd and => new SpoAndPredicate(Predicate(and.Left), Predicate(and.Right)),
        SpoFilterOr or => new SpoOrPredicate(Predicate(or.Left), Predicate(or.Right)),
        _ => throw new InvalidOperationException("Invalid normalized numeric comparison."),
    };
}
