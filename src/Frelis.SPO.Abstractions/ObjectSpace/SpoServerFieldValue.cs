namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One field a commit's server side changed, by field number, with its typed CLR value (D-80).</summary>
/// <remarks>
/// The value is the one the column stores, never text: a <see cref="decimal"/> keeps its scale, a <see cref="DateTime"/> its kind, an
/// enum is its underlying integer, and a reference is the key of its target. Experimental (D-64).
/// </remarks>
/// <param name="Field">The field number of the property (<c>[SpoField(n)]</c>).</param>
/// <param name="Value">The value; null for an empty field.</param>
public readonly record struct SpoServerFieldValue(int Field, object? Value);
