using System.Buffers.Binary;
using System.Text;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The canonical binary form of one value in a cursor and in a query fingerprint (card P1.F18.4): a tag byte, then the payload, numbers
/// big-endian. One value has one encoding, and a reader accepts nothing else, so a changed byte is never read as another value.
/// </summary>
/// <remarks>
/// Tags: 0 null, 1 bool, 2 int, 3 long, 4 double (raw bits), 5 decimal (four int32 of <c>GetBits</c>, scale kept), 6 Guid (big-endian bytes),
/// 7 DateTime (ticks, kind: UTC only), 8 DateTimeOffset (UTC ticks, offset in minutes), 9 DateOnly (day number), 10 TimeOnly (ticks), 11 string
/// and 12 byte[] (minimal LEB128 length, then the bytes; text is strict UTF-8), 13 enum (its integer as a long, fingerprints only). A cursor
/// holds the value of a column as the provider reads it, so an enum column is an int or a long there.
/// </remarks>
internal static class CursorValueCodec
{
    internal const byte Null = 0, Bool = 1, Int = 2, Long = 3, Double = 4, Decimal = 5, GuidTag = 6, DateTimeTag = 7, DateTimeOffsetTag = 8,
        DateOnlyTag = 9, TimeOnlyTag = 10, StringTag = 11, Bytes = 12, EnumTag = 13;

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>The tag a cursor value of a column of this storage type carries.</summary>
    internal static byte TagOf(SpoStorageType storage) => storage switch
    {
        SpoStorageType.Boolean => Bool,
        SpoStorageType.Int32 => Int,
        SpoStorageType.Int64 => Long,
        SpoStorageType.Double => Double,
        SpoStorageType.Decimal => Decimal,
        SpoStorageType.Guid => GuidTag,
        SpoStorageType.DateTime => DateTimeTag,
        SpoStorageType.DateTimeOffset => DateTimeOffsetTag,
        SpoStorageType.DateOnly => DateOnlyTag,
        SpoStorageType.TimeOnly => TimeOnlyTag,
        SpoStorageType.String => StringTag,
        SpoStorageType.Binary => Bytes,
        _ => throw new ArgumentOutOfRangeException(nameof(storage)),
    };

    /// <summary>Writes a value; <paramref name="strict"/> (a cursor) refuses a value no cursor may hold, otherwise (a fingerprint) a DateTime of any kind is written.</summary>
    /// <returns>False when the value cannot be written: an unknown type, a lone surrogate, a local time in a cursor, an offset of more than 14 hours.</returns>
    internal static bool TryWrite(ByteWriter writer, object? value, bool strict)
    {
        switch (value)
        {
            case null:
                writer.Byte(Null);
                return true;
            case bool b:
                writer.Byte(Bool);
                writer.Byte((byte)(b ? 1 : 0));
                return true;
            case int i:
                writer.Byte(Int);
                writer.Int32(i);
                return true;
            case long l:
                writer.Byte(Long);
                writer.Int64(l);
                return true;
            case double d:
                writer.Byte(Double);
                // A fingerprint treats -0.0 as 0.0 (they are equal as values); a cursor keeps the bits it read.
                writer.Int64(BitConverter.DoubleToInt64Bits(!strict && d == 0 ? 0.0 : d));
                return true;
            case decimal m:
                writer.Byte(Decimal);
                if (!strict)
                    m /= 1.000000000000000000000000000000000m; // trailing zeros do not change the value a filter compares with
                foreach (var part in decimal.GetBits(m))
                    writer.Int32(part);
                return true;
            case Guid g:
                writer.Byte(GuidTag);
                writer.Raw(g.ToByteArray(bigEndian: true));
                return true;
            case DateTime t:
                if (strict && t.Kind != DateTimeKind.Utc)
                    return false;
                writer.Byte(DateTimeTag);
                writer.Int64(t.Ticks);
                writer.Byte((byte)t.Kind);
                return true;
            case DateTimeOffset o:
            {
                var minutes = o.Offset.Ticks / TimeSpan.TicksPerMinute;
                if (Math.Abs(minutes) > 840 || o.Offset.Ticks % TimeSpan.TicksPerMinute != 0)
                    return false;
                writer.Byte(DateTimeOffsetTag);
                writer.Int64(o.UtcTicks);
                writer.Int16((short)minutes);
                return true;
            }
            case DateOnly d:
                writer.Byte(DateOnlyTag);
                writer.Int32(d.DayNumber);
                return true;
            case TimeOnly t:
                writer.Byte(TimeOnlyTag);
                writer.Int64(t.Ticks);
                return true;
            case string s:
                try
                {
                    var bytes = Strict.GetBytes(s);
                    writer.Byte(StringTag);
                    writer.Leb128(bytes.Length);
                    writer.Raw(bytes);
                    return true;
                }
                catch (EncoderFallbackException)
                {
                    return false;
                }
            case byte[] bytes:
                writer.Byte(Bytes);
                writer.Leb128(bytes.Length);
                writer.Raw(bytes);
                return true;
            case Enum e:
                writer.Byte(EnumTag);
                writer.Int64(Convert.ToInt64(e, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Reads one value that must carry <paramref name="expected"/> (or be null where <paramref name="nullable"/>); false for anything else, with nothing consumed meaningfully.</summary>
    internal static bool TryRead(ref ReadOnlySpan<byte> input, byte expected, bool nullable, out object? value)
    {
        value = null;
        if (input.IsEmpty)
            return false;
        var tag = input[0];
        input = input[1..];
        if (tag == Null)
            return nullable;
        if (tag != expected)
            return false;
        switch (tag)
        {
            case Bool:
                if (input.IsEmpty || input[0] > 1)
                    return false;
                value = input[0] == 1;
                input = input[1..];
                return true;
            case Int:
                if (input.Length < 4)
                    return false;
                value = BinaryPrimitives.ReadInt32BigEndian(input);
                input = input[4..];
                return true;
            case Long:
                if (input.Length < 8)
                    return false;
                value = BinaryPrimitives.ReadInt64BigEndian(input);
                input = input[8..];
                return true;
            case Double:
                if (input.Length < 8)
                    return false;
                value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(input));
                input = input[8..];
                return true;
            case Decimal:
            {
                if (input.Length < 16)
                    return false;
                var lo = BinaryPrimitives.ReadInt32BigEndian(input);
                var mid = BinaryPrimitives.ReadInt32BigEndian(input[4..]);
                var hi = BinaryPrimitives.ReadInt32BigEndian(input[8..]);
                var flags = BinaryPrimitives.ReadInt32BigEndian(input[12..]);
                var scale = (flags >> 16) & 0xFF;
                // Only the sign bit and the scale are defined; any other bit is not a decimal this codec wrote.
                if ((flags & ~(unchecked((int)0x80000000) | 0x00FF0000)) != 0 || scale > 28)
                    return false;
                value = new decimal(lo, mid, hi, flags < 0, (byte)scale);
                input = input[16..];
                return true;
            }
            case GuidTag:
                if (input.Length < 16)
                    return false;
                value = new Guid(input[..16], bigEndian: true);
                input = input[16..];
                return true;
            case DateTimeTag:
            {
                if (input.Length < 9 || input[8] != (byte)DateTimeKind.Utc)
                    return false;
                var ticks = BinaryPrimitives.ReadInt64BigEndian(input);
                if (ticks < 0 || ticks > DateTime.MaxValue.Ticks)
                    return false;
                value = new DateTime(ticks, DateTimeKind.Utc);
                input = input[9..];
                return true;
            }
            case DateTimeOffsetTag:
            {
                if (input.Length < 10)
                    return false;
                var utcTicks = BinaryPrimitives.ReadInt64BigEndian(input);
                var minutes = BinaryPrimitives.ReadInt16BigEndian(input[8..]);
                if (Math.Abs((int)minutes) > 840)
                    return false;
                var local = utcTicks + minutes * TimeSpan.TicksPerMinute;
                if (utcTicks < 0 || utcTicks > DateTime.MaxValue.Ticks || local < 0 || local > DateTime.MaxValue.Ticks)
                    return false;
                value = new DateTimeOffset(local, TimeSpan.FromMinutes(minutes));
                input = input[10..];
                return true;
            }
            case DateOnlyTag:
            {
                if (input.Length < 4)
                    return false;
                var day = BinaryPrimitives.ReadInt32BigEndian(input);
                if (day is < 0 or > 3_652_058)
                    return false;
                value = DateOnly.FromDayNumber(day);
                input = input[4..];
                return true;
            }
            case TimeOnlyTag:
            {
                if (input.Length < 8)
                    return false;
                var ticks = BinaryPrimitives.ReadInt64BigEndian(input);
                if (ticks < 0 || ticks >= TimeSpan.TicksPerDay)
                    return false;
                value = new TimeOnly(ticks);
                input = input[8..];
                return true;
            }
            case StringTag or Bytes:
            {
                if (!TryReadLeb128(ref input, out var length) || length > input.Length)
                    return false;
                var payload = input[..length];
                input = input[length..];
                if (tag == Bytes)
                {
                    value = payload.ToArray();
                    return true;
                }
                try
                {
                    value = Strict.GetString(payload);
                    return true;
                }
                catch (DecoderFallbackException)
                {
                    return false;
                }
            }
            default:
                return false;
        }
    }

    // Minimal form only: a length that ends in a zero continuation group has a shorter form, so it is refused.
    private static bool TryReadLeb128(ref ReadOnlySpan<byte> input, out int length)
    {
        length = 0;
        var shift = 0;
        for (var i = 0; i < input.Length && i < 3; i++)
        {
            var b = input[i];
            length |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                if (i > 0 && b == 0)
                    return false;
                input = input[(i + 1)..];
                return true;
            }
            shift += 7;
        }
        return false;
    }
}
