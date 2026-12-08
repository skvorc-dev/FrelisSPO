using System.Text;

namespace Frelis.SPO.Abstractions.Query;

// The node records of a SpoFilter (card P1.F10.6a). Internal: only the filter builder in Core creates them, the renderer in Core and the
// in-memory evaluator (P1.F10.6b) read them. Fields are the CLR names of stored properties; a reference names its own property, which
// stores the target's key (D-83). Values are CLR values captured when the filter was built; they never appear in Describe or ToString.

/// <summary>A node of a filter tree; value-equal, with a text that shows structure and names, never values.</summary>
internal abstract record SpoFilterNode
{
    /// <summary>Appends the diagnostic text of the node.</summary>
    public abstract void Describe(StringBuilder text);

    /// <summary>The diagnostic text; a record's default text would print the values.</summary>
    public sealed override string ToString()
    {
        var text = new StringBuilder();
        Describe(text);
        return text.ToString();
    }
}

/// <summary>Compares a built-in function with a field, another function or a captured value.</summary>
/// <remarks>Column operands carry the filter's CLR property names until bound to a model.</remarks>
internal sealed record SpoFilterScalarComparison(SpoValueExpression Left, SpoComparisonOperator Operator, SpoValueExpression Right) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append('(');
        Append(Left, text, includeType: false);
        text.Append(' ').Append(Operator).Append(' ');
        Append(Right, text, includeType: false);
        text.Append(')');
    }

    internal static void Append(SpoValueExpression expression, StringBuilder text, bool includeType)
    {
        switch (expression)
        {
            case SpoColumnValueExpression column:
                text.Append(column.Column);
                break;
            case DeferredFilterOperand { Kind: SpoFilterTokenKind.Name } field:
                text.Append(field.Text);
                break;
            case DeferredFilterOperand value:
                text.Append("@value");
                if (includeType)
                    text.Append(':').Append(value.Kind);
                break;
            case SpoCollectionValueExpression { RegisteredAggregate: { } aggregate } total:
                text.Append(total.Collection).Append('.');
                Append(aggregate, text, includeType);
                break;
            case SpoFunctionValueExpression function:
                text.Append(function.Function).Append('(');
                Append(function.Operand, text, includeType);
                text.Append(')');
                break;
            case SpoRegisteredFunctionOperand registered:
                text.Append(registered.Name).Append('(');
                for (var i = 0; i < registered.Operands.Count; i++)
                {
                    if (i != 0)
                        text.Append(',');
                    Append(registered.Operands[i], text, includeType);
                }
                text.Append(')');
                if (includeType)
                    text.Append(':').Append(registered.DeclaredType?.ToString() ?? "inferred");
                break;
            case SpoArithmeticValueExpression arithmetic:
                text.Append(arithmetic.Operator).Append('(');
                Append(arithmetic.Left, text, includeType);
                text.Append(", ");
                Append(arithmetic.Right, text, includeType);
                text.Append(')');
                break;
            case SpoConstantValueExpression constant when includeType:
                text.Append(constant.Value is null ? "@null" : "@value").Append(':').Append(constant.StorageType);
                break;
            case SpoConstantValueExpression:
                text.Append("@value");
                break;
        }
    }

    internal static void CollectFields(SpoValueExpression expression, List<string> fields, string prefix = "")
    {
        switch (expression)
        {
            case SpoColumnValueExpression column:
                AddField(prefix + column.Column);
                break;
            case DeferredFilterOperand { Kind: SpoFilterTokenKind.Name } field:
                AddField(prefix + field.Text);
                break;
            case SpoCollectionValueExpression { RegisteredAggregate: { } aggregate } total:
                CollectFields(aggregate, fields, prefix + total.Collection + ".");
                break;
            case SpoFunctionValueExpression function:
                CollectFields(function.Operand, fields, prefix);
                break;
            case SpoRegisteredFunctionOperand registered:
                foreach (var operand in registered.Operands)
                    CollectFields(operand, fields, prefix);
                break;
            case SpoArithmeticValueExpression arithmetic:
                CollectFields(arithmetic.Left, fields, prefix);
                CollectFields(arithmetic.Right, fields, prefix);
                break;
        }

        void AddField(string field)
        {
            if (!fields.Contains(field, StringComparer.Ordinal))
                fields.Add(field);
        }
    }
}

/// <summary>Always true or always false.</summary>
internal sealed record SpoFilterConstant(bool Value) : SpoFilterNode
{
    public static SpoFilterConstant TrueNode { get; } = new(true);

    public static SpoFilterConstant FalseNode { get; } = new(false);

    public override void Describe(StringBuilder text) => text.Append(Value ? "TRUE" : "FALSE");
}

/// <summary>Both operands hold.</summary>
internal sealed record SpoFilterAnd(SpoFilterNode Left, SpoFilterNode Right) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append('(');
        Left.Describe(text);
        text.Append(" AND ");
        Right.Describe(text);
        text.Append(')');
    }
}

/// <summary>At least one operand holds.</summary>
internal sealed record SpoFilterOr(SpoFilterNode Left, SpoFilterNode Right) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append('(');
        Left.Describe(text);
        text.Append(" OR ");
        Right.Describe(text);
        text.Append(')');
    }
}

/// <summary>The operand does not hold.</summary>
internal sealed record SpoFilterNot(SpoFilterNode Operand) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append("NOT ");
        Operand.Describe(text);
    }
}

/// <summary>A field compared with a value or a context value, with C# null semantics (a null value is a null check, see the renderer).</summary>
internal sealed record SpoFilterComparison(string Field, SpoComparisonOperator Operator, SpoFilterOperand Value) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append(Field).Append(' ').Append(Operator switch
        {
            SpoComparisonOperator.Equal => "==",
            SpoComparisonOperator.NotEqual => "!=",
            SpoComparisonOperator.LessThan => "<",
            SpoComparisonOperator.LessThanOrEqual => "<=",
            SpoComparisonOperator.GreaterThan => ">",
            _ => ">=",
        }).Append(' ');
        Value.Describe(text);
    }
}

/// <summary>Two fields of the row compared, with C# null semantics (card P1.F18.1): both null are equal, any null has no order.</summary>
internal sealed record SpoFilterColumnComparison(string Field, SpoComparisonOperator Operator, string Other) : SpoFilterNode
{
    public override void Describe(StringBuilder text) => text.Append(Field).Append(' ').Append(Operator switch
    {
        SpoComparisonOperator.Equal => "==",
        SpoComparisonOperator.NotEqual => "!=",
        SpoComparisonOperator.LessThan => "<",
        SpoComparisonOperator.LessThanOrEqual => "<=",
        SpoComparisonOperator.GreaterThan => ">",
        _ => ">=",
    }).Append(' ').Append(Other);
}

/// <summary>
/// A condition over the children in a collection (card P1.F18.11, D-165): some child satisfies <see cref="Inner"/> (or exists, without one),
/// no child violates it, or the number of children that satisfy it compares with a constant. <see cref="Inner"/> reads the child's fields.
/// </summary>
internal sealed record SpoFilterCollection(string Collection, SpoCollectionKind Kind, SpoFilterNode? Inner, SpoComparisonOperator CountOperator = SpoComparisonOperator.Equal,
    int CountValue = 0) : SpoFilterNode
{
    internal string? AggregateField { get; init; }

    internal object? AggregateLimit { get; init; }

    public override void Describe(StringBuilder text)
    {
        text.Append(Collection).Append('.').Append(Kind switch { SpoCollectionKind.Any => "any", SpoCollectionKind.All => "all", SpoCollectionKind.Count => "count",
            SpoCollectionKind.Sum => "sum", SpoCollectionKind.Min => "min", _ => "max" });
        text.Append('(');
        Inner?.Describe(text);
        if (AggregateField is { } field)
            text.Append(field);
        text.Append(')');
        if (AggregateField is not null)
            text.Append(' ').Append(CountOperator).Append(" @value");
        if (Kind == SpoCollectionKind.Count)
            text.Append(' ').Append(CountOperator).Append(" @count");
    }
}

/// <summary>
/// The row is an object of <see cref="Subtype"/>, a class at or below the filter's class in its hierarchy, and, with <see cref="Inner"/>, that
/// class's condition holds (card P1.F18.25): <c>is(CreditNote, Reason eq 'a')</c>. Two-valued: a row of another class makes it false, so its
/// negation keeps that row. <see cref="Inner"/> reads the fields of <see cref="Subtype"/>, which may be fields its base class does not have.
/// </summary>
internal sealed record SpoFilterSubtype(Type Subtype, SpoFilterNode? Inner) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append("IS ").Append(Subtype.Name).Append('(');
        Inner?.Describe(text);
        text.Append(')');
    }
}

/// <summary>A field is null, or is not null.</summary>
internal sealed record SpoFilterNullCheck(string Field, bool IsNull) : SpoFilterNode
{
    public override void Describe(StringBuilder text) => text.Append(Field).Append(IsNull ? " IS NULL" : " IS NOT NULL");
}

/// <summary>An ordinal, case-sensitive match of a text field with a text or a context text.</summary>
internal sealed record SpoFilterStringMatch(string Field, SpoStringMatchKind Kind, SpoFilterOperand Text) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append(Field).Append(' ').Append(Kind).Append(' ');
        Text.Describe(text);
    }
}

/// <summary>A field is one of a set of values (a constant set or a context set); an empty set matches nothing.</summary>
internal sealed record SpoFilterIn(string Field, SpoFilterOperand Set) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        text.Append(Field).Append(" IN ");
        Set.Describe(text);
    }
}

/// <summary>A context value is null, or is not null; it does not read the row.</summary>
internal sealed record SpoFilterContextNullCheck(SpoFilterContextValue Value, bool IsNull) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        Value.Describe(text);
        text.Append(IsNull ? " IS NULL" : " IS NOT NULL");
    }
}

/// <summary>A context set holds a constant value (for example a role name); it does not read the row.</summary>
internal sealed record SpoFilterContextContains(SpoFilterContextValue Set, object Item) : SpoFilterNode
{
    public override void Describe(StringBuilder text)
    {
        Set.Describe(text);
        text.Append(" CONTAINS @value");
    }
}

/// <summary>
/// The row's hidden company is one of a constant set (card P1.F14.6): the company groups of the security package's query filter. Only that package builds it,
/// for a company-owned class; no lambda, text or JSON form makes it, and the JSON writer refuses it. The companies are typed parameters, never text.
/// </summary>
internal sealed record SpoFilterCompanyIn(IReadOnlyList<Guid> Companies) : SpoFilterNode
{
    public override void Describe(StringBuilder text) => text.Append("@Company IN @companies");

    public bool Equals(SpoFilterCompanyIn? other) => other is not null && Companies.SequenceEqual(other.Companies);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var company in Companies)
            hash.Add(company);
        return hash.ToHashCode();
    }
}

/// <summary>The right side of a comparison, a match or a set membership.</summary>
internal abstract record SpoFilterOperand
{
    public abstract void Describe(StringBuilder text);

    public sealed override string ToString()
    {
        var text = new StringBuilder();
        Describe(text);
        return text.ToString();
    }
}

/// <summary>A constant captured when the filter was built; never null (a null constant becomes a null check).</summary>
internal sealed record SpoFilterLiteral(object Value) : SpoFilterOperand
{
    public override void Describe(StringBuilder text) => text.Append("@value");

    // A byte array is a value by its content (D-153), so equal lambdas give equal filters.
    public bool Equals(SpoFilterLiteral? other) => other is not null
        && (Value is byte[] bytes ? other.Value is byte[] otherBytes && bytes.AsSpan().SequenceEqual(otherBytes) : Value.Equals(other.Value));

    public override int GetHashCode()
    {
        if (Value is not byte[] bytes)
            return Value.GetHashCode();
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }
}

/// <summary>A constant set of non-null values, without duplicates and in a fixed (ordinal) order, so equal sets are equal filters.</summary>
internal sealed record SpoFilterLiteralSet(IReadOnlyList<object> Values) : SpoFilterOperand
{
    public override void Describe(StringBuilder text) => text.Append("@values");

    public bool Equals(SpoFilterLiteralSet? other) => other is not null && Values.SequenceEqual(other.Values);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in Values)
            hash.Add(value);
        return hash.ToHashCode();
    }
}

/// <summary>A value of the execution context, named by its kind (and key for an item); read when the filter is used.</summary>
/// <param name="Kind">Which context value.</param>
/// <param name="ValueType">The value's type without the nullable wrapper; for a set, its element type.</param>
/// <param name="Key">The key of an item; null for every other kind. Never rendered.</param>
internal sealed record SpoFilterContextValue(SpoFilterContextKind Kind, Type ValueType, string? Key = null) : SpoFilterOperand
{
    // The key is a name, but an application may build it from input; the text leaves it out like a value.
    public override void Describe(StringBuilder text)
    {
        text.Append("@Context.").Append(Kind);
        if (Kind == SpoFilterContextKind.Item)
            text.Append('<').Append(ValueType.Name).Append('>');
    }
}

/// <summary>The context values a filter can name (see <see cref="SpoFilterContext"/>).</summary>
internal enum SpoFilterContextKind
{
    UserId,
    TenantId,
    CurrentCompanyId,
    ActiveCompanyIds,
    Roles,
    Item,
}

/// <summary>
/// A boolean alias property of the entity holds (card P1.F5e.5, D-83): the name of a <c>[SpoAlias]</c> property. The renderer and the in-memory evaluator put the
/// alias's expression in its place, so the alias costs the filter nothing of its own; the node keeps the name so that the text and JSON forms round-trip.
/// </summary>
internal sealed record SpoFilterAlias(string Name) : SpoFilterNode
{
    public override void Describe(StringBuilder text) => text.Append("ALIAS ").Append(Name);
}
