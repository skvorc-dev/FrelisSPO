using Frelis.SPO.Abstractions.Exceptions;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// Encrypts and decrypts the content of one protected file under one key (D-93, card P1.F16.2b): the transform a content pipeline puts
/// between the staged stream and the store.
/// </summary>
/// <remarks>
/// <para>It is the seam of the file steps, shaped as stream in, stream out: the commit encrypts the staged content of a file property marked
/// <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> through it, and a read, a check and a move decrypt through it (card P1.F5d.11). It holds the key it
/// was given and the ids the content is bound to; the caller owns the key and disposes it. The file name is not encrypted in this build.</para>
/// <para>The integrity values of the file row (<c>Size</c>, <c>Sha256</c>) describe the plain content; a store verifies the encrypted bytes
/// it wrote with its own running count and hash, which the stream form gives it without any change.</para>
/// </remarks>
internal sealed class ContentCipherTransform
{
    private readonly UnwrappedKey key;
    private readonly Guid tenantId;
    private readonly Guid companyId;
    private readonly Guid fileId;

    /// <param name="key">The person or privacy key of the file's owner, live or destroyed.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="companyId">The company, or <see cref="Guid.Empty"/>.</param>
    /// <param name="fileId">The file the content belongs to.</param>
    public ContentCipherTransform(UnwrappedKey key, Guid tenantId, Guid companyId, Guid fileId)
    {
        ArgumentNullException.ThrowIfNull(key);
        this.key = key;
        this.tenantId = tenantId;
        this.companyId = companyId;
        this.fileId = fileId;
    }

    /// <summary>A stream that encrypts what is written to it into <paramref name="target"/>; finish it with <see cref="ContentCipherStream.CompleteAsync"/>.</summary>
    /// <exception cref="SpoContentErasedException">The key is destroyed.</exception>
    public ContentCipherStream OpenWrite(Stream target, bool leaveOpen = false) =>
        ContentCipherStream.ForWriting(target, key, tenantId, companyId, fileId, leaveOpen);

    /// <summary>A stream that decrypts <paramref name="stored"/>.</summary>
    /// <exception cref="SpoContentErasedException">The key is destroyed; nothing is read from <paramref name="stored"/> (an erased file is an error state, since a stream cannot be empty with a flag).</exception>
    public ContentCipherStream OpenRead(Stream stored, bool leaveOpen = false) =>
        ContentCipherStream.ForReading(stored, key, tenantId, companyId, fileId, leaveOpen);

    /// <summary>
    /// Re-encrypts content for another owner or file (<c>CopyAsync</c> of the file steps): reads all of it, verified chunk by chunk, and writes it under
    /// <paramref name="target"/>'s key and ids. The copy is complete only when this returns; on an exception it is cut off and cannot be read.
    /// </summary>
    public async Task CopyToAsync(Stream stored, ContentCipherTransform target, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        await using var reader = OpenRead(stored, leaveOpen: true);
        await using var writer = target.OpenWrite(destination, leaveOpen: true);
        await reader.CopyToAsync(writer, cancellationToken);
        await writer.CompleteAsync(cancellationToken);
    }
}
