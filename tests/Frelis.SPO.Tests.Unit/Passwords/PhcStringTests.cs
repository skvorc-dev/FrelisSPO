using Frelis.SPO.Security.Passwords;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Passwords;

public sealed class PhcStringTests
{
    private const string Salt = "AgICAgICAgICAgICAgICAg";
    private const string Tag = "V3qByz3CVGRGzaWHHvp0wzk6QLFwhYm+B71Mla/RIj4";

    [Fact]
    public void GoldenPhcRoundTripsWithoutPadding()
    {
        var expectedTag = Convert.FromHexString("577a81cb3dc2546446cda5871efa74c3393a40b1708589be07bd4c95afd1223e");
        var expected = "$argon2id$v=19$m=65536,t=3,p=1$" + Salt + "$" + Tag;
        var salt = new byte[16];
        var tag = new byte[32];

        Assert.True(PhcString.TryRead(expected, PasswordHashSettings.Default, salt, tag, out var memoryKiB, out var passes));
        Assert.Equal(65_536, memoryKiB);
        Assert.Equal(3, passes);
        Assert.All(salt, value => Assert.Equal(2, value));
        Assert.Equal(expectedTag, tag);
        Assert.Equal(expected, PhcString.Write(memoryKiB, passes, salt, tag));
    }

    [Theory]
    [InlineData(19455, 2)]
    [InlineData(19456, 1)]
    public void CostsBelowTheVerificationFloorAreRefused(int memory, int passes)
    {
        var encoded = PhcString.Write(memory, passes, new byte[16], new byte[32]);
        Assert.False(PhcString.TryRead(encoded, PasswordHashSettings.Default, new byte[16], new byte[32], out _, out _));
    }

    [Fact]
    public void TheMinimumAcceptedVerificationCostIsRecognized()
    {
        var encoded = PhcString.Write(19456, 2, new byte[16], new byte[32]);
        Assert.True(PhcString.TryRead(encoded, PasswordHashSettings.Default, new byte[16], new byte[32], out _, out _));
    }

    [Theory]
    [InlineData("argon2i", "v=19", "m=65536,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=16", "m=65536,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=65536,t=3,p=2", Salt)]
    [InlineData("argon2id", "v=19", "m=2147483648,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=262145,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=65536,t=11,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=065536,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=65536\0,t=3,p=1", Salt)]
    [InlineData("argon2id", "v=19", "m=65536,t=3,p=1", "AgICAgICAgICAgICAgIC")]
    [InlineData("argon2id", "v=19", "m=65536,t=3,p=1", Salt + "==")]
    [InlineData("argon2id", "v=19", "m=65536,t=3,p=1", "AgICAgICAgICAgICAgICAh")]
    public void MalformedOrOverCapMetadataIsRefused(string algorithm, string version, string cost, string salt)
    {
        var source = "$" + string.Join('$', algorithm, version, cost, salt, Tag);

        Assert.False(PhcString.TryRead(source, PasswordHashSettings.Default, new byte[16], new byte[32], out _, out _));
    }
}
