namespace Frelis.SPO.Abstractions.Files;

/// <summary>The file rows no object's property points at (D-90, card P1.F5d.5b); a report only.</summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="Count">How many such rows there are, soft-deleted ones included.</param>
/// <param name="Ids">The ids of the first of them, up to the number asked for.</param>
public sealed record SpoOrphanFileRows(long Count, IReadOnlyList<Guid> Ids);
