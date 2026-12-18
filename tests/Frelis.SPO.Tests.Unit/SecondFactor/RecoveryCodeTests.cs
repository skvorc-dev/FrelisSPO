using System.Security.Cryptography;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.Unit.SecondFactor;

public sealed class RecoveryCodeTests
{
    [Fact]
    public void TypedFormsHaveTheSameUserBoundDigest()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var user = Guid.CreateVersion7();
        var plain = RecoveryCodes.Digest("ABCD234XYZ", key, user);
        Assert.NotNull(plain);
        Assert.Equal(plain, RecoveryCodes.Digest("abcd-234xyz", key, user));
        Assert.NotEqual(plain, RecoveryCodes.Digest("abcd-234xyz", key, Guid.CreateVersion7()));
        Assert.Null(RecoveryCodes.Digest("ABCD234XYO", key, user));
        Assert.Null(RecoveryCodes.Digest("ABCD234XYŽ", key, user));
        Assert.Null(RecoveryCodes.Digest("ABCD234XYZ ", key, user));
        Assert.All(Enumerable.Range(0, 10), _ => Assert.Equal(10, RecoveryCodes.Generate().Length));
    }

    [Fact]
    public void CiphertextIsBoundToOneTenantUserAndEnrollment()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var secret = RandomNumberGenerator.GetBytes(Totp.SecretLength);
        var tenant = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var enrollment = Guid.CreateVersion7();
        var encrypted = AuthenticatorSecret.Encrypt(secret, key, tenant, user, enrollment);
        var plain = new byte[secret.Length];
        Assert.True(AuthenticatorSecret.TryDecrypt(encrypted, key, tenant, user, enrollment, plain));
        Assert.Equal(secret, plain);
        Assert.False(AuthenticatorSecret.TryDecrypt(encrypted, key, tenant, user, Guid.CreateVersion7(), plain));
        Assert.All(plain, value => Assert.Equal(0, value));
        Assert.Equal("MZXW6", AuthenticatorSecret.Base32("foo"u8));
    }
}
