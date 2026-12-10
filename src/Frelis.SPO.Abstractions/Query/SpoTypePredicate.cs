namespace Frelis.SPO.Abstractions.Query;

/// <summary>The type column of a hierarchy's root table holds one of the given classes (D-84, card P1.F2b.5).</summary>
/// <remarks>
/// Internal: only Core creates it, from the entity ids the generator parsed, never from text. The renderer writes each value as a literal
/// the dialect renders from the <see cref="Guid"/> in the column's stored form, so the statement text is fixed per class.
/// </remarks>
/// <param name="Column">The type column (<c>spo_type</c>).</param>
/// <param name="Types">The entity ids of the classes whose rows are kept: a class and its descendants.</param>
internal sealed record SpoTypePredicate(string Column, IReadOnlyList<Guid> Types) : SpoPredicate
{
    /// <summary>The ids of a legacy type column (card P1.F20.7); they are bound as parameters. Null for <c>spo_type</c>.</summary>
    public SpoLegacyTypeIds? Ids { get; init; }
}
