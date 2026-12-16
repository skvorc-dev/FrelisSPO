namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// True where the text column starts with <paramref name="Prefix"/> and the comma-separated list that follows, up to the first <paramref name="End"/>,
/// holds one of <paramref name="Items"/> (ordinal, whole entries). A text with no <paramref name="End"/> lost the end of its list, so it is true for any
/// item. False for NULL and any other text.
/// </summary>
/// <remarks>The items are model table names (validated identifiers: no comma, no space) and are bound together as one parameter.</remarks>
internal sealed record SpoListHeaderPredicate(string Column, string Prefix, string End, IReadOnlyList<string> Items) : SpoPredicate;
