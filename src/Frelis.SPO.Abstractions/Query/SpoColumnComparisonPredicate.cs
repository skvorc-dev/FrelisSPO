namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// Compares two columns of the same row, with C# null semantics (card P1.F18.1, D-46): <c>==</c> is true when both are NULL, <c>!=</c>
/// when exactly one is, and an ordering comparison is false when either is NULL. Never UNKNOWN, so <see cref="SpoNotPredicate"/> over
/// it is the exact complement.
/// </summary>
/// <param name="Column">The left column's name.</param>
/// <param name="Operator">The operator.</param>
/// <param name="OtherColumn">The right column's name; it must store values in the same form as <paramref name="Column"/>.</param>
public sealed record SpoColumnComparisonPredicate(string Column, SpoComparisonOperator Operator, string OtherColumn) : SpoPredicate;
