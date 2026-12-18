using System.Buffers.Binary;

namespace Frelis.SPO.Security.Passwords.Argon2Port;

// .NET replacements for the little-endian packing operations used by the port.
internal static class Pack
{
    internal static void UInt32_To_LE(uint value, Span<byte> output, int offset = 0) =>
        BinaryPrimitives.WriteUInt32LittleEndian(output[offset..], value);

    internal static void UInt32_To_LE(ReadOnlySpan<uint> values, Span<byte> output, int offset)
    {
        for (var index = 0; index < values.Length; index++)
            UInt32_To_LE(values[index], output, offset + index * sizeof(uint));
    }

    internal static void UInt64_To_LE(ReadOnlySpan<ulong> values, Span<byte> output, int offset = 0)
    {
        for (var index = 0; index < values.Length; index++)
            BinaryPrimitives.WriteUInt64LittleEndian(output[(offset + index * sizeof(ulong))..], values[index]);
    }

    internal static void UInt64_To_LE_Low(ulong value, Span<byte> output)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        bytes[..output.Length].CopyTo(output);
    }

    internal static void LE_To_UInt64(ReadOnlySpan<byte> input, Span<ulong> values) => LE_To_UInt64(input, 0, values);

    internal static void LE_To_UInt64(ReadOnlySpan<byte> input, int offset, Span<ulong> values)
    {
        for (var index = 0; index < values.Length; index++)
            values[index] = BinaryPrimitives.ReadUInt64LittleEndian(input[(offset + index * sizeof(ulong))..]);
    }
}
