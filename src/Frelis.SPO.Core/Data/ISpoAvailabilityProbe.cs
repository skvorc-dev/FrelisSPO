namespace Frelis.SPO.Core.Data;

/// <summary>A provider that can tell whether its server answers, so its data layer is checked and watched (D-185, card P1.F9.6).</summary>
/// <remarks>
/// A provider without it (SQLite, a local file) is not watched. The probe is a pooled connection open plus a trivial statement with a short
/// timeout; it never touches the schema and never reports a connection detail.
/// </remarks>
internal interface ISpoAvailabilityProbe
{
    /// <summary>Opens a connection from the provider's source and runs a trivial statement.</summary>
    /// <param name="cancellationToken">Cancels the probe; the monitor passes its check timeout this way.</param>
    /// <remarks>
    /// Throws when the server does not answer; the caller reads the error code only and drops the message, which may quote the connection
    /// string. A server that answers but has no such database yet counts as answering: creating it is the activation's job.
    /// </remarks>
    Task ProbeAsync(CancellationToken cancellationToken);

    /// <summary>Whether an exception of an open means the server cannot be reached, so a real call can start the retries.</summary>
    bool IsUnreachable(Exception exception);
}
