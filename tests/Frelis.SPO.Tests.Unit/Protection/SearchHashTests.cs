using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>
/// The keyed hash of searchable fields (card P1.F16.5, D-93). The golden vectors were computed outside this code base with HMAC-SHA256 over the bytes the
/// documentation names; a change to one of them is a change of the stored format.
/// </summary>
public sealed class SearchHashTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly byte[] OtherKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    private static PropertyMetadata Property(Type type, SpoNormalize normalize = SpoNormalize.None) =>
        new(5, "Email", type, true, null) { Protection = new ProtectionMetadata(true, searchable: true, normalize: normalize) };

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    [Fact]
    public void TheHashHasTheCommittedBytes()
    {
        var text = Property(typeof(string), SpoNormalize.TrimCaseFold);
        Assert.Equal("6920b750dc993db10cef23395e1077f9ff129aa91c0c02a4a2c7bb41d44bc371", Hex(SearchHash.Compute(Key, text, " Alice@Example.test ", "T", "C")));
        Assert.Equal("b3d0fb56c4f00f2a9fc4c4f110bc6aee429d95ed21de0ace170486220266d824", Hex(SearchHash.Compute(OtherKey, text, "alice@example.test", "T", "C")));
        Assert.Equal("6f47feee1db4250ba6824334485fdf0da91bbe60bd0ac63099bb590e47f41ac8", Hex(SearchHash.Compute(Key, Property(typeof(int)), 7, "T", "C")));
        Assert.Equal("d38b42096d80f45f826b44a9d5607de72496a415d3f4a1a8c88e3bb9da8dc1cb", Hex(SearchHash.Compute(Key, Property(typeof(string)), "", "T", "C")));
        Assert.Equal("9e18a01004a814036fb6d11befb13bc49a19119058bb39396902fb4a37751f36", Hex(SearchHash.Compute(Key, Property(typeof(decimal)), 1.50m, "T", "C")));
    }

    [Fact]
    public void ADecimalHasOneHashWhateverItsScaleAndTheOtherTypesNormalizeTheirEquals()
    {
        var decimals = Property(typeof(decimal));
        Assert.Equal(SearchHash.Compute(Key, decimals, 1.5m, "T", "C"), SearchHash.Compute(Key, decimals, 1.500000m, "T", "C"));
        Assert.NotEqual(SearchHash.Compute(Key, decimals, 1.5m, "T", "C"), SearchHash.Compute(Key, decimals, 1.51m, "T", "C"));
        var doubles = Property(typeof(double));
        Assert.Equal(SearchHash.Compute(Key, doubles, 0d, "T", "C"), SearchHash.Compute(Key, doubles, -0d, "T", "C"));
        var moments = Property(typeof(DateTimeOffset));
        Assert.Equal(
            SearchHash.Compute(Key, moments, new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(1)), "T", "C"),
            SearchHash.Compute(Key, moments, new DateTimeOffset(2026, 1, 1, 11, 0, 0, TimeSpan.Zero), "T", "C"));
    }

    [Fact]
    public void AnotherKeyGivesAnotherHashSoTenantsNeverMatch()
    {
        var text = Property(typeof(string));
        Assert.NotEqual(SearchHash.Compute(Key, text, "same", "T", "C"), SearchHash.Compute(OtherKey, text, "same", "T", "C"));
    }

    [Fact]
    public void ARefusedValueNeverQuotesTheValue()
    {
        const string marker = "MARKER-lone-surrogate";
        var text = Property(typeof(string), SpoNormalize.TrimCaseFold);
        var invalid = Assert.Throws<SpoValueException>(() => SearchHash.Compute(Key, text, marker + "\uD800", "T", "C"));
        Assert.Equal("SPO1317", invalid.Code);
        Assert.DoesNotContain(marker, invalid.Message, StringComparison.Ordinal);
        var notUtc = Assert.Throws<SpoValueException>(() => SearchHash.Compute(Key, Property(typeof(DateTime)), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local), "T", "C"));
        Assert.Equal("SPO1007", notUtc.Code);
        var wrongType = Assert.Throws<ArgumentException>(() => SearchHash.Compute(Key, Property(typeof(int)), marker, "T", "C"));
        Assert.DoesNotContain(marker, wrongType.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => SearchHash.Compute(new byte[16], text, "x", "T", "C"));
    }

    [Fact]
    public void TheHashesCompareInConstantTime()
    {
        var a = SearchHash.Compute(Key, Property(typeof(string)), "a", "T", "C");
        Assert.True(SearchHash.Equal(a, (byte[])a.Clone()));
        Assert.False(SearchHash.Equal(a, SearchHash.Compute(Key, Property(typeof(string)), "b", "T", "C")));
        Assert.False(SearchHash.Equal(a, a.AsSpan(1)));
    }
}
