using System.Buffers.Binary;
using System.Text;

namespace Frelis.SPO.Core.Protection;

/// <summary>The bytes of a value before encryption (D-93, card P1.F16.2a): invariant, exact, and of version <see cref="CipherHeader.Version"/>.</summary>
/// <remarks>
/// <para>The form of each type is written down in one place: <c>docs/architecture/audit-and-personal-data.md</c>, "Stored formats".
/// A null value has no plain form: its column is NULL.</para>
/// <para>Reading is strict: any other length, padding or content is a <see cref="FormatException"/>. The type is the property's;
/// the bytes do not name it. No exception of this class holds a value or a byte of one.</para>
/// </remarks>
internal static class PlainForm
{
    private const int Block = 16;
    private const int LengthPrefix = sizeof(int);

    /// <summary>The strict encoder of text: text that is not valid Unicode is refused, never replaced.</summary>
    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The plain bytes of a value of a supported type.</summary>
    /// <param name="value">The value, boxed.</param>
    /// <param name="type">The type of the property without the nullable wrapper; an enum type for an enum.</param>
    /// <param name="enumUnderlyingType">The underlying type when <paramref name="type"/> is an enum, else null.</param>
    /// <exception cref="EncoderFallbackException">A text is not valid Unicode; the caller replaces the exception, which quotes a character.</exception>
    /// <exception cref="NotSupportedException">The type has no plain form.</exception>
    public static byte[] Write(object value, Type type, Type? enumUnderlyingType)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(type);
        if (enumUnderlyingType is not null)
            return WriteInteger(value, enumUnderlyingType);
        switch (value)
        {
            case string text when type == typeof(string):
                var padded = new byte[PaddedLength(Utf8.GetByteCount(text))];
                var written = Utf8.GetBytes(text, padded.AsSpan(LengthPrefix));
                BinaryPrimitives.WriteInt32BigEndian(padded, written);
                return padded;
            case byte[] bytes when type == typeof(byte[]):
                var block = new byte[PaddedLength(bytes.Length)];
                BinaryPrimitives.WriteInt32BigEndian(block, bytes.Length);
                bytes.CopyTo(block.AsSpan(LengthPrefix));
                return block;
            case bool flag when type == typeof(bool):
                return [flag ? (byte)1 : (byte)0];
            case double number when type == typeof(double):
                return Int64(BitConverter.DoubleToInt64Bits(number));
            case decimal number when type == typeof(decimal):
                Span<int> parts = stackalloc int[4];
                decimal.GetBits(number, parts);
                var sixteen = new byte[4 * sizeof(int)];
                for (var i = 0; i < parts.Length; i++)
                    BinaryPrimitives.WriteInt32BigEndian(sixteen.AsSpan(i * sizeof(int)), parts[i]);
                return sixteen;
            case Guid id when type == typeof(Guid):
                return id.ToByteArray(bigEndian: true);
            case DateOnly date when type == typeof(DateOnly):
                return Int32(date.DayNumber);
            case DateTime time when type == typeof(DateTime):
                // Safe: the codec has refused a value that is not UTC (SPO1007) before it asks for the bytes.
                return Int64(time.Ticks);
            case DateTimeOffset moment when type == typeof(DateTimeOffset):
                var ten = new byte[sizeof(long) + sizeof(short)];
                BinaryPrimitives.WriteInt64BigEndian(ten, moment.Ticks);
                BinaryPrimitives.WriteInt16BigEndian(ten.AsSpan(sizeof(long)), (short)moment.TotalOffsetMinutes);
                return ten;
            default:
                return type == typeof(int) || type == typeof(long) ? WriteInteger(value, type) : throw Unsupported();
        }
    }

    /// <summary>The value the plain bytes hold.</summary>
    /// <param name="plain">The plain bytes.</param>
    /// <param name="type">The type of the property without the nullable wrapper; an enum type for an enum.</param>
    /// <param name="enumUnderlyingType">The underlying type when <paramref name="type"/> is an enum, else null.</param>
    /// <returns>The value, boxed; an enum value for an enum.</returns>
    /// <exception cref="FormatException">The bytes are no plain form of the type.</exception>
    /// <exception cref="NotSupportedException">The type has no plain form.</exception>
    public static object Read(ReadOnlySpan<byte> plain, Type type, Type? enumUnderlyingType)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (enumUnderlyingType is not null)
            return Enum.ToObject(type, ReadInteger(plain, enumUnderlyingType));
        if (type == typeof(string))
        {
            try
            {
                return Utf8.GetString(Unpad(plain));
            }
            catch (DecoderFallbackException)
            {
                throw Invalid();
            }
        }
        if (type == typeof(byte[]))
            return Unpad(plain).ToArray();
        if (type == typeof(bool))
            return Exactly(plain, 1)[0] switch { 0 => false, 1 => true, _ => throw Invalid() };
        if (type == typeof(double))
            return BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(Exactly(plain, sizeof(long))));
        if (type == typeof(decimal))
            return ReadDecimal(Exactly(plain, 4 * sizeof(int)));
        if (type == typeof(Guid))
            return new Guid(Exactly(plain, 16), bigEndian: true);
        if (type == typeof(DateOnly))
        {
            var day = BinaryPrimitives.ReadInt32BigEndian(Exactly(plain, sizeof(int)));
            return day >= 0 && day <= DateOnly.MaxValue.DayNumber ? DateOnly.FromDayNumber(day) : throw Invalid();
        }
        if (type == typeof(DateTime))
            return new DateTime(Ticks(Exactly(plain, sizeof(long))), DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset))
        {
            Exactly(plain, sizeof(long) + sizeof(short));
            var ticks = Ticks(plain);
            var offset = TimeSpan.FromMinutes(BinaryPrimitives.ReadInt16BigEndian(plain[sizeof(long)..]));
            // The offset is at most 14 hours, and the moment it names must exist.
            var utc = ticks - offset.Ticks;
            if (offset.Duration() > TimeSpan.FromHours(14) || utc < 0 || utc > DateTime.MaxValue.Ticks)
                throw Invalid();
            return new DateTimeOffset(ticks, offset);
        }
        if (type == typeof(int))
            return (int)ReadInteger(plain, type);
        // The other integer widths occur as the underlying type of an enum only.
        return type == typeof(long) ? ReadInteger(plain, type) : throw Unsupported();
    }

    private static byte[] Int32(int value)
    {
        var bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Int64(long value)
    {
        var bytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    // A boxed enum unboxes to its underlying type, so no conversion goes through a wider type. ulong enums are no entity properties (SPO0009).
    private static byte[] WriteInteger(object value, Type type)
    {
        switch (Type.GetTypeCode(type))
        {
            case TypeCode.Byte:
                return [(byte)value];
            case TypeCode.SByte:
                return [unchecked((byte)(sbyte)value)];
            case TypeCode.Int16:
                var signed = new byte[sizeof(short)];
                BinaryPrimitives.WriteInt16BigEndian(signed, (short)value);
                return signed;
            case TypeCode.UInt16:
                var unsigned = new byte[sizeof(ushort)];
                BinaryPrimitives.WriteUInt16BigEndian(unsigned, (ushort)value);
                return unsigned;
            case TypeCode.Int32:
                return Int32((int)value);
            case TypeCode.UInt32:
                var wide = new byte[sizeof(uint)];
                BinaryPrimitives.WriteUInt32BigEndian(wide, (uint)value);
                return wide;
            case TypeCode.Int64:
                return Int64((long)value);
            default:
                throw Unsupported();
        }
    }

    private static long ReadInteger(ReadOnlySpan<byte> plain, Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.Byte => Exactly(plain, sizeof(byte))[0],
        TypeCode.SByte => unchecked((sbyte)Exactly(plain, sizeof(sbyte))[0]),
        TypeCode.Int16 => BinaryPrimitives.ReadInt16BigEndian(Exactly(plain, sizeof(short))),
        TypeCode.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(Exactly(plain, sizeof(ushort))),
        TypeCode.Int32 => BinaryPrimitives.ReadInt32BigEndian(Exactly(plain, sizeof(int))),
        TypeCode.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(Exactly(plain, sizeof(uint))),
        TypeCode.Int64 => BinaryPrimitives.ReadInt64BigEndian(Exactly(plain, sizeof(long))),
        _ => throw Unsupported(),
    };

    private static decimal ReadDecimal(ReadOnlySpan<byte> plain)
    {
        Span<int> parts = stackalloc int[4];
        for (var i = 0; i < parts.Length; i++)
            parts[i] = BinaryPrimitives.ReadInt32BigEndian(plain[(i * sizeof(int))..]);
        try
        {
            return new decimal(parts);
        }
        catch (ArgumentException)
        {
            throw Invalid();
        }
    }

    private static long Ticks(ReadOnlySpan<byte> plain)
    {
        var ticks = BinaryPrimitives.ReadInt64BigEndian(plain);
        return ticks >= 0 && ticks <= DateTime.MaxValue.Ticks ? ticks : throw Invalid();
    }

    private static ReadOnlySpan<byte> Exactly(ReadOnlySpan<byte> plain, int length) => plain.Length == length ? plain : throw Invalid();

    private static int PaddedLength(int length) => checked((LengthPrefix + length + Block - 1) / Block * Block);

    private static ReadOnlySpan<byte> Unpad(ReadOnlySpan<byte> plain)
    {
        if (plain.Length < Block || plain.Length % Block != 0)
            throw Invalid();
        var length = BinaryPrimitives.ReadInt32BigEndian(plain);
        // Exactly the padding the writer adds: fewer than one block of zero bytes.
        if (length < 0 || length > plain.Length - LengthPrefix || plain.Length - LengthPrefix - length >= Block
            || plain[(LengthPrefix + length)..].IndexOfAnyExcept((byte)0) >= 0)
            throw Invalid();
        return plain.Slice(LengthPrefix, length);
    }

    private static FormatException Invalid() => new("The bytes are no plain form of the type.");

    private static NotSupportedException Unsupported() => new("The type has no plain form.");
}
