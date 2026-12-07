using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The rows an index covers: one or more terms over columns of the index's table, all of which must hold (<c>AND</c>).</summary>
/// <remarks>
/// Experimental (D-64). A small structured value, never SQL text: each dialect renders it as the <c>WHERE</c> of the index. A term is
/// "the column has a value" or "the column equals or differs from a constant", with a <see cref="bool"/> or integer constant. It has
/// no <c>OR</c>, no other operator, no expression and no text constant. Immutable; two conditions with the same terms in the same
/// order are equal.
/// </remarks>
public sealed class SchemaIndexCondition : IEquatable<SchemaIndexCondition>
{
    /// <summary>Creates the condition from its terms.</summary>
    /// <param name="terms">The terms, in order; at least one.</param>
    /// <exception cref="ArgumentException">
    /// There is no term, a column name is empty, an operator is not defined, a comparison has a constant that is not a
    /// <see cref="bool"/>, <see cref="int"/> or <see cref="long"/>, or <see cref="SchemaIndexOperator.IsNotNull"/> or <see cref="SchemaIndexOperator.IsNull"/> has a constant.
    /// </exception>
    public SchemaIndexCondition(IEnumerable<SchemaIndexTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var list = terms.Select(Checked).ToArray();
        if (list.Length == 0)
            throw new ArgumentException("An index condition needs at least one term.", nameof(terms));
        Terms = new ReadOnlyCollection<SchemaIndexTerm>(list);
    }

    /// <summary>The terms, in order; all must hold.</summary>
    public IReadOnlyList<SchemaIndexTerm> Terms { get; }

    /// <summary>The condition "the column has a value".</summary>
    /// <param name="column">The column.</param>
    public static SchemaIndexCondition NotNull(string column) => new([new SchemaIndexTerm(column, SchemaIndexOperator.IsNotNull)]);

    /// <summary>The condition "the column has no value".</summary>
    /// <param name="column">The column.</param>
    public static SchemaIndexCondition IsNull(string column) => new([new SchemaIndexTerm(column, SchemaIndexOperator.IsNull)]);

    /// <summary>The condition "the column equals the constant".</summary>
    /// <param name="column">The column.</param>
    /// <param name="value">The constant.</param>
    public static SchemaIndexCondition Equal(string column, bool value) => new([new SchemaIndexTerm(column, SchemaIndexOperator.Equal, value)]);

    /// <summary>The condition "the column equals the constant".</summary>
    /// <param name="column">The column.</param>
    /// <param name="value">The constant.</param>
    public static SchemaIndexCondition Equal(string column, long value) => new([new SchemaIndexTerm(column, SchemaIndexOperator.Equal, value)]);

    /// <summary>The condition "the column differs from the constant".</summary>
    /// <param name="column">The column.</param>
    /// <param name="value">The constant.</param>
    public static SchemaIndexCondition NotEqual(string column, long value) => new([new SchemaIndexTerm(column, SchemaIndexOperator.NotEqual, value)]);

    /// <summary>This condition and another: the terms of both, this one's first.</summary>
    /// <param name="other">The condition whose terms follow.</param>
    /// <returns>A new condition; neither operand changes.</returns>
    public SchemaIndexCondition And(SchemaIndexCondition other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new SchemaIndexCondition(Terms.Concat(other.Terms));
    }

    /// <inheritdoc />
    public bool Equals(SchemaIndexCondition? other) => other is not null && Terms.SequenceEqual(other.Terms);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as SchemaIndexCondition);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var term in Terms)
            hash.Add(term);
        return hash.ToHashCode();
    }

    // An int constant becomes a long, so a condition has one form whatever the caller wrote.
    private static SchemaIndexTerm Checked(SchemaIndexTerm term)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term.Column, "terms");
        switch (term.Operator)
        {
            case SchemaIndexOperator.IsNotNull or SchemaIndexOperator.IsNull when term.Value is null:
                return term;
            case SchemaIndexOperator.Equal or SchemaIndexOperator.NotEqual:
                return term.Value switch
                {
                    bool or long => term,
                    int value => term with { Value = (long)value },
                    _ => throw new ArgumentException("The constant of an index condition is a bool or an integer.", "terms"),
                };
            default:
                throw new ArgumentException("The term of an index condition is not valid.", "terms");
        }
    }
}
