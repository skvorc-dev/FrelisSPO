using System.Globalization;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

/// <summary>The key of a series in the counter table (card P1.F8.2b, D-87): built from CLR values, one form per value, no collisions.</summary>
public sealed class SeriesKeyTests
{
    private enum Kind { Sale = 0, Credit = 1, Big = 70000 }

    private enum Small : byte { A = 0, B = 200 }

    private enum Wide : long { Far = 5_000_000_000 }

    private static string Key(params object[] values) => SeriesKey.Build(values, "Invoice", "Number");

    [Fact]
    public void AClassWithOneSeriesHasTheEmptyKey() => Assert.Equal(string.Empty, Key());

    [Theory]
    [InlineData("DEV1", "s4:DEV1")]
    [InlineData("", "s0:")]
    [InlineData("dev1", "s4:dev1")] // case-sensitive: another series than DEV1
    [InlineData("Ž-1", "s3:Ž-1")]
    [InlineData("a b ", "s4:a b ")] // spaces are part of the value
    public void AStringIsTakenAsItIs(string value, string expected) => Assert.Equal(expected, Key(value));

    [Fact]
    public void EverySupportedTypeHasItsGoldenForm()
    {
        Assert.Equal("i4:2026", Key(2026));
        Assert.Equal("i2:-7", Key(-7));
        Assert.Equal("i10:5000000000", Key(5_000_000_000L));
        Assert.Equal("i1:0", Key(0L));
        Assert.Equal("b1:1", Key(true));
        Assert.Equal("b1:0", Key(false));
        Assert.Equal("g36:3f2504e0-4f89-11d3-9a0c-0305e82c3301", Key(Guid.Parse("3F2504E0-4F89-11D3-9A0C-0305E82C3301")));
        Assert.Equal("d10:2026-11-15", Key(new DateOnly(2026, 11, 15)));
        Assert.Equal("d10:0001-01-01", Key(DateOnly.MinValue));
        // An enum is its underlying integer, whatever that type is.
        Assert.Equal("i1:1", Key(Kind.Credit));
        Assert.Equal("i5:70000", Key(Kind.Big));
        Assert.Equal("i3:200", Key(Small.B));
        Assert.Equal("i10:5000000000", Key(Wide.Far));
    }

    [Fact]
    public void ACombinationIsTheValuesInOrder()
    {
        Assert.Equal("s4:DEV1i4:2026", Key("DEV1", 2026));
        Assert.Equal("i4:2026s4:DEV1", Key(2026, "DEV1"));
        Assert.Equal("i1:1s4:DEV1g36:00000000-0000-0000-0000-000000000001d10:2026-01-31",
            Key(Kind.Credit, "DEV1", Guid.Parse("00000000-0000-0000-0000-000000000001"), new DateOnly(2026, 1, 31)));
    }

    [Fact]
    public void TheKeyDoesNotDependOnTheStorageFormatOrTheIntegerWidthOfAValue()
    {
        // The enum is read as a CLR value: stored as an integer or as its name, the key is the same. An int and a long with one
        // value are one series, so a property widened from int to long keeps its counters.
        Assert.Equal(Key(1), Key(Kind.Credit));
        Assert.Equal(Key(2026), Key(2026L));
    }

    [Fact]
    public void TheKeyIsTheSameInEveryCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var expected = Key(-1234567, new DateOnly(2026, 11, 15), true);
            foreach (var culture in new[] { "de-DE", "hr-HR", "ar-SA", "th-TH", "fa-IR" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Assert.Equal(expected, Key(-1234567, new DateOnly(2026, 11, 15), true));
            }
            Assert.Equal("i8:-1234567d10:2026-11-15b1:1", expected);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    // Values that contain the characters of the key format: a tag, digits, a colon.
    [InlineData("a", "b:i1:1", "a:b", "i1:1")]
    [InlineData("s1:x", "y", "s1", ":xy")]
    [InlineData("", "ab", "a", "b")]
    [InlineData("1:", "", "1", ":")]
    [InlineData("s4:DEV1i4:2026", "", "DEV1", "2026")]
    public void TwoDifferentPairsOfStringsNeverHaveTheSameKey(string a1, string a2, string b1, string b2) =>
        Assert.NotEqual(Key(a1, a2), Key(b1, b2));

    [Fact]
    public void RandomPairsOfStringsFromTheKeyAlphabetNeverCollide()
    {
        // The property behind the length prefix: the key is a one-to-one function of the values. The alphabet is the characters
        // the format itself uses, where a collision would have to come from.
        const string alphabet = "s:i0123g-b";
        var random = new Random(20261115);
        string Next() => string.Concat(Enumerable.Range(0, random.Next(0, 5)).Select(_ => alphabet[random.Next(alphabet.Length)]));
        var seen = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        for (var i = 0; i < 20000; i++)
        {
            var pair = (Next(), Next());
            var key = Key(pair.Item1, pair.Item2);
            if (seen.TryGetValue(key, out var other))
                Assert.Equal(other, pair);
            else
                seen[key] = pair;
        }
        // And a string never reads as another type: "1" is not the integer 1.
        Assert.NotEqual(Key("1"), Key(1));
        Assert.NotEqual(Key("1"), Key(true));
        Assert.NotEqual(Key(1), Key(true));
    }

    [Fact]
    public void InTenantModeTheLimitIs432()
    {
        // D-88, card P1.F10.3a: the tenant column leads the counter key, so the key is shorter on every provider.
        Assert.Equal(432, SeriesKey.MaxLengthFor(tenantMode: true));
        Assert.Equal(440, SeriesKey.MaxLengthFor(tenantMode: false));
        Assert.Equal(432, SeriesKey.Build([new string('x', 427)], "Invoice", "Number", SeriesKey.TenantMaxLength).Length);

        var error = Assert.Throws<SpoValueException>(() => SeriesKey.Build([new string('x', 428)], "Invoice", "Number", SeriesKey.TenantMaxLength));
        Assert.Equal(SpoValueException.SeriesKeyTooLongCode, error.Code);
        Assert.Contains("432", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AKeyOfExactlyTheLimitIsBuiltAndOneCharacterMoreIsTheTypedError()
    {
        // "s435:" is five characters, so a text of 435 makes exactly 440.
        var fits = Key(new string('x', 435));
        Assert.Equal(SeriesKey.MaxLength, fits.Length);

        var secret = new string('q', 436);
        var error = Assert.Throws<SpoValueException>(() => Key(secret));
        Assert.Equal(("SPO1123", SpoValueException.SeriesKeyTooLongCode, "Invoice", "Number"), (error.Code, error.Code, error.Table, error.Column));
        Assert.Contains("440", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("qqqq", error.Message, StringComparison.Ordinal);
        // Several values that are too long together fail the same way.
        Assert.Throws<SpoValueException>(() => Key(new string('a', 200), new string('b', 200), new string('c', 40)));
    }

    [Theory]
    [InlineData("en", "the key of a series takes at most 440 characters")]
    [InlineData("de", "Der Schlüssel einer Serie fasst höchstens 440 Zeichen")]
    [InlineData("es", "la clave de una serie admite como máximo 440 caracteres")]
    [InlineData("hr", "ključ serije prima najviše 440 znakova")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(expected, Assert.Throws<SpoValueException>(() => Key(new string('x', 500))).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void ANullOrAnUnsupportedValueIsRefused()
    {
        Assert.Throws<ArgumentException>(() => Key(1.5m));
        Assert.Throws<ArgumentException>(() => Key(DateTime.UtcNow));
        Assert.Throws<ArgumentException>(() => SeriesKey.Build([null!], "Invoice", "Number"));
        Assert.Throws<ArgumentNullException>(() => SeriesKey.Build(null!, "Invoice", "Number"));
    }
}
