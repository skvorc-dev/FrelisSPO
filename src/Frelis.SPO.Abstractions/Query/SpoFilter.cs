using System.Text;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// The criteria model of FrankenSPO (card P1.F10.6a, D-88, D-91): an immutable condition over one entity's stored fields, references and
/// reference keys, with named values of the execution context (<see cref="SpoFilterContext"/>).
/// </summary>
/// <remarks>
/// <para>
/// Build one from a lambda with <c>SpoFilter.FromLambda&lt;T&gt;(x =&gt; …)</c> (in <c>Frelis.SPO.Core.Query</c>), which accepts the same
/// subset as a query's <c>Where</c> plus membership in a set (<c>ids.Contains(x.Id)</c>, <c>SpoFilterContext.ActiveCompanyIds.Contains(…)</c>),
/// and fails when the filter is built (SPO1013) for anything outside it. Combine filters with <see cref="And"/>, <see cref="Or"/> and
/// <see cref="Not"/>. Captured values are read once, when the filter is built; context values are read when the filter is used.
/// </para>
/// <para>
/// Two filters are equal when their entity type and tree are equal; <see cref="ToString"/> is a stable diagnostic text that shows the
/// structure and the field names, never a value. A field of a referenced object (<c>x.Customer.Name</c>, up to three references) is named with its path; the renderer joins it.
/// </para>
/// <para>
/// The one criteria model (card P1.F18.5b): <c>query.Where(filter)</c>, <c>space.FindObject&lt;T&gt;(filter)</c>, the query-filter seam and
/// the global filters all take it and render it with the same renderer. A text filter (<c>SpoFilter.Parse</c>) and a JSON filter
/// (<c>SpoFilter.FromJson</c>) build the same tree as the equivalent lambda. <c>filter.ToJson()</c> writes the versioned JSON form that
/// <c>SpoFilter.FromJson</c> reads back; <see cref="ShapeKey"/> keys a cached plan, and <see cref="Fields"/> lists what a filter reads.
/// Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoFilter : IEquatable<SpoFilter>
{
    internal SpoFilter(Type? entityType, SpoFilterNode root)
    {
        EntityType = entityType;
        Root = root;
    }

    /// <summary>A filter every row matches; it belongs to no entity type, so it combines with any filter.</summary>
    public static SpoFilter True { get; } = new(null, SpoFilterConstant.TrueNode);

    /// <summary>A filter no row matches; it belongs to no entity type, so it combines with any filter.</summary>
    public static SpoFilter False { get; } = new(null, SpoFilterConstant.FalseNode);

    /// <summary>The entity class the filter was built for, or null for <see cref="True"/>, <see cref="False"/> and their combinations.</summary>
    public Type? EntityType { get; }

    internal SpoFilterNode Root { get; }

    /// <summary>
    /// The filter's shape (card P1.F18.5b): the entity type, the tree's structure, the field names, the operators, and the kind and type of
    /// every operand, with every constant value left out. Two filters that differ only in their constant values have the same shape key.
    /// </summary>
    /// <remarks>
    /// Everything that changes the SQL text is part of it: a null value (a null check, not a comparison), the number of values in a list,
    /// which context value an operand names. It never contains a value or a context item's key. Plans are cached by the whole key, never by
    /// its hash alone.
    /// </remarks>
    public string ShapeKey => shapeKey ??= Shape();

    /// <summary>The field names the filter reads, each once, in the order they first occur; empty for <see cref="True"/> and <see cref="False"/>.</summary>
    /// <remarks>
    /// A reference counts by its own name (<c>Customer</c> for <c>x.Customer.Id</c>), which stores the target's key (D-83). An application
    /// can check a saved filter against the fields a user may read before it uses it.
    /// </remarks>
    public IReadOnlyList<string> Fields => fields ??= FieldsOf();

    private string? shapeKey;
    private IReadOnlyList<string>? fields;

    /// <summary>A filter that holds when this one and <paramref name="other"/> hold.</summary>
    /// <param name="other">The other filter.</param>
    /// <returns>The combined filter, over the more derived of the two entity types.</returns>
    /// <exception cref="ArgumentException">The two filters are over unrelated entity types.</exception>
    public SpoFilter And(SpoFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Combined(other), new SpoFilterAnd(Root, other.Root));
    }

    /// <summary>A filter that holds when this one or <paramref name="other"/> holds.</summary>
    /// <param name="other">The other filter.</param>
    /// <returns>The combined filter, over the more derived of the two entity types.</returns>
    /// <exception cref="ArgumentException">The two filters are over unrelated entity types.</exception>
    public SpoFilter Or(SpoFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Combined(other), new SpoFilterOr(Root, other.Root));
    }

    /// <summary>A filter that holds when this one does not; filters are two-valued, so a row matches exactly one of the two (D-46).</summary>
    /// <returns>The negated filter.</returns>
    public SpoFilter Not() => new(EntityType, new SpoFilterNot(Root));

    /// <inheritdoc/>
    public bool Equals(SpoFilter? other) => other is not null && EntityType == other.EntityType && Root.Equals(other.Root);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as SpoFilter);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(EntityType, Root);

    /// <summary>The diagnostic text: the entity's class name, then the tree with field names, operators and value markers, never values.</summary>
    /// <returns>For example <c>Invoice: (Title == @value AND CreatedBy == @Context.UserId)</c>.</returns>
    public override string ToString()
    {
        var text = new StringBuilder(EntityType?.Name ?? "*").Append(": ");
        Root.Describe(text);
        return text.ToString();
    }

    private string Shape()
    {
        var text = new StringBuilder(EntityType?.FullName ?? "*").Append(':');
        Shape(Root, text);
        return text.ToString();
    }

    private static void Shape(SpoFilterNode node, StringBuilder text)
    {
        switch (node)
        {
            case SpoFilterAnd and:
                text.Append("(&");
                Shape(and.Left, text);
                text.Append(',');
                Shape(and.Right, text);
                text.Append(')');
                break;
            case SpoFilterOr or:
                text.Append("(|");
                Shape(or.Left, text);
                text.Append(',');
                Shape(or.Right, text);
                text.Append(')');
                break;
            case SpoFilterNot not:
                text.Append("(!");
                Shape(not.Operand, text);
                text.Append(')');
                break;
            case SpoFilterComparison comparison:
                text.Append("(cmp ").Append(comparison.Field).Append(' ').Append((int)comparison.Operator).Append(' ');
                Operand(comparison.Value, text);
                text.Append(')');
                break;
            case SpoFilterScalarComparison scalar:
                text.Append("(scalar ");
                SpoFilterScalarComparison.Append(scalar.Left, text, includeType: true);
                text.Append(' ').Append((int)scalar.Operator).Append(' ');
                SpoFilterScalarComparison.Append(scalar.Right, text, includeType: true);
                text.Append(')');
                break;
            case SpoFilterColumnComparison columns:
                text.Append("(cols ").Append(columns.Field).Append(' ').Append((int)columns.Operator).Append(' ').Append(columns.Other).Append(')');
                break;
            case SpoFilterStringMatch match:
                text.Append("(match ").Append(match.Field).Append(' ').Append((int)match.Kind).Append(' ');
                Operand(match.Text, text);
                text.Append(')');
                break;
            case SpoFilterIn membership:
                text.Append("(in ").Append(membership.Field).Append(' ');
                Operand(membership.Set, text);
                text.Append(')');
                break;
            case SpoFilterContextContains contains:
                // The constant decides the answer only with the context of a call; its type is the shape.
                text.Append("(ctxin ");
                Operand(contains.Set, text);
                text.Append(' ').Append(contains.Item.GetType().FullName).Append(')');
                break;
            case SpoFilterCollection collection:
                // The count's constant decides the text only through its type; the quantifier and the inner shape are the structure.
                text.Append("(coll ").Append(collection.Collection).Append(' ').Append((int)collection.Kind).Append(' ').Append((int)collection.CountOperator).Append(' ');
                if (collection.AggregateField is { } field)
                    text.Append(field).Append(':').Append(collection.AggregateLimit?.GetType().FullName ?? "@null");
                if (collection.Inner is { } inner)
                    Shape(inner, text);
                else
                    text.Append('-');
                text.Append(')');
                break;
            case SpoFilterSubtype subtype:
                // Card P1.F18.25: the class is structure (it decides the probed table), never a value.
                text.Append("(is ").Append(subtype.Subtype.FullName).Append(' ');
                if (subtype.Inner is { } condition)
                    Shape(condition, text);
                else
                    text.Append('-');
                text.Append(')');
                break;
            default:
                // Constants, null checks and context null checks: their diagnostic text holds no value.
                text.Append('(');
                node.Describe(text);
                text.Append(')');
                break;
        }
    }

    private static void Operand(SpoFilterOperand operand, StringBuilder text)
    {
        switch (operand)
        {
            case SpoFilterLiteral literal:
                text.Append('@').Append(literal.Value.GetType().FullName);
                break;
            case SpoFilterLiteralSet set:
                text.Append("@[").Append(set.Values.Count).Append(' ').Append(set.Values.Count > 0 ? set.Values[0].GetType().FullName : "").Append(']');
                break;
            default:
                operand.Describe(text); // a context value: its kind and type, never the item's key
                break;
        }
    }

    private List<string> FieldsOf()
    {
        var found = new List<string>();
        Collect(Root, found);
        return found;
    }

    private static void Collect(SpoFilterNode node, List<string> found)
    {
        var field = node switch
        {
            SpoFilterAnd and => Both(and.Left, and.Right, found),
            SpoFilterOr or => Both(or.Left, or.Right, found),
            SpoFilterNot not => Both(not.Operand, null, found),
            SpoFilterScalarComparison scalar => ScalarFields(scalar, found),
            SpoFilterColumnComparison columns => Pair(columns.Field, columns.Other, found),
            SpoFilterComparison comparison => comparison.Field,
            SpoFilterNullCheck check => check.Field,
            SpoFilterAlias named => named.Name,
            SpoFilterStringMatch match => match.Field,
            SpoFilterIn membership => membership.Field,
            // The collection counts by its own name; the child's fields are the child's, listed with the collection as their prefix.
            SpoFilterCollection collection => CollectionFields(collection, found),
            // Card P1.F18.25: the subtype's fields are fields of the same row, named as the subtype names them.
            SpoFilterSubtype { Inner: { } inner } => Both(inner, null, found),
            _ => null,
        };
        if (field is not null && !found.Contains(field, StringComparer.Ordinal))
            found.Add(field);
    }

    private static string CollectionFields(SpoFilterCollection collection, List<string> found)
    {
        if (collection.AggregateField is { } aggregate)
        {
            var name = collection.Collection + "." + aggregate;
            if (!found.Contains(name, StringComparer.Ordinal))
                found.Add(name);
        }
        if (collection.Inner is not null)
        {
            var inner = new List<string>();
            Collect(collection.Inner, inner);
            foreach (var field in inner)
            {
                var name = collection.Collection + "." + field;
                if (!found.Contains(name, StringComparer.Ordinal))
                    found.Add(name);
            }
        }
        return collection.Collection;
    }

    private static string? ScalarFields(SpoFilterScalarComparison scalar, List<string> found)
    {
        SpoFilterScalarComparison.CollectFields(scalar.Left, found);
        SpoFilterScalarComparison.CollectFields(scalar.Right, found);
        return null;
    }

    private static string? Pair(string field, string other, List<string> found)
    {
        if (!found.Contains(field, StringComparer.Ordinal))
            found.Add(field);
        return other;
    }

    private static string? Both(SpoFilterNode left, SpoFilterNode? right, List<string> found)
    {
        Collect(left, found);
        if (right is not null)
            Collect(right, found);
        return null;
    }

    // A filter for a base class applies to a derived one; filters of unrelated classes do not meet.
    private Type? Combined(SpoFilter other)
    {
        if (other.EntityType is null || other.EntityType == EntityType)
            return EntityType;
        if (EntityType is null || EntityType.IsAssignableFrom(other.EntityType))
            return other.EntityType;
        if (other.EntityType.IsAssignableFrom(EntityType))
            return EntityType;
        throw new ArgumentException(AbstractionsMessages.FilterEntityMismatch, nameof(other));
    }
}
