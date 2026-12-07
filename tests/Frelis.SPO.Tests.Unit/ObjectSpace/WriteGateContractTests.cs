using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

/// <summary>The write gate's answer and its denial (card P1.F10.8, D-88) without a database.</summary>
public sealed class WriteGateContractTests
{
    [Fact]
    public void AllowHasNoReasonAndDenyKeepsItsReason()
    {
        Assert.True(SpoGateResult.Allow.IsAllowed);
        Assert.Null(SpoGateResult.Allow.ReasonCode);

        var denied = SpoGateResult.Deny("rule-7");
        Assert.False(denied.IsAllowed);
        Assert.Equal("rule-7", denied.ReasonCode);
    }

    [Fact]
    public void TheDefaultAnswerIsADenialSoAnUnsetAnswerFailsClosed()
    {
        SpoGateResult unset = default;

        Assert.False(unset.IsAllowed);
        Assert.Equal(SpoGateResult.UnspecifiedReason, unset.ReasonCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ADenialNeedsAReasonCode(string? reason) =>
        Assert.ThrowsAny<ArgumentException>(() => SpoGateResult.Deny(reason!));

    [Theory]
    [InlineData("en", "denied")]
    [InlineData("de", "verweigert")]
    [InlineData("es", "denegada")]
    [InlineData("hr", "odbijena")]
    public void TheDenialNamesEntityOperationAndReasonInEveryLanguage(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var denied = new SpoAccessDeniedException("Shop.Invoice", SpoWriteOperation.Update, "amount-locked");

            Assert.Contains(expected, denied.Message, StringComparison.Ordinal);
            Assert.Contains("SPO1168", denied.Message, StringComparison.Ordinal);
            Assert.Contains("'Shop.Invoice'", denied.Message, StringComparison.Ordinal);
            Assert.Contains("Update", denied.Message, StringComparison.Ordinal);
            Assert.Contains("'amount-locked'", denied.Message, StringComparison.Ordinal);
            Assert.Equal(SpoAccessDeniedException.ErrorCode, denied.Code);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
