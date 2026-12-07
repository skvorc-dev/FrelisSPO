namespace Frelis.SPO.Abstractions.Availability;

/// <summary>The outcome of one availability check (D-185).</summary>
/// <param name="IsAvailable">True when the database answered.</param>
/// <param name="ErrorCode">The FrankenSPO error code of a failed check; null when it succeeded.</param>
/// <param name="Elapsed">How long the check took.</param>
/// <remarks>
/// Experimental (D-64). The result holds the error code only: never a connection string, a host name or the driver's message, which
/// may quote them.
/// </remarks>
public readonly record struct SpoAvailabilityResult(bool IsAvailable, string? ErrorCode, TimeSpan Elapsed);
