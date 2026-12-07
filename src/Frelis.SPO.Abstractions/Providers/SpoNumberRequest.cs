using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Providers;

/// <summary>What a connection needs to take the next numbers of one series of a sequential property (D-87).</summary>
/// <remarks>
/// Experimental (D-64). Core builds it; a provider turns it into one statement on the counter table. Every value in it is passed
/// to the database as a parameter, the series key included; the names come from the model.
/// </remarks>
/// <param name="Counters">The counter table: entity id, field number, series key, next number, in that column order.</param>
/// <param name="Table">The table of the entity that has the sequential property.</param>
/// <param name="NumberColumn">The column of the sequential property in <paramref name="Table"/>.</param>
/// <param name="Series">The series columns of <paramref name="Table"/> with the CLR values of this series, in declared order; empty for one series per class.</param>
/// <param name="EntityId">The id of the entity.</param>
/// <param name="FieldNumber">The field number of the sequential property.</param>
/// <param name="SeriesKey">The key of the series in the counter table.</param>
/// <param name="Count">How many numbers to take; at least one.</param>
public sealed record SpoNumberRequest(
    SchemaTable Counters,
    SchemaTable Table,
    string NumberColumn,
    IReadOnlyList<SpoColumnValue> Series,
    Guid EntityId,
    int FieldNumber,
    string SeriesKey,
    int Count)
{
    /// <summary>
    /// When positive, the lowest number the call may return: the counter is first raised to it when it is below (D-87, supplied
    /// numbers and repair). <see cref="Count"/> may then be 0, which only raises the counter. A counter is never lowered.
    /// </summary>
    public long Floor { get; init; }

    /// <summary>
    /// True sets the counter to exactly <see cref="Floor"/>, and only when the series is below it: no stored number of the series
    /// is at or above it, and the counter, if there is one, is below it. The call returns <see cref="Floor"/>, or 0 when nothing
    /// changed. <see cref="Count"/> is not used.
    /// </summary>
    public bool Exact { get; init; }

    /// <summary>
    /// In tenant mode (D-88, card P1.F10.4b) the tenant of the ObjectSpace: the counter row is the tenant's, and the highest stored
    /// number is read only from the tenant's rows of <see cref="Table"/>. Set only by Core's row scope, never by an application.
    /// </summary>
    internal Guid? Tenant { get; init; }

    /// <summary>
    /// In company mode (D-88, D-157, card P1.F10.5a-3) the company of the series: the counter row is the company's (the company column
    /// follows the tenant's in its key), and the highest stored number is read only from the company's rows of <see cref="Table"/>.
    /// A class that is not company-owned has the empty company. Set only by Core's row scope, never by an application.
    /// </summary>
    internal Guid? Company { get; init; }
}
