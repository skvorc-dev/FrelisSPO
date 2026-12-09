using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Builds the filter nodes of a text or JSON filter (card P1.F18.5) with the rules of the lambda builder (<see cref="FilterBuilder"/>),
/// so every input form gives the tree the equivalent lambda gives, and the same SQL. A refusal here is SPO1230 with the operator's
/// position; the lambda form refuses the same filter with SPO1013.
/// </summary>
internal static class FilterNodes
{
    internal static SpoComparisonOperator Reverse(SpoComparisonOperator op) => op switch
    {
        SpoComparisonOperator.LessThan => SpoComparisonOperator.GreaterThan,
        SpoComparisonOperator.LessThanOrEqual => SpoComparisonOperator.GreaterThanOrEqual,
        SpoComparisonOperator.GreaterThan => SpoComparisonOperator.LessThan,
        SpoComparisonOperator.GreaterThanOrEqual => SpoComparisonOperator.LessThanOrEqual,
        _ => op,
    };

    /// <summary>The comparison operator of a keyword, or null when the keyword is not one.</summary>
    public static SpoComparisonOperator? Operator(string? keyword) => keyword switch
    {
        "eq" => SpoComparisonOperator.Equal,
        "ne" => SpoComparisonOperator.NotEqual,
        "gt" => SpoComparisonOperator.GreaterThan,
        "ge" => SpoComparisonOperator.GreaterThanOrEqual,
        "lt" => SpoComparisonOperator.LessThan,
        "le" => SpoComparisonOperator.LessThanOrEqual,
        _ => null,
    };

    /// <summary>The text match of a keyword, or null when the keyword is not one.</summary>
    public static SpoStringMatchKind? Match(string? keyword) => keyword switch
    {
        "contains" => SpoStringMatchKind.Contains,
        "startswith" => SpoStringMatchKind.StartsWith,
        "endswith" => SpoStringMatchKind.EndsWith,
        _ => null,
    };

    /// <summary>Refuses an order comparison the field's type has no order for: a reference, a <see cref="Guid"/>, bytes, a bool, text, an enum stored as text.</summary>
    public static void CheckOperator(FilterField field, SpoComparisonOperator op, int position, SpoFilterTokenKind kind)
    {
        if (op is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual)
            return;
        if (field.IsReference || field.IsTextEnum || field.Type == typeof(Guid) || field.Type == typeof(byte[]) || field.Type == typeof(bool)
            || field.Type == typeof(string))
            throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.OperatorNotAllowed);
    }

    /// <summary>Refuses a text match on a field that is not text.</summary>
    public static void CheckMatch(FilterField field, int position, SpoFilterTokenKind kind)
    {
        if (field.IsReference || field.Type != typeof(string))
            throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.OperatorNotAllowed);
    }

    /// <summary>Refuses <c>in</c> on a field whose equality may differ between SQL and memory: only <see cref="Guid"/>, text, <see cref="int"/> and <see cref="long"/>.</summary>
    public static void CheckMembership(FilterField field, int position, SpoFilterTokenKind kind)
    {
        if (field.IsReference || field.Type.IsEnum || !FilterValues.IsKeyType(field.Type))
            throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.OperatorNotAllowed);
    }

    /// <summary>A comparison with a typed value; null is a null check and takes <c>eq</c> and <c>ne</c> only.</summary>
    public static SpoFilterNode Comparison(FilterField field, SpoComparisonOperator op, object? value, int position, SpoFilterTokenKind kind)
    {
        CheckOperator(field, op, position, kind);
        if (value is not null)
            return new SpoFilterComparison(field.Name, op, new SpoFilterLiteral(value));
        return op switch
        {
            SpoComparisonOperator.Equal => new SpoFilterNullCheck(field.Name, true),
            SpoComparisonOperator.NotEqual => new SpoFilterNullCheck(field.Name, false),
            _ => throw new SpoFilterSyntaxException(position, kind, SpoFilterSyntaxError.OperatorNotAllowed),
        };
    }

    /// <summary>Membership in a list of typed values; a null in the list also matches a null field, as in C#.</summary>
    public static SpoFilterNode Membership(FilterField field, IReadOnlyList<object?> values)
    {
        var membership = new SpoFilterIn(field.Name, FilterValues.Set(values.OfType<object>()));
        return values.Contains(null) ? new SpoFilterOr(membership, new SpoFilterNullCheck(field.Name, true)) : membership;
    }
}
