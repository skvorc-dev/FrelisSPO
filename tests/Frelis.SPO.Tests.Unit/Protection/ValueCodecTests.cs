using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>
/// The value codec (card P1.F16.2a, D-93). The golden vectors were computed outside this code base from the construction in the
/// card; a change to one of them is a change of the stored format and needs a new version.
/// </summary>
public sealed class ValueCodecTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly Guid KeyId = new("0190f7c2-1111-7abc-8def-0123456789ab");
    private static readonly Guid Tenant = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Company = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly EntityId Entity = new(new Guid("7a1c5e10-0000-4000-8000-000000000001"));
    private static readonly Guid Row = new("0190f7c2-2222-7abc-8def-0123456789ab");

    private static byte[] Bound() => BoundData.Create(Tenant, Company, Entity, 5, Row);

    // The salt of the vectors is 20..3f and their nonce a0..ab.
    private static ValueCodec Fixed() => new(destination =>
    {
        var first = destination.Length == CipherHeader.SaltLength ? 0x20 : 0xa0;
        for (var i = 0; i < destination.Length; i++)
            destination[i] = (byte)(first + i);
    });

    private static ValueCodec.Field Field(Type type, int? maxLength = null, (int Precision, int Scale)? size = null) =>
        new("App.Customer", "Customer", "Secret",
            new PropertyMetadata(5, "Secret", type, true, type.IsEnum ? Enum.GetUnderlyingType(type) : null)
            {
                MaxLength = maxLength,
                Precision = size?.Precision,
                Scale = size?.Scale,
            });

    private static object RoundTrip(object value, ValueCodec.Field field)
    {
        var codec = new ValueCodec();
        var stored = codec.Encrypt(field, value, KeyId, Key, Bound());
        return codec.Decrypt(field, stored, KeyId, Key, Bound());
    }

    [Fact]
    public void TheBoundDataHasExactlyTheCommittedBytes()
    {
        Assert.Equal(
            "0111111111222233334444555555555555aaaaaaaabbbbccccddddeeeeeeeeeeee7a1c5e100000400080000000000000010000000530313930663763322d323232322d376162632d386465662d303132333435363738396162",
            Convert.ToHexStringLower(Bound()));
        Assert.Equal(
            "0100000000000000000000000000000000000000000000000000000000000000007a1c5e100000400080000000000000017fffffff2d3432",
            Convert.ToHexStringLower(BoundData.Create(Guid.Empty, Guid.Empty, Entity, int.MaxValue, -42)));
        Assert.Equal(
            Convert.ToHexStringLower(BoundData.Create(Guid.Empty, Guid.Empty, Entity, int.MaxValue, -42)),
            Convert.ToHexStringLower(BoundData.Create(Guid.Empty, Guid.Empty, Entity, int.MaxValue, -42L)));
        Assert.Equal(
            "0111111111222233334444555555555555000000000000000000000000000000007a1c5e1000004000800000000000000100000001c5a0696672612de282ac",
            Convert.ToHexStringLower(BoundData.Create(Tenant, Guid.Empty, Entity, 1, "Šifra-€")));
    }

    [Fact]
    public void ARowKeyThatIsNoKeyOrNoUnicodeIsRefused()
    {
        Assert.Throws<ArgumentException>(() => BoundData.Create(Tenant, Company, Entity, 5, 1.5m));
        var error = Assert.Throws<ArgumentException>(() => BoundData.Create(Tenant, Company, Entity, 5, "MARKER\uD800"));
        Assert.DoesNotContain("MARKER", error.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => BoundData.Create(Tenant, Company, Entity, 0, Row));
    }

    [Fact]
    public void TheKeyOfAValueIsTheCommittedDerivation()
    {
        byte[] salt = [.. Enumerable.Range(32, 32).Select(i => (byte)i)];
        var derived = new byte[32];

        ValueCodec.DeriveValueKey(Key, salt, Bound(), derived);

        Assert.Equal("d3aed798eb809ede33a74cb71fe6b63bde503ea561adaed5a6da8078c4e874f4", Convert.ToHexStringLower(derived));
    }

    private const string Header =
        "010190f7c211117abc8def0123456789ab202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3fa0a1a2a3a4a5a6a7a8a9aaab";

    public static TheoryData<string, object, object, string> Vectors => new()
    {
        { "guid-row", "Ada", "Ada", "7d1711db342de1e5b119c84b4090820f1c23009989a48d9d7734894593428c34" },
        { "negative-row", 42, 42, "80055d3fd4cdb7a854d00d9a95eda143134b6995" },
        { "guid-row", 1234.5m, 1234.50m, "7d16f3e2754980e5b119c84b4092820fb79c54ba9e98ee08c476d3f64cdeba6e" },
        { "string-row", true, true, "796e5f3070ac82d8eccbc68027d9ddbf1b" },
    };

    [Theory]
    [MemberData(nameof(Vectors))]
    public void AStoredValueHasExactlyTheCommittedBytes(string row, object value, object read, string cipherAndTag)
    {
        var bound = row switch
        {
            "guid-row" => Bound(),
            "negative-row" => BoundData.Create(Guid.Empty, Guid.Empty, Entity, int.MaxValue, -42),
            _ => BoundData.Create(Tenant, Guid.Empty, Entity, 1, "Šifra-€"),
        };
        var field = Field(value.GetType(), size: value is decimal ? (18, 2) : null);

        var stored = Fixed().Encrypt(field, value, KeyId, Key, bound);

        Assert.Equal(Header + cipherAndTag, Convert.ToHexStringLower(stored));
        var back = new ValueCodec().Decrypt(field, Convert.FromHexString(Header + cipherAndTag), KeyId, Key, bound);
        Assert.Equal(read, back);
        Assert.Equal(read.ToString(), back.ToString());
    }

    private enum Level : short { Low = short.MinValue, High = short.MaxValue }

    public static TheoryData<object> Values => new()
    {
        "", "Ada", "a\0b", "Žó€\U0001F600", new string('x', 100_000),
        Array.Empty<byte>(), new byte[] { 0 }, Enumerable.Range(0, 4_000_000).Select(i => (byte)i).ToArray(),
        true, false,
        int.MinValue, int.MaxValue, 0, long.MinValue, long.MaxValue,
        decimal.MinValue, decimal.MaxValue, 0.0000000000000000000000000001m, 1.500m, 0.00m, decimal.Negate(0.0m),
        double.MinValue, double.MaxValue, double.Epsilon, double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0d,
        Guid.Empty, new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"),
        DateOnly.MinValue, DateOnly.MaxValue,
        DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
        DateTimeOffset.MinValue, DateTimeOffset.MaxValue,
        new DateTimeOffset(2026, 11, 27, 8, 30, 0, TimeSpan.FromHours(14)), new DateTimeOffset(2026, 11, 27, 8, 30, 0, TimeSpan.FromHours(-14)),
        Level.Low, Level.High, DayOfWeek.Saturday,
    };

    [Theory]
    [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
    public void EveryValueReadsBackExactly(object value)
    {
        var back = RoundTrip(value, Field(value.GetType()));

        Assert.IsType(value.GetType(), back);
        switch (value)
        {
            // Equality alone would lose the scale, the sign of zero and the offset.
            case decimal number:
                Assert.Equal(decimal.GetBits(number), decimal.GetBits((decimal)back));
                break;
            case double number:
                Assert.Equal(BitConverter.DoubleToInt64Bits(number), BitConverter.DoubleToInt64Bits((double)back));
                break;
            case DateTimeOffset moment:
                Assert.True(moment.EqualsExact((DateTimeOffset)back));
                break;
            case DateTime time:
                Assert.Equal((time.Ticks, DateTimeKind.Utc), (((DateTime)back).Ticks, ((DateTime)back).Kind));
                break;
            default:
                Assert.Equal(value, back);
                break;
        }
    }

    private static SpoCiphertextInvalidException Refused(ValueCodec.Field field, byte[] stored, byte[] bound, Guid? keyId = null, byte[]? key = null)
    {
        var error = Assert.Throws<SpoCiphertextInvalidException>(() => new ValueCodec().Decrypt(field, stored, keyId ?? KeyId, key ?? Key, bound));
        Assert.Equal(("SPO1316", "App.Customer", "Secret"), (error.Code, error.Entity, error.Property));
        Assert.Null(error.InnerException);
        return error;
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("company")]
    [InlineData("entity")]
    [InlineData("field")]
    [InlineData("row")]
    public void AValueMovedAnywhereElseDoesNotDecrypt(string changed)
    {
        var field = Field(typeof(string));
        var stored = new ValueCodec().Encrypt(field, "Ada", KeyId, Key, Bound());
        var other = new Guid("22222222-2222-2222-2222-222222222222");

        var moved = BoundData.Create(
            changed == "tenant" ? other : Tenant,
            changed == "company" ? other : Company,
            changed == "entity" ? new EntityId(other) : Entity,
            changed == "field" ? 6 : 5,
            changed == "row" ? other : Row);

        Refused(field, stored, moved);
    }

    [Fact]
    public void AFlippedBitAnywhereIsRefused()
    {
        var field = Field(typeof(string));
        var stored = new ValueCodec().Encrypt(field, "Ada", KeyId, Key, Bound());

        // Version, key id, salt, nonce, ciphertext and tag: every byte, its lowest and its highest bit.
        for (var i = 0; i < stored.Length; i++)
            foreach (var bit in (byte[])[0x01, 0x80])
            {
                var damaged = (byte[])stored.Clone();
                damaged[i] ^= bit;
                Refused(field, damaged, Bound());
            }
    }

    [Fact]
    public void ACutOffOrLongerValueIsRefused()
    {
        var field = Field(typeof(string));
        var stored = new ValueCodec().Encrypt(field, "Ada", KeyId, Key, Bound());

        for (var length = 0; length < stored.Length; length++)
            Refused(field, stored[..length], Bound());
        Refused(field, [.. stored, 0], Bound());
    }

    [Fact]
    public void AnotherKeyOrKeyIdIsRefused()
    {
        var field = Field(typeof(string));
        var stored = new ValueCodec().Encrypt(field, "Ada", KeyId, Key, Bound());

        Refused(field, stored, Bound(), key: new byte[32]);
        Refused(field, stored, Bound(), keyId: Guid.Empty);
    }

    [Fact]
    public void AGoodTagOverBytesOfAnotherTypeIsRefused()
    {
        var stored = new ValueCodec().Encrypt(Field(typeof(string)), "Ada", KeyId, Key, Bound());

        Refused(Field(typeof(int)), stored, Bound());
    }

    [Fact]
    public void TheKeyIdIsReadFromTheHeader()
    {
        var field = Field(typeof(int));
        var stored = new ValueCodec().Encrypt(field, 1, KeyId, Key, Bound());

        Assert.Equal(KeyId, ValueCodec.ReadKeyId(field, stored));
        Assert.Throws<SpoCiphertextInvalidException>(() => ValueCodec.ReadKeyId(field, [2, .. stored[1..]]));
        Assert.Throws<SpoCiphertextInvalidException>(() => ValueCodec.ReadKeyId(field, []));
    }

    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(0)]
    public void AKeyOfAnotherLengthIsRefused(int length)
    {
        var codec = new ValueCodec();

        Assert.Throws<ArgumentException>(() => codec.Encrypt(Field(typeof(int)), 1, KeyId, new byte[length], Bound()));
        Assert.Throws<ArgumentException>(() => codec.Decrypt(Field(typeof(int)), new byte[100], KeyId, new byte[length], Bound()));
    }

    [Fact]
    public void TwoEncryptionsOfOneValueDifferAndUseDifferentKeys()
    {
        var codec = new ValueCodec();
        var field = Field(typeof(string));

        var first = codec.Encrypt(field, "Ada", KeyId, Key, Bound());
        var second = codec.Encrypt(field, "Ada", KeyId, Key, Bound());

        Assert.NotEqual(first, second);
        Assert.NotEqual(CipherHeader.Salt(first).ToArray(), CipherHeader.Salt(second).ToArray());
        Assert.NotEqual(CipherHeader.Nonce(first).ToArray(), CipherHeader.Nonce(second).ToArray());
        var (one, two) = (new byte[32], new byte[32]);
        ValueCodec.DeriveValueKey(Key, CipherHeader.Salt(first), Bound(), one);
        ValueCodec.DeriveValueKey(Key, CipherHeader.Salt(second), Bound(), two);
        Assert.NotEqual(one, two);
    }

    [Fact]
    public void ShortTextsGrowInStepsOfSixteenBytes()
    {
        var codec = new ValueCodec();
        var field = Field(typeof(string));

        for (var length = 1; length <= 40; length++)
        {
            var stored = codec.Encrypt(field, new string('a', length), KeyId, Key, Bound());

            // 4 bytes of length and the text, rounded up to 16, between the 61 bytes of the header and the 16 of the tag.
            var block = length <= 12 ? 16 : length <= 28 ? 32 : 48;
            Assert.Equal(61 + block + 16, stored.Length);
        }
    }

    [Fact]
    public void ADecimalWithADeclaredSizeIsReadWithItsScale()
    {
        var back = (decimal)RoundTrip(1.5m, Field(typeof(decimal), size: (10, 2)));

        Assert.Equal("1.50", back.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheEncodingDoesNotDependOnTheCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            AStoredValueHasExactlyTheCommittedBytes("negative-row", 42, 42, "80055d3fd4cdb7a854d00d9a95eda143134b6995");
            TheBoundDataHasExactlyTheCommittedBytes();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    public static TheoryData<string, object, string> Refusals => new()
    {
        { SpoValueException.TextTooLongCode, "MARKER-too-long", "string" },
        { SpoValueException.DecimalNotRepresentableCode, 98765.4321m, "decimal" },
        { SpoValueException.DateTimeNotUtcCode, new DateTime(2031, 3, 17, 4, 5, 6, DateTimeKind.Local), "time" },
        { SpoValueException.DateTimeNotUtcCode, new DateTime(2031, 3, 17, 4, 5, 6, DateTimeKind.Unspecified), "time" },
        { SpoValueException.TextNotUnicodeCode, "MARK\uD800", "surrogate" },
    };

    [Theory]
    [MemberData(nameof(Refusals), DisableDiscoveryEnumeration = true)]
    public void AValueAPlainColumnWouldRefuseIsRefusedBeforeItIsEncrypted(string code, object value, string kind)
    {
        var field = Field(value.GetType(), maxLength: kind == "string" ? 4 : null, size: kind == "decimal" ? (6, 2) : null);
        var encrypted = false;
        var codec = new ValueCodec(_ => encrypted = true);

        var error = Assert.Throws<SpoValueException>(() => codec.Encrypt(field, value, KeyId, Key, Bound()));

        Assert.Equal((code, "Customer", "Secret"), (error.Code, error.Table, error.Column));
        Assert.False(encrypted);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("MARK", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<![0-9A-Za-z_])98765(?![0-9A-Za-z_])", error.ToString());
        Assert.DoesNotMatch(@"(?<!line )(?<![0-9A-Za-z_])2031(?![0-9A-Za-z_])", error.ToString()); // a stack-trace line number is not the value
        Assert.DoesNotContain("D800", error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoErrorShowsAValueAKeyOrAByteOfOne()
    {
        const string marker = "MARKER-SECRET-4711";
        var key = Encoding.ASCII.GetBytes("KEY-MARKER-0123456789-ABCDEFGHIJ");
        var codec = new ValueCodec();
        var field = Field(typeof(string));
        var stored = codec.Encrypt(field, marker, KeyId, key, Bound());
        var damaged = (byte[])stored.Clone();
        damaged[^1] ^= 1;

        var errors = new Exception[]
        {
            Assert.Throws<SpoCiphertextInvalidException>(() => codec.Decrypt(field, damaged, KeyId, key, Bound())),
            Assert.Throws<SpoCiphertextInvalidException>(() => codec.Decrypt(Field(typeof(int)), stored, KeyId, key, Bound())),
            Assert.Throws<SpoCiphertextInvalidException>(() => codec.Decrypt(field, stored, Guid.Empty, key, Bound())),
            Assert.Throws<ArgumentException>(() => codec.Encrypt(field, marker, KeyId, key.AsSpan(0, 31), Bound())),
        };

        string[] secrets =
        [
            marker, "KEY-MARKER", Convert.ToHexString(key), Convert.ToBase64String(key),
            Convert.ToHexString(Encoding.UTF8.GetBytes(marker)), Convert.ToBase64String(Encoding.UTF8.GetBytes(marker)),
            Convert.ToHexString(stored), Convert.ToBase64String(stored), Convert.ToHexString(stored, stored.Length - 16, 16),
        ];
        foreach (var error in errors)
        {
            Assert.Null(error.InnerException);
            Assert.Empty(error.Data);
            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
