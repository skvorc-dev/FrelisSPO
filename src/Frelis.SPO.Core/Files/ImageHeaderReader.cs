using System.Buffers.Binary;

namespace Frelis.SPO.Core.Files;

/// <summary>The width and height an image declares in its header (D-90, card P1.F5d.2). No pixel is decoded.</summary>
/// <remarks>Every read is bounded by the content's length. A header this cannot follow gives null, never a guess.</remarks>
internal static class ImageHeaderReader
{
    private const int MaxSteps = 10_000;

    /// <summary>The size of the image of the detected type <paramref name="type"/> in the seekable <paramref name="content"/>, or null.</summary>
    public static (long Width, long Height)? Read(Stream content, string type)
    {
        var size = type switch
        {
            ContentSniffer.Png => Png(content),
            ContentSniffer.Jpeg => Jpeg(content),
            ContentSniffer.Gif => Gif(content),
            ContentSniffer.Bmp => Bmp(content),
            ContentSniffer.Webp => Webp(content),
            ContentSniffer.Tiff => Tiff(content),
            _ => null,
        };
        return size is { Width: > 0, Height: > 0 } ? size : null;
    }

    private static bool TryRead(Stream content, long at, Span<byte> into)
    {
        if (at < 0 || at > content.Length - into.Length)
            return false;
        content.Position = at;
        content.ReadExactly(into);
        return true;
    }

    private static (long Width, long Height)? Png(Stream content)
    {
        Span<byte> b = stackalloc byte[12];
        return TryRead(content, 12, b) && b.StartsWith("IHDR"u8)
            ? (BinaryPrimitives.ReadUInt32BigEndian(b[4..]), BinaryPrimitives.ReadUInt32BigEndian(b[8..]))
            : null;
    }

    private static (long Width, long Height)? Gif(Stream content)
    {
        Span<byte> b = stackalloc byte[4];
        return TryRead(content, 6, b) ? (BinaryPrimitives.ReadUInt16LittleEndian(b), BinaryPrimitives.ReadUInt16LittleEndian(b[2..])) : null;
    }

    private static (long Width, long Height)? Bmp(Stream content)
    {
        Span<byte> b = stackalloc byte[12];
        if (!TryRead(content, 14, b))
            return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(b) == 12)
            return (BinaryPrimitives.ReadUInt16LittleEndian(b[4..]), BinaryPrimitives.ReadUInt16LittleEndian(b[6..]));
        // A negative height is a top-down image.
        return (BinaryPrimitives.ReadInt32LittleEndian(b[4..]), Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(b[8..])));
    }

    // The markers in front of the frame header are skipped by their lengths; fill bytes (0xFF) may stand in front of any marker.
    private static (long Width, long Height)? Jpeg(Stream content)
    {
        long at = 2;
        Span<byte> one = stackalloc byte[1];
        Span<byte> b = stackalloc byte[7];
        for (var step = 0; step < MaxSteps; step++)
        {
            if (!TryRead(content, at++, one) || one[0] != 0xFF)
                return null;
            do
            {
                if (!TryRead(content, at++, one))
                    return null;
            }
            while (one[0] == 0xFF && ++step < MaxSteps);
            var marker = one[0];
            if (marker is 0x01 or (>= 0xD0 and <= 0xD8))
                continue; // no length behind these
            if (marker is 0xD9 or 0xDA || !TryRead(content, at, b[..2]))
                return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(b);
            if (length < 2)
                return null;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return length >= 7 && TryRead(content, at, b)
                    ? (BinaryPrimitives.ReadUInt16BigEndian(b[5..]), BinaryPrimitives.ReadUInt16BigEndian(b[3..]))
                    : null;
            at += length;
        }
        return null;
    }

    private static (long Width, long Height)? Webp(Stream content)
    {
        Span<byte> b = stackalloc byte[18];
        if (!TryRead(content, 12, b[..13]))
            return null;
        if (b.StartsWith("VP8L"u8))
        {
            if (b[8] != 0x2F)
                return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(b[9..]);
            return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
        }
        if (!TryRead(content, 12, b))
            return null;
        if (b.StartsWith("VP8X"u8))
            return (1 + UInt24(b[12..]), 1 + UInt24(b[15..]));
        if (b.StartsWith("VP8 "u8) && b[11..14].SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A]))
            return (BinaryPrimitives.ReadUInt16LittleEndian(b[14..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[16..]) & 0x3FFF);
        return null;
    }

    private static long UInt24(ReadOnlySpan<byte> b) => b[0] | (b[1] << 8) | (b[2] << 16);

    // The first directory only: its width (tag 256) and height (tag 257), each a short or a long held in the entry itself.
    private static (long Width, long Height)? Tiff(Stream content)
    {
        Span<byte> b = stackalloc byte[12];
        if (!TryRead(content, 0, b[..8]))
            return null;
        var little = b[0] == 0x49;
        long at = U32(b[4..], little);
        if (!TryRead(content, at, b[..2]))
            return null;
        int entries = U16(b, little);
        long width = 0, height = 0;
        for (var i = 0; i < entries; i++)
        {
            if (!TryRead(content, at + 2 + (i * 12L), b))
                return null;
            var tag = U16(b, little);
            if (tag is not (256 or 257))
                continue;
            long value = U16(b[2..], little) switch { 3 => U16(b[8..], little), 4 => U32(b[8..], little), _ => 0 };
            if (tag == 256)
                width = value;
            else
                height = value;
        }
        return (width, height);
    }

    private static ushort U16(ReadOnlySpan<byte> b, bool little) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);

    private static uint U32(ReadOnlySpan<byte> b, bool little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
}
