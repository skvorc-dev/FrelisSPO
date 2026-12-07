namespace Frelis.SPO.Core.Query;

/// <summary>What the totals statement of a page returns: the shaped totals and the row count of the same statement (card P1.F18.3).</summary>
internal sealed record TotalsResult(object? Value, long Count);
