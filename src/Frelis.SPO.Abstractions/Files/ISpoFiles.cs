namespace Frelis.SPO.Abstractions.Files;

/// <summary>The maintenance of file content: what an application runs itself, on a schedule of its own (D-90, card P1.F5d.5b).</summary>
/// <remarks>
/// <para>Experimental (D-64). Nothing runs in the background. Every call needs a system ObjectSpace, runs outside any transaction block, and is
/// not offered by a child or a remote ObjectSpace.</para>
/// <para><b>Transaction blocks must be shorter than the grace period.</b> Content a commit wrote to a store has no row anybody else can see
/// until that commit, or the block around it, has committed.</para>
/// </remarks>
public interface ISpoFiles
{
    /// <summary>Removes stored content that no file row explains, content pieces without a row, and old staging files. No file row is removed.</summary>
    /// <param name="olderThan">How old content must be, by default 24 hours; never less than one hour.</param>
    /// <param name="cancellationToken">Cancels between two removals.</param>
    /// <returns>What was removed, what was left out and why, and what failed.</returns>
    /// <remarks>
    /// Content is kept when its row names the store it lies in, when the row names a store that is not registered, and while a row that was
    /// moved away is younger than <paramref name="olderThan"/>. In tenant mode the content of stores outside the database is only cleaned by a
    /// context that reads all tenants, and the pieces in the database only by the context of their tenant.
    /// </remarks>
    Task<SpoFileCleanupReport> CleanupOrphanFilesAsync(TimeSpan? olderThan = null, CancellationToken cancellationToken = default);

    /// <summary>The synchronous form of <see cref="CleanupOrphanFilesAsync"/>; every store needs <see cref="ISpoSyncFileStore"/>.</summary>
    /// <param name="olderThan">How old content must be.</param>
    /// <returns>The report.</returns>
    SpoFileCleanupReport CleanupOrphanFiles(TimeSpan? olderThan = null);

    /// <summary>Counts the file rows no object's property points at. Nothing is changed.</summary>
    /// <param name="maxKeys">The most ids the report lists.</param>
    /// <param name="cancellationToken">Cancels between two pages.</param>
    /// <returns>The count and the first ids.</returns>
    Task<SpoOrphanFileRows> FindOrphanFileRowsAsync(int maxKeys = 100, CancellationToken cancellationToken = default);

    /// <summary>Previews or purges old file rows that no known owner still references.</summary>
    /// <param name="dryRun">True by default. Set to false to purge the eligible rows.</param>
    /// <param name="olderThan">Minimum time since the file row last changed. Defaults to 24 hours and cannot be less than one hour.</param>
    /// <param name="maxKeys">The most ids to report in a preview or rows to purge in one call.</param>
    /// <param name="cancellationToken">Cancels the scan or the purge transaction.</param>
    /// <returns>The eligible count and first ids for a preview, or the count and ids actually purged.</returns>
    /// <remarks>
    /// Execution requires a clean system ObjectSpace scoped to one tenant in tenant mode and Changes auditing or higher for every removed row.
    /// Ownership is checked again inside the purge transaction. Rows whose owner class or property is unknown are kept.
    /// </remarks>
    Task<SpoOrphanFileRows> PurgeOrphanFileRowsAsync(bool dryRun = true, TimeSpan? olderThan = null, int maxKeys = 100,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Moves the content of every file whose row names the store of <paramref name="from"/> to the store of <paramref name="to"/>.</summary>
    /// <param name="from">A registered value of the store enum.</param>
    /// <param name="to">Another registered value.</param>
    /// <param name="cancellationToken">Cancels between two files; each file is moved wholly or not at all.</param>
    /// <returns>How many files moved and which failed.</returns>
    /// <remarks>
    /// Each file is copied, checked by length and hash, and only then does its row name the new store; no row version changes. The old content
    /// stays for a later cleanup, so a reader that loaded the row before still reads. Run it again to resume.
    /// </remarks>
    Task<SpoFileMoveReport> MoveFilesAsync(Enum from, Enum to, CancellationToken cancellationToken = default);
}
