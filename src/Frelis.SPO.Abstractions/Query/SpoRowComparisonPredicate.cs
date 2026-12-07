namespace Frelis.SPO.Abstractions.Query;

/// <summary>A row-value comparison <c>(a, b) &gt; (@1, @2)</c> of a keyset (<c>ToPageAfter</c>, card P1.F18.4).</summary>
/// <remarks>
/// Internal. Only for a dialect that compares row values left to right, columns that are never null, one direction and operands that
/// are the bare columns; the builder checks all four. The operator is LessThan or GreaterThan.
/// </remarks>
/// <param name="Columns">The columns, in order.</param>
/// <param name="Operator">LessThan (every key descending) or GreaterThan.</param>
/// <param name="Values">One stored value per column.</param>
internal sealed record SpoRowComparisonPredicate(IReadOnlyList<string> Columns, SpoComparisonOperator Operator, IReadOnlyList<object> Values) : SpoPredicate;
