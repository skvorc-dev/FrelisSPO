namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>How a rotation of data keys runs (D-93, card P1.F16.3b).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoKeyRotationOptions
{
    /// <summary>How many rows are read and re-encrypted in one batch, and in one transaction. Default 200.</summary>
    public int BatchSize { get; init; } = 200;

    /// <summary>
    /// True to make no new keys and only move the values that still use a retired key: how an interrupted rotation is finished. False (default) first replaces
    /// every active key of the kind by a new one, then moves the values.
    /// </summary>
    public bool ResumeOnly { get; init; }

    /// <summary>
    /// The most batches this call runs, or null for no limit. A call that stops at the limit reports <see cref="SpoKeyRotationResult.IsComplete"/> as false;
    /// call again with <see cref="ResumeOnly"/> to go on: a rotation that fits a maintenance window.
    /// </summary>
    public int? MaxBatches { get; init; }
}
