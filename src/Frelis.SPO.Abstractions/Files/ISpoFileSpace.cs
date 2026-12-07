using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Files;

// What the file classes ask of the ObjectSpace that holds them (card P1.F5d.3). Implemented by Core.
internal interface ISpoFileSpace
{
    ValueTask<SpoFileBase> CreateFileAsync(bool async, Type type, Stream content, string fileName, string? mimeType, CancellationToken cancellationToken);

    ValueTask<Stream> OpenFileContentAsync(bool async, SpoFileBase file, CancellationToken cancellationToken);

    ValueTask VerifyFileContentAsync(bool async, SpoFileBase file, CancellationToken cancellationToken);

    ValueTask<SpoFileBase> CopyFileAsync(bool async, SpoFileBase file, ISpoObjectSpace target, CancellationToken cancellationToken);
}
