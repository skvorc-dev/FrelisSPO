using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>
/// The plain bytes of a protected value (card P1.F16.2a, D-93), version 1. The hex vectors were computed outside this code base; a
/// change to one of them is a change of the stored format and needs a new version.
/// </summary>
public sealed class PlainFormTests
{
    private enum Tiny : byte { Top = 200 }
    private enum Signed : sbyte { Below = -2 }
    private enum Short : short { Below = -2 }
    private enum UShort : ushort { Top = 65000 }
    private enum Plain { Below = -2 }
    private enum UInt : uint { Top = 4_000_000_000 }
    private enum Long : long { Wide = 0x0102030405060708 }

    private const long Ticks = 639313650151234567; // 2026-11-27 08:30:15.1234567

    public static TheoryData<object, string> Vectors => new()
    {
        { true, "01" },
        { false, "00" },
        { -2, "fffffffe" },
        { 0x0102030405060708L, "0102030405060708" },
        { 1.5d, "3ff8000000000000" },
        { -0.0d, "8000000000000000" },
        { -1.50m, "00000096000000000000000080020000" },
        { decimal.MaxValue, "ffffffffffffffffffffffff00000000" },
        { new Guid("00112233-4455-6677-8899-aabbccddeeff"), "00112233445566778899aabbccddeeff" },
        { new DateOnly(2026, 11, 27), "000b4a6a" },
        { new DateTime(Ticks, DateTimeKind.Utc), "08df4c60a9529c07" },
        { new DateTimeOffset(Ticks, TimeSpan.FromMinutes(330)), "08df4c60a9529c07014a" },
        { new DateTimeOffset(Ticks, TimeSpan.FromHours(-12)), "08df4c60a9529c07fd30" },
        { "", "00000000000000000000000000000000" },
        { "Ada", "00000003416461000000000000000000" },
        { "Žó€\U0001F600", "0000000bc5bdc3b3e282acf09f988000" },
        { "abcdefghijkl", "0000000c6162636465666768696a6b6c" },
        { "abcdefghijklm", "0000000d6162636465666768696a6b6c6d000000000000000000000000000000" },
        { new byte[] { 1, 2, 3 }, "00000003010203000000000000000000" },
        { Tiny.Top, "c8" },
        { Signed.Below, "fe" },
        { Short.Below, "fffe" },
        { UShort.Top, "fde8" },
        { Plain.Below, "fffffffe" },
        { UInt.Top, "ee6b2800" },
        { Long.Wide, "0102030405060708" },
    };

    private static Type? Underlying(Type type) => type.IsEnum ? Enum.GetUnderlyingType(type) : null;

    [Theory]
    [MemberData(nameof(Vectors))]
    public void AValueHasExactlyTheCommittedBytesAndReadsBack(object value, string hex)
    {
        var type = value.GetType();

        Assert.Equal(hex, Convert.ToHexStringLower(PlainForm.Write(value, type, Underlying(type))));
        var read = PlainForm.Read(Convert.FromHexString(hex), type, Underlying(type));
        Assert.IsType(type, read);
        Assert.Equal(value, read);
    }

    [Theory]
    [InlineData(typeof(bool), "02")]
    [InlineData(typeof(bool), "0001")]
    [InlineData(typeof(int), "000000")]
    [InlineData(typeof(int), "0000000000")]
    [InlineData(typeof(long), "00000000")]
    [InlineData(typeof(double), "00")]
    [InlineData(typeof(decimal), "000000960000000000000000001d0000")] // a scale of 29
    [InlineData(typeof(decimal), "00000096000000000000000000000001")] // unused flag bits
    [InlineData(typeof(decimal), "00000096")]
    [InlineData(typeof(Guid), "00112233")]
    [InlineData(typeof(DateOnly), "ffffffff")]
    [InlineData(typeof(DateOnly), "7fffffff")]
    [InlineData(typeof(DateTime), "ffffffffffffffff")]
    [InlineData(typeof(DateTime), "7fffffffffffffff")]
    [InlineData(typeof(DateTimeOffset), "08df4c60a9529c070349")] // an offset of 841 minutes
    [InlineData(typeof(DateTimeOffset), "0000000000000000003c")] // the moment before the first one
    [InlineData(typeof(DateTimeOffset), "08df4c60a9529c07")]
    [InlineData(typeof(string), "")]
    [InlineData(typeof(string), "00000003416461")] // no padding
    [InlineData(typeof(string), "00000003416461000000000000000001")] // padding that is not zero
    [InlineData(typeof(string), "0000000341646100000000000000000000000000000000000000000000000000")] // a block too many
    [InlineData(typeof(string), "ffffffff000000000000000000000000")] // a negative length
    [InlineData(typeof(string), "0000000d000000000000000000000000")] // a length past the end
    [InlineData(typeof(string), "00000001ff0000000000000000000000")] // not UTF-8
    [InlineData(typeof(byte[]), "7fffffff000000000000000000000000")]
    public void BytesThatAreNoPlainFormAreRefused(Type type, string hex) =>
        Assert.Throws<FormatException>(() => PlainForm.Read(Convert.FromHexString(hex), type, null));

    [Fact]
    public void AnEnumOfAnotherWidthIsRefused() =>
        Assert.Throws<FormatException>(() => PlainForm.Read([1], typeof(Plain), typeof(int)));

    [Fact]
    public void ATypeWithoutAPlainFormIsRefused()
    {
        Assert.Throws<NotSupportedException>(() => PlainForm.Write(1.5f, typeof(float), null));
        Assert.Throws<NotSupportedException>(() => PlainForm.Write((short)1, typeof(short), null));
        Assert.Throws<NotSupportedException>(() => PlainForm.Read([0, 1], typeof(short), null));
    }

    [Fact]
    public void WritingDoesNotHandOutTheCallersArray()
    {
        byte[] value = [9, 9, 9];

        var plain = PlainForm.Write(value, typeof(byte[]), null);
        Array.Clear(plain);

        Assert.Equal([9, 9, 9], value);
    }
}
