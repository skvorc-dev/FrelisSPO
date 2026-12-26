namespace Frelis.SPO.Abstractions.Query;

/// <summary>Compares a column with a non-null value, with C# null semantics (see <see cref="SpoComparisonOperator"/>).</summary>
/// <param name="Column">The column name.</param>
/// <param name="Operator">The operator.</param>
/// <param name="Value">The value as a CLR value of the column's storage type; never null.</param>
public sealed record SpoComparisonPredicate(string Column, SpoComparisonOperator Operator, object Value) : SpoPredicate
{
    /// <summary>
    /// Whether the value is one the framework writes itself, the same in every run (the soft-delete condition). It becomes part of the SQL
    /// text instead of a parameter, because a database uses an index with a condition only when the statement shows that value.
    /// </summary>
    internal bool IsFixed { get; init; }
}
