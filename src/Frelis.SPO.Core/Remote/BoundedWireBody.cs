using System.Buffers;

namespace Frelis.SPO.Core.Remote;

/// <summary>Reads a bounded wire body; the caller owns the exact-length answer, while the temporary storage is pooled.</summary>
internal static class BoundedWireBody
{
    // Bodies can carry protected field values, so every rented array is cleared before reuse.
    internal static async ValueTask<byte[]?> ReadAsync(Stream stream, bool async, long maxBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Synchronous Stream.Read has no cancellation token. Closing the response body interrupts the blocked read,
        // without moving synchronous work to the thread pool or waiting on an asynchronous operation.
        using var interrupt = async ? default : cancellationToken.UnsafeRegister(static state => InterruptSyncRead((Stream)state!), stream); // state is the non-null stream
        var maximum = (int)Math.Min(maxBytes, Array.MaxLength);
        var pool = ArrayPool<byte>.Shared;
        var buffer = pool.Rent(Math.Max(1, Math.Min(maximum, 16 * 1024)));
        var count = 0;
        try
        {
            while (count < maximum)
            {
                if (count == buffer.Length)
                {
                    var larger = pool.Rent((int)Math.Min(maximum, (long)buffer.Length * 2));
                    buffer.AsSpan(0, count).CopyTo(larger);
                    pool.Return(buffer, clearArray: true);
                    buffer = larger;
                }
                var memory = buffer.AsMemory(count, Math.Min(buffer.Length - count, maximum - count));
                var read = async
                    ? await stream.ReadAsync(memory, cancellationToken).ConfigureAwait(false)
                    : ReadSync(stream, memory.Span, cancellationToken);
                if (read == 0)
                    return buffer.AsSpan(0, count).ToArray();
                count += read;
            }
            // Exactly the limit is allowed only at EOF. Reuse the first byte for the probe: a nonzero read makes the whole body invalid.
            var extra = async
                ? await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false)
                : ReadSync(stream, buffer.AsSpan(0, 1), cancellationToken);
            return extra == 0 ? buffer.AsSpan(0, count).ToArray() : null;
        }
        finally
        {
            pool.Return(buffer, clearArray: true);
        }
    }

    private static int ReadSync(Stream stream, Span<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var read = stream.Read(buffer);
            // Some streams return EOF after being disposed. That is cancellation, not a complete response.
            cancellationToken.ThrowIfCancellationRequested();
            return read;
        }
        catch (Exception failure) when (cancellationToken.IsCancellationRequested && failure is not OperationCanceledException)
        {
            throw new OperationCanceledException(null, failure, cancellationToken);
        }
    }

    private static void InterruptSyncRead(Stream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception)
        {
            // A custom response stream may throw from Dispose. Never let a cleanup exception escape a timer callback.
            // The read still observes cancellation if that stream returns.
        }
    }
}
