using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Passwords;

public sealed class PasswordPolicyTests
{
    [Fact]
    public void PasswordPolicyKeepsMinimumLengthAndPassphraseCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoPasswordPolicy(minimumLength: 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoPasswordPolicy(maximumLength: 63));
    }

    [Fact]
    public void AGeneratedPasswordFitsTheRequestedPolicy()
    {
        var policy = new SpoPasswordPolicy(8, 64, true, true, true, true);

        for (var index = 0; index < 32; index++)
        {
            var password = policy.GeneratePassword(8);
            Assert.Equal(8, password.Length);
            Assert.True(policy.CheckPolicy(password));
        }

        Assert.False(policy.CheckPolicy("abcdefghijklmnop"));
        Assert.False(policy.CheckPolicy("Abcdefg9"));
        Assert.True(policy.CheckPolicy("ΩέναΣβ٣!"));
        Assert.False(policy.CheckPolicy("Abcdefg9!\ud800"));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.GeneratePassword(7));
    }

    [Fact]
    public void ASettingsRowCanStrengthenEachPartOfTheCodeFloor()
    {
        var floor = new SpoPasswordPolicy(15, 128, requireDigit: true);
#pragma warning disable SPO0047 // An untracked settings value is sufficient for the pure policy comparison.
        var row = new SpoSecuritySettings { PasswordMinimumLength = 18, PasswordRequireSymbol = true };
#pragma warning restore SPO0047
        var stronger = Assert.IsType<SpoPasswordPolicy>(PasswordSettings.Apply(floor, row));
        Assert.True(stronger.RequireDigit);
        Assert.True(stronger.RequireSymbol);
        Assert.Equal(18, stronger.MinimumLength);
        Assert.Equal(128, stronger.MaximumLength);

        row.PasswordRequireDigit = false;
        Assert.Null(PasswordSettings.Apply(floor, row));
        row.PasswordRequireDigit = null;
        row.PasswordMinimumLength = 14;
        Assert.Null(PasswordSettings.Apply(floor, row));
    }

    [Fact]
    public void PasswordHashingNeedsAnExplicitPolicyInBuiltInMode()
    {
        var noPolicy = Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.PasswordHashing()));
        Assert.Equal(SpoSecurityException.PasswordConfigurationInvalid, noPolicy.Code);
        var invalid = Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder()
            .UseSecurity(SpoPasswordPolicy.Default, options => options.PasswordHashing(memoryKiB: 32, maximumPasses: 1)));
        Assert.Equal(SpoSecurityException.PasswordConfigurationInvalid, invalid.Code);
        Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.ExternalIdentity()));
        _ = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.PasswordHashing()).Define();
    }
}
