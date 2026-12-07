namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a statement does with the rows of an entity, as a query filter is asked for it (D-88, card P1.F10.7; experimental, D-64).</summary>
/// <remarks>Inserts are not filtered: a new row is checked by the write gate (card P1.F10.8).</remarks>
public enum SpoOperation
{
    /// <summary>Queries, counts, aggregates, reads by key, loads of related rows, reloads and reads with a row lock.</summary>
    Read = 0,

    /// <summary>The <c>UPDATE</c> of a saved row.</summary>
    Update = 1,

    /// <summary>The removal of a saved row: a real <c>DELETE</c>, a purge, or the update that marks a row soft-deleted.</summary>
    Delete = 2,

    /// <summary>
    /// The administrative calls of sequential numbers (card P1.F10.11, proposed): <c>SetNextNumber</c>, <c>CheckNumbers</c> and a
    /// commit that brings supplied numbers inside <c>AcceptSuppliedNumbers</c>. Asked only through
    /// <see cref="ISpoWriteGate.CheckAdministration"/>; a query filter and a field access are never asked for it.
    /// </summary>
    AdministerNumbers = 3,
}
