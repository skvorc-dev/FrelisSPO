using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A provider connection that answers "which of these tables hold a row that matches?" with one statement (D-83, card
/// P1.F5c.7): the guard in front of a real delete asks it for every association that refers to the row.
/// </summary>
/// <remarks>
/// Internal to Core and the providers. A connection that does not implement it is asked with one existence query per table instead.
/// The statement runs on the connection's current transaction, so it sees what the running commit already wrote.
/// </remarks>
internal interface IReferrerProbeConnection
{
    /// <summary>
    /// The most probes one statement takes: the answer is one integer with one bit per probe. Thirty bits sum to 2^30 - 1, which
    /// fits a 32-bit integer on every provider, so the sum never overflows. A caller with more probes runs further statements
    /// (the guard does); the renderer refuses a longer list.
    /// </summary>
    const int MaxProbes = 30;

    /// <summary>Runs the probes as one statement and returns one bit per probe, the first probe in the lowest bit: set when a row matches.</summary>
    /// <param name="async">True to run without blocking.</param>
    /// <param name="probes">At most <see cref="MaxProbes"/> tables, each with the condition a matching row fulfils.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    ValueTask<int> ProbeAsync(bool async, IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes, CancellationToken cancellationToken);
}
