namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How an enum column is stored (D-50).</summary>
public enum SpoEnumFormat
{
    /// <summary>The enum's underlying integer (D-44). The default.</summary>
    Integer,

    /// <summary>The member name with a lower-case first letter, such as <c>gold</c> for <c>Gold</c>; stored as text.</summary>
    /// <remarks>Only equality and inequality are allowed in Where; ordering in Where or OrderBy is SPO1013, because text order is not the value order.</remarks>
    TextCamelCase,

    /// <summary>The member name exactly as declared, such as <c>Monday</c>; stored as text (TY-03).</summary>
    /// <remarks>
    /// Parsing is exact and ordinal: a stored name that differs in case is not a member and fails the read (SPO1019). Ordering in
    /// Where or OrderBy is by name, not by value: <c>Tuesday</c> sorts before <c>Wednesday</c> and after <c>Monday</c>, and a member
    /// declared later can sort earlier. PostgreSQL orders with the C collation, so the order is the same on both providers.
    /// </remarks>
    TextPascalCase,
}
