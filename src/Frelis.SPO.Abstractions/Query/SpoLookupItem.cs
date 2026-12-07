namespace Frelis.SPO.Abstractions.Query;

/// <summary>One entry of a lookup list: the key of a row and its display text (card P1.F18.5c).</summary>
/// <typeparam name="TKey">The key type of the entity.</typeparam>
/// <param name="Id">The row's key.</param>
/// <param name="Text">The value of the entity's default property; null when the row has none.</param>
/// <remarks>Not tracked and not an entity: a lookup item belongs to no ObjectSpace. Experimental (D-64).</remarks>
public readonly record struct SpoLookupItem<TKey>(TKey Id, string? Text) where TKey : notnull;
