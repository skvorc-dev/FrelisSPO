using System.Buffers.Binary;

namespace Frelis.SPO.Core.Query;

/// <summary>A growing byte buffer with the big-endian writers the codec needs.</summary>
internal sealed class ByteWriter
{
    private byte[] buffer = new byte[64];

    public int Length { get; private set; }

    public void Byte(byte value)
    {
        Ensure(1);
        buffer[Length++] = value;
    }

    public void Raw(ReadOnlySpan<byte> data)
    {
        Ensure(data.Length);
        data.CopyTo(buffer.AsSpan(Length));
        Length += data.Length;
    }

    public void Int16(short value)
    {
        Ensure(2);
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(Length), value);
        Length += 2;
    }

    public void Int32(int value)
    {
        Ensure(4);
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(Length), value);
        Length += 4;
    }

    public void Int64(long value)
    {
        Ensure(8);
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(Length), value);
        Length += 8;
    }

    /// <summary>A length as minimal LEB128 (at most three bytes: a cursor is far shorter).</summary>
    public void Leb128(int value)
    {
        while (value >= 0x80)
        {
            Byte((byte)(value | 0x80));
            value >>= 7;
        }
        Byte((byte)value);
    }

    /// <summary>The bytes written so far.</summary>
    public ReadOnlySpan<byte> Span => buffer.AsSpan(0, Length);

    public byte[] ToArray() => buffer.AsSpan(0, Length).ToArray();

    private void Ensure(int more)
    {
        if (Length + more > buffer.Length)
            Array.Resize(ref buffer, Math.Max(buffer.Length * 2, Length + more));
    }
}
