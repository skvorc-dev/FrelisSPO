using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>One sort key of a query over a non-persistent class (card P1.F5b.11).</summary>
/// <param name="Property">The stored property of the class, taken from its metadata: never a name from input.</param>
/// <param name="Descending">Whether the order is descending.</param>
/// <remarks>Experimental (D-64, D-184).</remarks>
public readonly record struct SpoSourceSort(PropertyMetadata Property, bool Descending);
