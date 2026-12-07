using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class CursorValueCodecTests
{
    private static byte[] Bytes(object? value, bool strict = true)
    {
        var writer = new ByteWriter();
        Assert.True(CursorValueCodec.TryWrite(writer, value, strict));
        return writer.ToArray();
    }

    private static object? Read(byte[] bytes, byte tag, bool nullable = false)
    {
        ReadOnlySpan<byte> input = bytes;
        Assert.True(CursorValueCodec.TryRead(ref input, tag, nullable, out var value));
        Assert.True(input.IsEmpty);
        return value;
    }

    private static bool TryRead(byte[] bytes, byte tag, bool nullable = false)
    {
        ReadOnlySpan<byte> input = bytes;
        return CursorValueCodec.TryRead(ref input, tag, nullable, out _) && input.IsEmpty;
    }

    public static TheoryData<object, byte> RoundTrips => new()
    {
        { true, CursorValueCodec.Bool }, { false, CursorValueCodec.Bool },
        { int.MinValue, CursorValueCodec.Int }, { 0, CursorValueCodec.Int }, { int.MaxValue, CursorValueCodec.Int },
        { long.MinValue, CursorValueCodec.Long }, { long.MaxValue, CursorValueCodec.Long },
        { 1.5d, CursorValueCodec.Double }, { -0.0d, CursorValueCodec.Double }, { double.MaxValue, CursorValueCodec.Double },
        { 1.5m, CursorValueCodec.Decimal }, { 1.50m, CursorValueCodec.Decimal }, { -0.000001m, CursorValueCodec.Decimal }, { decimal.MaxValue, CursorValueCodec.Decimal },
        { Guid.Parse("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d01"), CursorValueCodec.GuidTag },
        { new DateTime(2026, 11, 22, 10, 30, 0, DateTimeKind.Utc), CursorValueCodec.DateTimeTag },
        { new DateTimeOffset(2026, 11, 22, 10, 30, 0, TimeSpan.FromHours(2)), CursorValueCodec.DateTimeOffsetTag },
        { new DateOnly(2026, 11, 22), CursorValueCodec.DateOnlyTag },
        { new TimeOnly(23, 59, 59, 999), CursorValueCodec.TimeOnlyTag },
        { string.Empty, CursorValueCodec.StringTag }, { "Zażółć gęślą jaźń šđčćž", CursorValueCodec.StringTag }, { new string('x', 300), CursorValueCodec.StringTag },
        { new byte[] { 1, 2, 0 }, CursorValueCodec.Bytes },
    };

    [Theory]
    [MemberData(nameof(RoundTrips))]
    public void EveryTypeRoundTripsExactly(object value, byte tag)
    {
        var read = Read(Bytes(value), tag);
        if (value is byte[] bytes)
            Assert.Equal(bytes, (byte[])read!);
        else if (value is decimal m)
            Assert.Equal(decimal.GetBits(m), decimal.GetBits((decimal)read!)); // the scale is kept
        else if (value is double d)
            Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits((double)read!));
        else
            Assert.Equal(value, read);
    }

    [Fact]
    public void ThePinnedBytesDoNotChange()
    {
        Assert.Equal("0633221100554477668899aabbccddeeff", Convert.ToHexString(Bytes(new Guid("33221100-5544-7766-8899-aabbccddeeff"))).ToLowerInvariant());
        Assert.Equal("02000000ff", Convert.ToHexString(Bytes(255)).ToLowerInvariant());
        Assert.Equal("030000000000000100", Convert.ToHexString(Bytes(256L)).ToLowerInvariant());
        Assert.Equal("0b026162", Convert.ToHexString(Bytes("ab")).ToLowerInvariant());
        Assert.Equal("0c030100 00".Replace(" ", string.Empty), Convert.ToHexString(Bytes(new byte[] { 1, 0, 0 })).ToLowerInvariant()); // trailing 0x00 is kept
        Assert.Equal("01" + "01", Convert.ToHexString(Bytes(true)).ToLowerInvariant());
        // 1.50m keeps its scale; 1.5m does not have it.
        Assert.NotEqual(Convert.ToHexString(Bytes(1.5m)), Convert.ToHexString(Bytes(1.50m)));
        // A DateTime carries its kind, a DateTimeOffset its offset in minutes: +02:00 is 120.
        var ticks = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(ticks, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)).UtcTicks);
        Assert.Equal("08" + Convert.ToHexString(ticks) + "0078", Convert.ToHexString(Bytes(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)))));
        Assert.Equal("0a" + "0000000000000000", Convert.ToHexString(Bytes(TimeOnly.MinValue)).ToLowerInvariant());
        Assert.Equal("0900000000", Convert.ToHexString(Bytes(DateOnly.MinValue)).ToLowerInvariant());
    }

    [Fact]
    public void AFingerprintNormalizesWhatAComparisonCannotTell()
    {
        Assert.Equal(Bytes(1.5m, strict: false), Bytes(1.50m, strict: false));
        Assert.Equal(Bytes(0.0, strict: false), Bytes(-0.0, strict: false));
        Assert.NotEqual(Bytes(0.0), Bytes(-0.0)); // a cursor keeps the bits it read
    }

    [Fact]
    public void ACursorRefusesALocalTimeAndAFingerprintWritesAnyKind()
    {
        var local = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local);
        Assert.False(CursorValueCodec.TryWrite(new ByteWriter(), local, strict: true));
        Assert.True(CursorValueCodec.TryWrite(new ByteWriter(), local, strict: false));
        Assert.False(CursorValueCodec.TryWrite(new ByteWriter(), "\ud800", strict: true)); // a lone surrogate has no UTF-8
        Assert.False(CursorValueCodec.TryWrite(new ByteWriter(), new object(), strict: true));
    }

    [Fact]
    public void ANullIsReadOnlyWhereTheKeyCanBeNull()
    {
        Assert.Null(Read(Bytes(null), CursorValueCodec.Int, nullable: true));
        Assert.False(TryRead(Bytes(null), CursorValueCodec.Int, nullable: false));
    }

    [Fact]
    public void MalformedPayloadsAreRejected()
    {
        Assert.False(TryRead([], CursorValueCodec.Int));
        Assert.False(TryRead([CursorValueCodec.Int, 0, 0], CursorValueCodec.Int)); // short
        Assert.False(TryRead([.. Bytes(1), 0], CursorValueCodec.Int)); // trailing byte
        Assert.False(TryRead(Bytes(1L), CursorValueCodec.Int)); // another tag
        Assert.False(TryRead([CursorValueCodec.Bool, 2], CursorValueCodec.Bool));
        Assert.False(TryRead([CursorValueCodec.StringTag, 0x80, 0x00], CursorValueCodec.StringTag)); // a non-minimal length
        Assert.False(TryRead([CursorValueCodec.StringTag, 5, 0x61], CursorValueCodec.StringTag)); // a length past the end
        Assert.False(TryRead([CursorValueCodec.StringTag, 1, 0xC3], CursorValueCodec.StringTag)); // not UTF-8
        Assert.False(TryRead([CursorValueCodec.Bytes, 0x80, 0x00], CursorValueCodec.Bytes));
        var decimalBits = Bytes(1.5m);
        decimalBits[1 + 12] |= 0x01; // a reserved flag bit
        Assert.False(TryRead(decimalBits, CursorValueCodec.Decimal));
        var scale = Bytes(1m);
        scale[1 + 13] = 29;
        Assert.False(TryRead(scale, CursorValueCodec.Decimal));
        var kind = Bytes(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        kind[^1] = (byte)DateTimeKind.Local;
        Assert.False(TryRead(kind, CursorValueCodec.DateTimeTag));
        var offset = Bytes(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        offset[^2] = 0x7F; // 32 000 minutes
        Assert.False(TryRead(offset, CursorValueCodec.DateTimeOffsetTag));
        Assert.False(TryRead([CursorValueCodec.TimeOnlyTag, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], CursorValueCodec.TimeOnlyTag));
        Assert.False(TryRead([CursorValueCodec.DateOnlyTag, 0xFF, 0xFF, 0xFF, 0xFF], CursorValueCodec.DateOnlyTag));
    }

    [Fact]
    public void TheTagOfAKeyFollowsItsStorageType()
    {
        Assert.Equal(CursorValueCodec.Int, CursorValueCodec.TagOf(SpoStorageType.Int32));
        Assert.Equal(CursorValueCodec.Long, CursorValueCodec.TagOf(SpoStorageType.Int64));
        Assert.Equal(CursorValueCodec.StringTag, CursorValueCodec.TagOf(SpoStorageType.String));
    }
}
