namespace Frelis.SPO.Abstractions.Files;

/// <summary>A store that also works without awaiting, as a synchronous commit or read needs (D-81, D-90, card P1.F5d.3).</summary>
/// <remarks>Experimental (D-64). A synchronous call that reaches a store without these is refused (SPO1618).</remarks>
public interface ISpoSyncFileStore : ISpoFileStore
{
    /// <summary>The synchronous form of <see cref="ISpoFileStore.WriteAsync"/>.</summary>
    /// <param name="id">The file's id.</param>
    /// <param name="content">The content; it cannot seek, and the store does not dispose it.</param>
    /// <param name="expectedSize">The number of bytes the content has.</param>
    /// <param name="expectedSha256">The SHA-256 the content has.</param>
    void Write(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256);

    /// <summary>The synchronous form of <see cref="ISpoFileStore.OpenReadAsync"/>.</summary>
    /// <param name="id">The file's id.</param>
    /// <returns>The content from its start.</returns>
    Stream OpenRead(Guid id);

    /// <summary>The synchronous form of <see cref="ISpoFileStore.DeleteAsync"/>.</summary>
    /// <param name="id">The file's id.</param>
    void Delete(Guid id);
}
