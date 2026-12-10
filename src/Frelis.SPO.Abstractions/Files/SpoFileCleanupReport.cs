namespace Frelis.SPO.Abstractions.Files;

/// <summary>What a cleanup of file content did (D-90, card P1.F5d.5b).</summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="StoredContentRemoved">The contents removed from stores outside the database.</param>
/// <param name="DatabaseContentRemoved">The files whose pieces were removed from the database.</param>
/// <param name="StagingFilesRemoved">The old files removed from the staging folder.</param>
/// <param name="StoresSkipped">Whether the stores outside the database were left out: in tenant mode they need a context that reads all tenants, and with company-owned file tables all companies.</param>
/// <param name="DatabaseSkipped">Whether the pieces in the database were left out: a context that reads all tenants writes nothing.</param>
/// <param name="Errors">What could not be removed, by store and id; the rest was done.</param>
public sealed record SpoFileCleanupReport(
    int StoredContentRemoved, int DatabaseContentRemoved, int StagingFilesRemoved, bool StoresSkipped, bool DatabaseSkipped, IReadOnlyList<string> Errors)
{
    /// <summary>The uploads through the middle tier that nobody claimed and that were removed with their pieces.</summary>
    public int ExpiredUploadsRemoved { get; init; }
}
