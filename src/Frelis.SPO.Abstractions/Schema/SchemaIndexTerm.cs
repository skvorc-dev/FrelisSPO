namespace Frelis.SPO.Abstractions.Schema;

/// <summary>One term of a <see cref="SchemaIndexCondition"/>: a column, an operator and, for a comparison, a constant.</summary>
/// <remarks>
/// Experimental (D-64). Create terms through <see cref="SchemaIndexCondition"/>, which checks them. The constant is a
/// <see cref="bool"/> or a <see cref="long"/>; a dialect renders it as a literal of its own, so no text reaches the SQL.
/// </remarks>
/// <param name="Column">The column of the index's table the term reads.</param>
/// <param name="Operator">What the term asks of the column.</param>
/// <param name="Value">The constant of a comparison: a <see cref="bool"/> or a <see cref="long"/>; null for <see cref="SchemaIndexOperator.IsNotNull"/>.</param>
public readonly record struct SchemaIndexTerm(string Column, SchemaIndexOperator Operator, object? Value = null);
