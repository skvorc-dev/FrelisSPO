namespace Frelis.SPO.Abstractions.Query;

/// <summary>One comparison of a keyset (<c>ToPageAfter</c>, card P1.F18.4): the column, read the way <c>ORDER BY</c> reads it, against a stored value.</summary>
/// <remarks>
/// Internal: only Core's keyset builder creates it. Unlike <see cref="SpoComparisonPredicate"/> it compares the dialect's ordering operand
/// (the column in the collation of the order), never adds a null test of its own, and never adds the padding test of an equality: it must
/// agree with <c>ORDER BY</c> exactly. The builder adds the <c>IS NOT NULL</c> guards. The value is never null.
/// </remarks>
/// <param name="Column">The column name (a path column included).</param>
/// <param name="Operator">Equal, less than or greater than.</param>
/// <param name="Value">The value of the last row of the previous page, as the column stores it.</param>
/// <param name="Collation">The FrankenSPO collation the order uses (<see cref="SpoOrdering.Collation"/>), or null.</param>
internal sealed record SpoKeysetComparisonPredicate(string Column, SpoComparisonOperator Operator, object Value, string? Collation) : SpoPredicate;
