namespace Frelis.SPO.Abstractions.Files;

/// <summary>A place file content is stored in (D-90, card P1.F5d.3), addressed by an opaque content id.</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). A store is registered with <c>UseFileStorage</c>. It receives opaque content ids, which may differ from
/// the file's logical id after a key rotation. It receives no file names. FrankenSPO checks the bytes the store reads, reads
/// the content back after a write and refuses a copy that differs.
/// </para>
/// <para>
/// The database and an external store commit separately. Key rotation writes and verifies a fresh object before switching
/// the row's locator. Orphan cleanup removes the superseded content after the usual grace period. A synchronous call needs
/// <see cref="ISpoSyncFileStore"/>.
/// </para>
/// </remarks>
public interface ISpoFileStore
{
    /// <summary>
    /// Writes the content of the opaque content id <paramref name="id"/>, reading <paramref name="content"/> once, from its start to its end. Content
    /// already stored under the id is replaced.
    /// </summary>
    /// <param name="id">The opaque content id.</param>
    /// <param name="content">The content; it cannot seek, and the store does not dispose it.</param>
    /// <param name="expectedSize">The number of bytes the content has.</param>
    /// <param name="expectedSha256">The SHA-256 the content has.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that ends when the content is stored.</returns>
    Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken);

    /// <summary>Opens the content of the opaque content id <paramref name="id"/>; the caller disposes the stream.</summary>
    /// <param name="id">The opaque content id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The content from its start.</returns>
    Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Removes the content of the opaque content id <paramref name="id"/>; content that is not there is no error.</summary>
    /// <param name="id">The opaque content id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that ends when the content is gone.</returns>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The ids of the content written before <paramref name="olderThan"/>, for the removal of orphans.</summary>
    /// <param name="olderThan">Only content written before this moment.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The ids.</returns>
    IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, CancellationToken cancellationToken);
}
