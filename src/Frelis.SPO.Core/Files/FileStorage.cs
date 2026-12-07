namespace Frelis.SPO.Core.Files;

/// <summary>What a model with file storage does with content (D-90, card P1.F5d.3), fixed when the model is defined.</summary>
/// <param name="Stores">The registered stores, or null when the model registers none and so takes no content.</param>
/// <param name="Limits">The limits of every file.</param>
/// <param name="StagingFolder">Where large content waits, or null for the system's temp folder.</param>
/// <param name="VerifyOnRead">Whether content is checked while it is read.</param>
internal sealed record FileStorage(FileStoreRegistry? Stores, FileLimits Limits, string? StagingFolder, bool VerifyOnRead)
{
    /// <summary>The application's check of new content, or null (card P1.F5d.6).</summary>
    public Abstractions.Files.ISpoFileScanner? Scanner { get; init; }

    /// <summary>The staging place of a model with the table prefix <paramref name="tablePrefix"/>.</summary>
    public FileStagingOptions Staging(string? tablePrefix) => StagingFolder is null
        // In the shared temp folder no folder of one user may stand in the way of another: the files go there directly.
        ? new FileStagingOptions(Path.GetTempPath())
        : new FileStagingOptions(StagingFolder, new string([.. (tablePrefix ?? string.Empty).Where(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')]));
}
