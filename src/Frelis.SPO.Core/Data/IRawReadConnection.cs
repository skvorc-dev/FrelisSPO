using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A connection that runs a raw SQL read (D-136, card P1.F21.1): renders the parts with its dialect (every value a parameter), runs the
/// statement in the open transaction, and reads each row's single column through its value converter. Internal until a provider outside
/// this repository needs it; such a provider is refused the raw read.
/// </summary>
internal interface IRawReadConnection
{
    /// <summary>
    /// Whether the connection makes the database itself refuse a write during a raw read (SQLite <c>query_only</c>, a PostgreSQL read-only
    /// transaction or subtransaction). A connection that cannot is only guarded by the keyword check, and a raw read on it needs the call's
    /// explicit <c>AcceptNotEnforcedReadOnly</c> (card P1.F21.3a).
    /// </summary>
    bool EnforcesReadOnly { get; }

    /// <summary>
    /// Runs the statement. <paramref name="columns"/> is called once with the names of the result columns, in order, and returns how to read each;
    /// it throws the typed error when the names do not fit. At most <paramref name="maxRows"/> rows are read.
    /// </summary>
    /// <returns>One array per row, with the values in the order of the result columns.</returns>
    Task<IReadOnlyList<object?[]>> QueryRawAsync(bool async, IReadOnlyList<RawPart> parts, Func<IReadOnlyList<string>, IReadOnlyList<SchemaColumn>> columns, int? maxRows,
        CancellationToken cancellationToken);
}
