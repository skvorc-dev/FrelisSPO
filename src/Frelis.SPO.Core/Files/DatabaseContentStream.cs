namespace Frelis.SPO.Core.Files;

/// <summary>
/// The content of a file kept in the database, pulled one piece at a time as it is read (D-90, card P1.F5d.4). Memory holds one piece;
/// nothing is open in the database between two reads.
/// </summary>
/// <remarks>
/// It assumes no piece length, only the order of the places. Content that ends early or goes beyond the row's length fails the read.
/// Each pull is a call of the ObjectSpace the file belongs to, so the stream is read from that ObjectSpace's thread of work and not after
/// it is disposed.
/// </remarks>
/// <param name="pull">Reads the piece at a place, or null when there is none; synchronously when its first argument is false.</param>
/// <param name="size">The length the row says.</param>
/// <param name="mismatch">The error of content that is not that long.</param>
internal sealed class DatabaseContentStream(Func<bool, int, CancellationToken, ValueTask<byte[]?>> pull, long size, Func<Exception> mismatch) : Stream
{
    private byte[] piece = [];
    private int at;
    private int next;
    private long position;
    private bool closed;

    public override bool CanRead => !closed;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => size;

    public override long Position { get => position; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (buffer.IsEmpty)
            return 0;
        if (at == piece.Length)
        {
            if (position == size)
                return 0;
            // Safe: with the first argument false the pull completes before it returns.
            Take(pull(false, next, CancellationToken.None).GetAwaiter().GetResult());
        }
        return Give(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (buffer.IsEmpty)
            return 0;
        if (at == piece.Length)
        {
            if (position == size)
                return 0;
            Take(await pull(true, next, cancellationToken).ConfigureAwait(false));
        }
        return Give(buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        closed = true;
        piece = [];
        at = 0;
        base.Dispose(disposing);
    }

    private void Take(byte[]? read)
    {
        if (read is not { Length: > 0 } || read.Length > size - position)
            throw mismatch();
        (piece, at) = (read, 0);
        next++;
    }

    private int Give(Span<byte> into)
    {
        var count = Math.Min(into.Length, piece.Length - at);
        piece.AsSpan(at, count).CopyTo(into);
        at += count;
        position += count;
        return count;
    }
}
