using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// <c>EXISTS (SELECT 1 FROM table WHERE key = the statement's own key AND where)</c>: the restriction of a keyed <c>UPDATE</c> or <c>DELETE</c> of
/// an object of a hierarchy class whose filters read columns of other tables than the one the statement writes (card P1.F2b.13).
/// </summary>
/// <remarks>
/// Internal: only Core's row scope creates it, and only the renderer of a keyed statement accepts it: the sub-select takes the statement's own
/// key values as parameters of its own, so it selects one row, never the class. In any other statement the renderer refuses it.
/// </remarks>
/// <param name="Table">The class's stored joined read (a read shape); only the levels the filter names are joined.</param>
/// <param name="Where">The filter of the sub-select, with the row scope of <paramref name="Table"/> as its first conjuncts.</param>
internal sealed record SpoKeyedExistsPredicate(SchemaTable Table, SpoPredicate? Where) : SpoPredicate;
