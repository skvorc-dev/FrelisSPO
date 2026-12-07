using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Files;

// The content of a file: creating a file from a stream, reading it and checking it (card P1.F5d.3).
public abstract partial class SpoFileBase
{
    /// <summary>Creates a new file of the class <typeparamref name="TFile"/> from <paramref name="content"/>, which is read once, to its end.</summary>
    /// <typeparam name="TFile">The file or image class.</typeparam>
    /// <param name="space">The ObjectSpace the new file belongs to.</param>
    /// <param name="content">The content; it need not seek, and the caller disposes it.</param>
    /// <param name="fileName">The name of the file; its extension must fit what the content is.</param>
    /// <param name="cancellationToken">Cancels the reading; nothing is kept.</param>
    /// <returns>The new file. Assign it to a file property before the commit, which stores the content.</returns>
    /// <remarks>
    /// Experimental (D-64). The content is counted, hashed and typed by its bytes while it is read, and waits in memory or in a temp file
    /// nobody else can open until the commit, <c>Rollback</c> or the ObjectSpace's disposal. Not offered by a child or a remote ObjectSpace.
    /// </remarks>
    /// <exception cref="Exceptions.SpoFileRejectedException">The content is too large, of a type that is not allowed, or not what the name says.</exception>
    /// <exception cref="Exceptions.SpoFileStoreException">The model has no file store.</exception>
    public static Task<TFile> CreateFromStreamAsync<TFile>(ISpoObjectSpace space, Stream content, string fileName, CancellationToken cancellationToken)
        where TFile : SpoFileBase =>
        CreateAsync<TFile>(true, space, content, fileName, null, cancellationToken).AsTask();

    /// <summary>As <see cref="CreateFromStreamAsync{TFile}(ISpoObjectSpace, Stream, string, CancellationToken)"/>, with the media type the caller was told; it must fit what the content is.</summary>
    /// <typeparam name="TFile">The file or image class.</typeparam>
    /// <param name="space">The ObjectSpace the new file belongs to.</param>
    /// <param name="content">The content.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="mimeType">The media type the caller was told. The file keeps the detected one.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>The new file.</returns>
    public static Task<TFile> CreateFromStreamAsync<TFile>(ISpoObjectSpace space, Stream content, string fileName, string mimeType, CancellationToken cancellationToken)
        where TFile : SpoFileBase
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        return CreateAsync<TFile>(true, space, content, fileName, mimeType, cancellationToken).AsTask();
    }

    /// <summary>The synchronous form of <see cref="CreateFromStreamAsync{TFile}(ISpoObjectSpace, Stream, string, CancellationToken)"/>.</summary>
    /// <typeparam name="TFile">The file or image class.</typeparam>
    /// <param name="space">The ObjectSpace the new file belongs to.</param>
    /// <param name="content">The content.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <returns>The new file.</returns>
    public static TFile CreateFromStream<TFile>(ISpoObjectSpace space, Stream content, string fileName) where TFile : SpoFileBase =>
        CreateAsync<TFile>(false, space, content, fileName, null, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Opens the stored content of the file; the caller disposes the stream.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The content from its start. With <c>VerifyOnRead</c> the stream fails at its end when the content is not what the row says.</returns>
    /// <exception cref="Exceptions.SpoFileStoreException">The content is not stored yet, or its store is not registered.</exception>
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) => Space().OpenFileContentAsync(true, this, cancellationToken).AsTask();

    /// <summary>The synchronous form of <see cref="OpenReadAsync"/>.</summary>
    /// <returns>The content from its start.</returns>
    public Stream OpenRead() => Space().OpenFileContentAsync(false, this, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Reads the stored content and checks its length and its hash against the row.</summary>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>A task that ends when the content was found to be what the row says.</returns>
    /// <exception cref="Exceptions.SpoFileStoreException">The content differs (SPO1615), is not stored yet, or its store is not registered.</exception>
    public Task VerifyAsync(CancellationToken cancellationToken = default) => Space().VerifyFileContentAsync(true, this, cancellationToken).AsTask();

    /// <summary>The synchronous form of <see cref="VerifyAsync"/>.</summary>
    public void Verify() => Space().VerifyFileContentAsync(false, this, CancellationToken.None).GetAwaiter().GetResult();

    private ISpoFileSpace Space() => SpoOwner as ISpoFileSpace ?? throw new InvalidOperationException(AbstractionsMessages.FileWithoutObjectSpace);

    internal static async ValueTask<TFile> CreateAsync<TFile>(bool async, ISpoObjectSpace space, Stream content, string fileName, string? mimeType,
        CancellationToken cancellationToken) where TFile : SpoFileBase
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var files = space as ISpoFileSpace ?? throw new ArgumentException(AbstractionsMessages.FileWithoutObjectSpace, nameof(space));
        return (TFile)await files.CreateFileAsync(async, typeof(TFile), content, fileName, mimeType, cancellationToken).ConfigureAwait(false);
    }

    internal ValueTask<SpoFileBase> CopyToAsync(ISpoObjectSpace target, CancellationToken cancellationToken) =>
        Space().CopyFileAsync(true, this, target, cancellationToken);
}
