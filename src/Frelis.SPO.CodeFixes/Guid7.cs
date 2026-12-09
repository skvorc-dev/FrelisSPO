using System.Security.Cryptography;

namespace Frelis.SPO.CodeFixes;

internal static class Guid7
{
    public static Guid New(DateTimeOffset now)
    {
        using var random = RandomNumberGenerator.Create();
        return New(now, random.GetBytes);
    }

    internal static Guid New(DateTimeOffset now, Action<byte[]> fill)
    {
        var milliseconds = now.ToUnixTimeMilliseconds();
        if (milliseconds < 0 || milliseconds >= (1L << 48))
            throw new ArgumentOutOfRangeException(nameof(now));

        var bytes = new byte[16];
        fill(bytes);
        for (var index = 5; index >= 0; index--)
        {
            bytes[index] = (byte)milliseconds;
            milliseconds >>= 8;
        }
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x70);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);

        // The Guid constructor takes its first three components in little-endian order.
        Array.Reverse(bytes, 0, 4);
        Array.Reverse(bytes, 4, 2);
        Array.Reverse(bytes, 6, 2);
        return new Guid(bytes);
    }
}
