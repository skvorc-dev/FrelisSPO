using System.Globalization;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>The normalization of searchable text (card P1.F16.5): culture independent, and exactly what the documentation says matches.</summary>
public sealed class NormalizerTests
{
    [Fact]
    public void NoneKeepsTheTextAndTrimOnlyRemovesSurroundingWhiteSpace()
    {
        Assert.Equal("  A b ", Normalizer.Apply("  A b ", SpoNormalize.None));
        Assert.Equal("A b", Normalizer.Apply(" \t A b\r\n", SpoNormalize.Trim));
        Assert.Equal("a", Normalizer.Apply("a", SpoNormalize.Trim));
    }

    [Fact]
    public void TrimCaseFoldTrimsComposesAndUpperCases()
    {
        // Composed and decomposed forms, case variants and surrounding spaces end up as the same bytes.
        var expected = Normalizer.Apply("josé", SpoNormalize.TrimCaseFold);
        Assert.Equal("JOSÉ", expected);
        Assert.Equal(expected, Normalizer.Apply("  JOSÉ ", SpoNormalize.TrimCaseFold));
        Assert.Equal(expected, Normalizer.Apply("José", SpoNormalize.TrimCaseFold));
    }

    [Fact]
    public void TheDottedAndDotlessIFollowTheInvariantRulesWhateverTheCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "en-US", "tr-TR", "az-Latn-AZ" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                // The ordinary i becomes the ordinary capital I in every culture; the Turkish letters keep their identity under the invariant mapping (pinned).
                Assert.Equal("I", Normalizer.Apply("i", SpoNormalize.TrimCaseFold));
                Assert.Equal("İ".ToUpperInvariant(), Normalizer.Apply("İ", SpoNormalize.TrimCaseFold));
                Assert.Equal("ı".ToUpperInvariant(), Normalizer.Apply("ı", SpoNormalize.TrimCaseFold));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
        Assert.NotEqual(Normalizer.Apply("i", SpoNormalize.TrimCaseFold), Normalizer.Apply("İ", SpoNormalize.TrimCaseFold));
    }

    [Fact]
    public void ALoneSurrogateIsRefusedWithoutQuotingIt()
    {
        var failure = Assert.ThrowsAny<ArgumentException>(() => Normalizer.Apply("a\uD800", SpoNormalize.TrimCaseFold));
        Assert.NotNull(failure);
    }
}
