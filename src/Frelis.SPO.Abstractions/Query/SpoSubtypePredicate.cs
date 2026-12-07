using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// The row is an object of a class of its hierarchy and that class's condition holds (card P1.F18.25): a probe of the class's own read by the
/// row's key.
/// </summary>
/// <remarks>
/// Internal. The filter renderer creates it unscoped; only Core's row scope turns it into a <see cref="SpoSubqueryPredicate"/> over the class's
/// read, with the class's tenant and company scope, its read filters (global filters and the query-filter seam) and its type condition in front
/// of <see cref="Condition"/>, so a row or a field the class's rules hide never decides the answer. The SQL renderer refuses the node itself:
/// a probe that did not pass the row scope is never rendered.
/// </remarks>
/// <param name="Name">The class's CLR name, for error messages.</param>
/// <param name="Target">The class's view (its columns, its type condition and its read).</param>
/// <param name="Column">The key column of the filtered row, which the probe selects by.</param>
/// <param name="Condition">The class's condition over the columns of <paramref name="Target"/>, or null for the type alone.</param>
internal sealed record SpoSubtypePredicate(string Name, SchemaTable Target, string Column, SpoPredicate? Condition) : SpoPredicate;
