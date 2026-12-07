namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// The body of a content answer as the caller reads it (D-90, card P1.F5d.10): nothing is gathered in memory, the transfer's deadline ends a
/// read that waits, and a connection that breaks is the client's "unreachable" error.
/// </summary>
internal sealed class DownloadStream : Stream
{
    private readonly Stream inner;
    private readonly HttpResponseMessage response;
    private readonly CancellationTokenSource deadline;
    private readonly CancellationTokenRegistration ending;

    public DownloadStream(Stream inner, HttpResponseMessage response, CancellationTokenSource deadline)
    {
        this.inner = inner;
        this.response = response;
        this.deadline = deadline;
        // A synchronous read takes no token: the response is dropped under it.
        ending = deadline.Token.Register(static state => ((HttpResponseMessage)state!).Dispose(), response); // Safe: the response above
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            var read = inner.Read(buffer);
            // A dropped response may answer a synchronous read with an end instead of an error.
            return read == 0 && deadline.IsCancellationRequested ? throw SpoMiddleTierClientException.Unreached(null) : read;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            throw SpoMiddleTierClientException.Unreached(e);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await inner.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            throw SpoMiddleTierClientException.Unreached(e);
        }
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ending.Dispose();
            inner.Dispose();
            response.Dispose();
            deadline.Dispose();
        }
        base.Dispose(disposing);
    }
}
