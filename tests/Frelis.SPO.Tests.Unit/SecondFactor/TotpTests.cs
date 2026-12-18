using System.Text;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.Unit.SecondFactor;

public sealed class TotpTests
{
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, 287082)]
    [InlineData(1111111109L, 81804)]
    [InlineData(1111111111L, 50471)]
    [InlineData(1234567890L, 5924)]
    [InlineData(2000000000L, 279037)]
    [InlineData(20000000000L, 353130)]
    public void TheSixDigitProfileMatchesRfc6238AppendixB(long unixTime, int expected)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(unixTime);
        Assert.Equal(expected, Totp.CodeAt(RfcSecret, Totp.StepAt(time)));
    }

    [Fact]
    public void OneStepIsAllowedInEitherDirectionButAnAcceptedOrOlderStepIsRefused()
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = Totp.StepAt(time);
        var before = Format(step - 1);
        var current = Format(step);
        var following = Format(step + 1);
        Assert.True(Totp.TryAccept(RfcSecret, before, time, null, out var accepted));
        Assert.Equal(step - 1, accepted);
        Assert.False(Totp.TryAccept(RfcSecret, before, time, accepted, out _));
        Assert.True(Totp.TryAccept(RfcSecret, following, time, step - 1, out accepted));
        Assert.Equal(step + 1, accepted);
        Assert.False(Totp.TryAccept(RfcSecret, current, time, accepted, out _));
        Assert.False(Totp.TryAccept(RfcSecret, Format(step + 2), time, null, out _));
        Assert.False(Totp.TryAccept(RfcSecret, "１２３４５６", time, null, out _));
    }

    private static string Format(long step) => Totp.CodeAt(RfcSecret, step).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}
