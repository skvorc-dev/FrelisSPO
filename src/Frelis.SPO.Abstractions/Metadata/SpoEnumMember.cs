namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>One member of an enum property: its CLR name and its value as a 64-bit integer (D-50).</summary>
/// <param name="Name">The CLR member name, as declared.</param>
/// <param name="Value">The member's value.</param>
public readonly record struct SpoEnumMember(string Name, long Value);
