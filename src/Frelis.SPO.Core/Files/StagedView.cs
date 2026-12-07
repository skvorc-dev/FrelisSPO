namespace Frelis.SPO.Core.Files;

/// <summary>A read-only view of staged content with its own position (D-90, card P1.F5d.6). It owns nothing.</summary>
internal sealed class StagedView(Stream held) : Stream
{
    private long at;

    public override bool CanRead => held.CanRead;

    public override bool CanSeek => held.CanSeek;

    public override bool CanWrite => false;

    public override long Length => held.Length;

    public override long Position
    {
        get => at;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            at = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        held.Position = at;
        var read = held.Read(buffer);
        at += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        held.Position = at;
        var read = await held.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        at += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Current => at + offset,
        SeekOrigin.End => held.Length + offset,
        _ => offset,
    };

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
