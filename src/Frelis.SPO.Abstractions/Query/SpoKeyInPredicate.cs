namespace Frelis.SPO.Abstractions.Query;

/// <summary>The row's key columns equal one of the listed keys: <c>key IN (…)</c> for one column, a row-value or OR-of-AND comparison for several (D-63).</summary>
/// <remarks>
/// The columns are compared for equality and a key never contains null. A list without keys is false. A renderer splits a list that is
/// longer than the provider's <c>MaxParameters</c> into several statements, so an <c>AND</c> of this predicate with others can run as a
/// batch of queries; a query with a key list that needs batching must not use Skip or Take.
/// </remarks>
/// <param name="Columns">The key column names, in key order; at least one.</param>
/// <param name="Keys">The keys: each holds one non-null value per column, in column order, as a CLR value of the column's storage type.</param>
public sealed record SpoKeyInPredicate(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object>> Keys) : SpoPredicate;
