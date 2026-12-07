namespace Frelis.SPO.Core.Model;

/// <summary>
/// How a typed read of a hierarchy class reads one concrete class's object from the read's select list (D-84, card P1.F2b.6b).
/// </summary>
/// <param name="Positions">Per slot of the concrete class: the position of its column in the select list, or -1 for a slot the class has no column for.</param>
/// <param name="Required">The positions of the concrete class's columns that are nullable but whose property cannot be NULL, with the stored table and column a NULL there is reported for (SPO1075).</param>
internal sealed record HierarchySlots(int[] Positions, (int Position, string Table, string Column)[] Required);
