using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// <c>column IN (SELECT selectColumn FROM table WHERE where)</c>: the link rows of the rows a bulk statement affects (card P1.F22.1). The
/// inner <paramref name="Where"/> carries the scope of <paramref name="Table"/> like any other statement on it.
/// </summary>
/// <param name="Column">A column of the table the predicate filters.</param>
/// <param name="Table">The table of the sub-select.</param>
/// <param name="SelectColumn">The column of <paramref name="Table"/> that is selected.</param>
/// <param name="Where">The filter of the sub-select, with the row scope as its first conjuncts.</param>
internal sealed record SpoSubqueryPredicate(string Column, SchemaTable Table, string SelectColumn, SpoPredicate? Where) : SpoPredicate;
