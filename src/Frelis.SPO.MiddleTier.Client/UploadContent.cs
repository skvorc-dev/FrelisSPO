using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// The body of an upload (D-90, card P1.F5d.10): the length of the JSON part, that part, then the caller's content, copied one piece at a time
/// from where the stream stands. The stream stays the caller's.
/// </summary>
internal sealed class UploadContent : HttpContent
{
    private const int PieceSize = 80 * 1024;

    private readonly byte[] head;
    private readonly Stream content;
    private readonly long? length;

    public UploadContent(byte[] head, Stream content)
    {
        this.head = head;
        this.content = content;
        // A stream that knows what is left lets the server refuse what is too large before it reads it.
        length = content.CanSeek ? 4 + head.Length + Math.Max(0, content.Length - content.Position) : null;
        Headers.ContentType = new MediaTypeHeaderValue(SpoWireProtocol.UploadMediaType);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(PieceSize);
        try
        {
            await stream.WriteAsync(Prefix(), cancellationToken).ConfigureAwait(false);
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(PieceSize);
        try
        {
            stream.Write(Prefix());
            int read;
            while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stream.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = this.length ?? 0;
        return this.length is not null;
    }

    private byte[] Prefix()
    {
        var prefix = new byte[4 + head.Length];
        BinaryPrimitives.WriteInt32BigEndian(prefix, head.Length);
        head.CopyTo(prefix, 4);
        return prefix;
    }
}
