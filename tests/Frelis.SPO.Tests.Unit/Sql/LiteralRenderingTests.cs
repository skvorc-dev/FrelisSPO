using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

/// <summary>Card P1.F19.2: the text of a constant in SQL, shared by the dialects' <c>Literal</c> (the dialects' own forms are tested in each provider's project).</summary>
public sealed class LiteralRenderingTests
{
    private static readonly SchemaColumn Column = new("Name", SpoStorageType.String, false);

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("o'brien", "'o''brien'")]
    [InlineData("'; DROP TABLE x; --", "'''; DROP TABLE x; --'")]
    [InlineData("' OR '1'='1", "''' OR ''1''=''1'")]
    [InlineData("/* c */ -- ;", "'/* c */ -- ;'")]
    [InlineData("line\nbreak\ttab", "'line\nbreak\ttab'")]
    [InlineData("é中\U0001F600", "'é中\U0001F600'")]
    [InlineData("", "''")]
    public void AQuoteIsDoubledAndEveryOtherCharacterIsData(string value, string expected) =>
        Assert.Equal(expected, SqlLiteralText.Text(Column, value));

    [Fact]
    public void ABackslashIsDoubledOnlyWhereTheDialectAsksForIt()
    {
        Assert.Equal("'a\\b'", SqlLiteralText.Text(Column, "a\\b"));
        Assert.Equal("E'a\\\\b'' c'", SqlLiteralText.Text(Column, "a\\b' c", "E", escapeBackslash: true));
        Assert.Equal("N'x'", SqlLiteralText.Text(Column, "x", "N"));
    }

    // The text is made here: a lone surrogate in a test case would be changed on its way into the test runner.
    [Theory]
    [InlineData("nul", 0x0000, 0)]
    [InlineData("high", 0xD800, 0)]
    [InlineData("low", 0xDC00, 0)]
    [InlineData("reversed", 0xDC00, 0xD800)]
    public void ATextWithNoExactFormIsRefusedAndTheMessageNamesTheColumnNotTheValue(string kind, int first, int second)
    {
        var value = "secret-" + kind + "-" + (char)first + (second == 0 ? "" : ((char)second).ToString()) + "-end";
        var error = Assert.Throws<SpoQueryNotSupportedException>(() => SqlLiteralText.Text(Column, value));
        Assert.Equal("SPO1013", error.Code);
        Assert.Contains("Name", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APairOfSurrogatesIsOneCharacterAndIsKept() => Assert.True(SqlLiteralText.IsExact("a\U0001F600b"));

    [Theory]
    [InlineData(1.5, "1.5")]
    [InlineData(3.0, "3.0")]
    [InlineData(-0.25, "-0.25")]
    [InlineData(1e20, "1E+20")]
    [InlineData(0.1, "0.1")]
    public void AFloatingPointNumberReadsBackAsTheSameValueAndNeverLooksLikeAnInteger(double value, string expected) =>
        Assert.Equal(expected, SqlLiteralText.Float(Column, value));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANumberThatIsNotFiniteIsRefused(double value) =>
        Assert.Throws<SpoQueryNotSupportedException>(() => SqlLiteralText.Float(Column, value));

    [Fact]
    public void WholeNumbersAreInvariantDigitsAndTheSmallestLongIsASum()
    {
        Assert.Equal("-42", SqlLiteralText.Integer(Column, -42L));
        Assert.Equal("7", SqlLiteralText.Integer(Column, 7));
        Assert.Equal("(-9223372036854775807 - 1)", SqlLiteralText.Integer(Column, long.MinValue));
        Assert.Equal("9223372036854775807", SqlLiteralText.Integer(Column, long.MaxValue));
        Assert.Throws<SpoQueryNotSupportedException>(() => SqlLiteralText.Integer(Column, "7"));
    }

    [Fact]
    public void ADecimalKeepsItsScaleAndTheDialectCanTypeIt()
    {
        Assert.Equal("12.50", SqlLiteralText.Decimal(12.50m));
        Assert.Equal("-0.01", SqlLiteralText.Decimal(-0.01m));
        Assert.Equal((4, 2), SqlLiteralText.Size(12.50m));
        Assert.Equal((3, 2), SqlLiteralText.Size(0.01m));
        Assert.Equal((1, 0), SqlLiteralText.Size(0m));
        Assert.Equal((10, 0), SqlLiteralText.Size(-1234567890m));
    }

    [Fact]
    public void AMomentAndATimeAreExactToTheMicrosecondOrRefused()
    {
        var moment = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234560);
        Assert.Equal("2026-01-02T03:04:05.123456", SqlLiteralText.Timestamp(Column, moment));
        Assert.Throws<SpoQueryNotSupportedException>(() => SqlLiteralText.Timestamp(Column, moment.AddTicks(1)));
        Assert.Equal("2026-02-03", SqlLiteralText.Date(new DateOnly(2026, 2, 3)));
        Assert.Equal("04:05:06.123450", SqlLiteralText.Time(Column, new TimeOnly(4, 5, 6).Add(TimeSpan.FromTicks(1234500))));
        Assert.Throws<SpoQueryNotSupportedException>(() => SqlLiteralText.Time(Column, new TimeOnly(1)));
    }

    [Fact]
    public void BytesAreUpperCaseHexadecimal() => Assert.Equal("00FFA0", SqlLiteralText.Hex([0, 255, 160]));

    [Fact]
    public void TwoDifferentListsOfPartsNeverGiveTheSameCombinedKey()
    {
        Assert.NotEqual(SpoViewKey.Of("a|b", "c"), SpoViewKey.Of("a", "b|c"));
        Assert.Equal("a\\|b|c", SpoViewKey.Of("a|b", "c"));
        Assert.Equal("a|b\\|c", SpoViewKey.Of("a", "b|c"));
        Assert.Equal("7|\\N|x", SpoViewKey.Of<int, string?, string>(7, null, "x"));

        // Every pair and triple of awkward parts gives its own text: the key is a canonical form, not just two separated texts.
        string[] parts = ["", "a", "|", "\\", "\\|", "a|", "|a", "\\N", "N", "\uFF5C", "\uFF3C", "\uFF07"];
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var first in parts)
            foreach (var second in parts)
            {
                Assert.True(seen.TryAdd(SpoViewKey.Of(first, second), $"{first}/{second}"), $"({first}, {second}) collides with ({seen.GetValueOrDefault(SpoViewKey.Of(first, second))})");
                foreach (var third in parts)
                    Assert.True(seen.TryAdd(SpoViewKey.Of(first, second, third), $"{first}/{second}/{third}"), $"({first}, {second}, {third}) collides");
            }

        var id = new Guid("0199E3B0-19A4-7C00-8000-00000000C001");
        Assert.Equal("0199e3b0-19a4-7c00-8000-00000000c001|2026", SpoViewKey.Of(id, 2026));
    }
}
