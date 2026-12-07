using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>One key a <c>ToPageAfter</c> cursor holds and a keyset compares (card P1.F18.4), in the order of the query's <c>ORDER BY</c>.</summary>
/// <param name="Column">The column name; <c>Path.Column</c> for a column read through a reference.</param>
/// <param name="Schema">The column as the query reads it (a path column is nullable).</param>
/// <param name="Descending">True for a descending key.</param>
/// <param name="Collation">The FrankenSPO collation of the order, or null.</param>
/// <param name="Nullable">Whether the value read can be NULL: a nullable column, a column read through a reference, or one of an optional level of a hierarchy.</param>
/// <param name="BareOperand">Whether <c>ORDER BY</c> sorts by the column itself, which a row-value comparison needs.</param>
internal sealed record KeysetKey(string Column, SchemaColumn Schema, bool Descending, string? Collation, bool Nullable, bool BareOperand);
