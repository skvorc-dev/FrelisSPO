using System.Buffers;

namespace Frelis.SPO.Core.Remote;

/// <summary>Reads a bounded wire body; the caller owns the exact-length answer, while the temporary storage is pooled.</summary>
internal static class BoundedWireBody
{
    // Bodies can carry protected field values, so every rented array is cleared before reuse.
    internal static async ValueTask<byte[]?> ReadAsync(Stream stream, bool async, long maxBytes, CancellationToken cancellationToken)
    {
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
                    : stream.Read(memory.Span);
                if (read == 0)
                    return buffer.AsSpan(0, count).ToArray();
                count += read;
            }
            // Exactly the limit is allowed only at EOF. Reuse the first byte for the probe: a nonzero read makes the whole body invalid.
            var extra = async
                ? await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false)
                : stream.Read(buffer.AsSpan(0, 1));
            return extra == 0 ? buffer.AsSpan(0, count).ToArray() : null;
        }
        finally
        {
            pool.Return(buffer, clearArray: true);
        }
    }
}
