using System.Globalization;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>Secrets of users stay withheld in what the package reads for a caller, and a refused continuation costs no password hash.</summary>
public abstract class SecuritySecretsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string ValidPassword = "sample-domain-password-42";

    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class TestTenantKeys : ISpoTenantKeyProvider, IDisposable
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        public byte[]? GetRootKey(Guid tenantId) => key;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<byte[]?>(key);
        public void Dispose() => CryptographicOperations.ZeroMemory(key);
    }

    private static byte[] DecodeBase32(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output = new byte[base32.Length * 5 / 8];
        int buffer = 0, bits = 0, index = 0;
        foreach (var c in base32)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                output[index++] = (byte)(buffer >> bits);
            }
        }
        return output;
    }

    [ConformanceFact]
    public async Task WhatThePackageReadsForACallerKeepsItsSecretsWithheld()
    {
        var companyA = Guid.CreateVersion7();
        using var keys = new TestTenantKeys();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));

        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .UseCompanyMode()
            .UseSecurity(SpoPasswordPolicy.Default, o => o
                .RequireMfa(SpoMfaRequirement.Optional)
                .PasswordHashing(maxConcurrentPasswordHashes: 2)
                .Roles(r =>
                {
                    r.Add("Admin").Administrative();
                    r.Add("Manager").AllowOperation(SpoSecurityOperations.SecurityManage);
                    r.Add("Clerk").Allow<RuleAsset>(SpoOperations.Read);
                }))
            .AddModule<RuleModelModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(keys, TimeSpan.FromSeconds(1), TimeSpan.Zero);
        }));
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);
        await security.SeedRolesAsync(null);

        Guid adminId, managerId, victimId;
        Guid managerStamp, victimStamp;
        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var admin = await users.CreateUserAsync<SpoUser>(sys, "admin", ValidPassword);
            await users.AllowCompanyAsync(sys, admin, companyA);
            await users.AssignRoleAsync(sys, admin, "Admin", Guid.Empty);
            await users.AssignRoleAsync(sys, admin, "Clerk", companyA);

            var manager = await users.CreateUserAsync<SpoUser>(sys, "manager", ValidPassword);
            await users.AllowCompanyAsync(sys, manager, companyA);
            await users.AssignRoleAsync(sys, manager, "Manager", Guid.Empty);

            var victim = await users.CreateUserAsync<SpoUser>(sys, "victim", ValidPassword);
            await users.AllowCompanyAsync(sys, victim, companyA);
            await users.AssignRoleAsync(sys, victim, "Clerk", companyA);
            await users.AddExternalLoginAsync(sys, victim, "example-provider", "member-123");

            await sys.CommitChangesAsync();
            adminId = admin.Id;
            managerId = manager.Id;
            managerStamp = manager.SecurityStamp;
            victimId = victim.Id;
            victimStamp = victim.SecurityStamp;
        }

        // Enroll TOTP + recovery codes for victim
        var victimCtx = await security.CreateContextAsync(null, victimId, victimStamp, companyA);
        var enrollment = await security.BeginTotpEnrollmentAsync(victimCtx);
        var totpCode = Totp.CodeAt(DecodeBase32(enrollment.Secret), Totp.StepAt(clock.GetUtcNow())).ToString("D6", CultureInfo.InvariantCulture);
        var confirmed = await security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, totpCode);
        Assert.Equal(SpoSignInStatus.Succeeded, confirmed.Status);
        var regen = await security.RegenerateRecoveryCodesWithContextAsync(confirmed.Context!);
        Assert.Equal(10, regen.Codes.Count);

        // A refused change of an administrator's link leaves nothing of the administrator behind.
        var mgrCtx = await security.CreateContextAsync(null, managerId, managerStamp, companyA);
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var self = await space.GetObjectByKeyAsync<SpoUser>(managerId);
            Assert.NotNull(self);
            var adminRoleLink = await space.Query<SpoUserRole>().FirstAsync(r => r.UserId == adminId && r.Company == companyA);

            adminRoleLink.User = self;
            space.Delete(adminRoleLink);
            var ex = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
            Assert.Contains(ex.Rejections, r => r.Code == SpoSecurityException.AdministratorRequired);

            Assert.DoesNotContain(space.ModifiedObjects.OfType<SpoUser>(), u => u.Id == adminId);
        }

        // Removing a login stages its row while the field protections still apply.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var victim = await space.GetObjectByKeyAsync<SpoUser>(victimId);
            Assert.NotNull(victim);
            await users.RemoveLoginAsync(space, victim, "example-provider", "member-123");

            var login = Assert.Single(space.ModifiedObjects.OfType<SpoUserLogin>());
            Assert.True(space.IsObjectToDelete(login));
            Assert.Throws<SpoFieldNotGrantedException>(() => space.GetOriginalValue(login, nameof(SpoUserLogin.Provider)));
            Assert.Throws<SpoFieldNotGrantedException>(() => space.GetOriginalValue(login, nameof(SpoUserLogin.SubjectId)));
        }

        // A reset stages the rows of the user with their secrets withheld.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var victim = await space.GetObjectByKeyAsync<SpoUser>(victimId);
            Assert.NotNull(victim);
            await users.ResetSecondFactorAsync(space, victim);

            var enrollmentRow = space.ModifiedObjects.OfType<SpoLoginState>().Single();
            Assert.Throws<SpoFieldNotGrantedException>(() => space.GetOriginalValue(enrollmentRow, nameof(SpoLoginState.EncryptedSecret)));
            var codeRows = space.ModifiedObjects.OfType<SpoRecoveryCode>().ToList();
            Assert.Equal(10, codeRows.Count);
            Assert.All(codeRows, row => Assert.Throws<SpoFieldNotGrantedException>(() => space.GetOriginalValue(row, nameof(SpoRecoveryCode.Digest))));

            // The reset itself works as before.
            await space.CommitChangesAsync();
        }
        using (var sys = factory.CreateSystemObjectSpace("verify"))
        {
            Assert.Equal(0, await sys.Query<SpoLoginState>().CountAsync(row => row.UserId == victimId));
            Assert.Equal(0, await sys.Query<SpoRecoveryCode>().CountAsync(row => row.UserId == victimId));
        }

        // The user of a moved link is read by the package too: here one the manager may change.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var link = await space.Query<SpoUserRole>().FirstAsync(r => r.UserId == victimId && r.Company == companyA);
            link.User = (await space.GetObjectByKeyAsync<SpoUser>(managerId))!; // Safe: created above
            space.Delete(link);
            await space.CommitChangesAsync();
            Assert.Null(await space.Query<SpoUserRole>().FirstOrDefaultAsync(r => r.UserId == victimId && r.Company == companyA));
        }
    }

    [ConformanceFact]
    public async Task ARecoveryCodeForALockedUserCostsNoHash()
    {
        using var keys = new TestTenantKeys();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));

        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, o => o
                .RequireMfa(SpoMfaRequirement.Optional)
                .PasswordHashing(maxConcurrentPasswordHashes: 2))
            .AddModule<RuleModelModule>()
            .Define();

        var realm = (SecurityRealm)definition.Options.ContextAdmission!;
        var derivations = 0;
        realm.Passwords = new PasswordHasher(realm.PasswordHashSettings, clock, (password, salt, mem, passes, output) =>
        {
            Interlocked.Increment(ref derivations);
            SHA256.HashData(password, output);
        });

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(keys, TimeSpan.FromSeconds(1), TimeSpan.Zero);
        }));
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);
        await security.SeedRolesAsync(null);

        Guid userId, stamp;
        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var user = await users.CreateUserAsync<SpoUser>(sys, "alice", ValidPassword);
            await sys.CommitChangesAsync();
            userId = user.Id;
            stamp = user.SecurityStamp;
        }

        // Enroll TOTP + generate 10 recovery codes
        var ctx = await security.CreateContextAsync(null, userId, stamp);
        var enrollment = await security.BeginTotpEnrollmentAsync(ctx);
        var code = Totp.CodeAt(DecodeBase32(enrollment.Secret), Totp.StepAt(clock.GetUtcNow())).ToString("D6", CultureInfo.InvariantCulture);
        var confirmed = await security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, code);
        Assert.Equal(SpoSignInStatus.Succeeded, confirmed.Status);
        var codes = await security.RegenerateRecoveryCodesWithContextAsync(confirmed.Context!);

        // Step 1: Obtain a valid SecondFactor continuation handle
        var first = await security.SignInWithPasswordAsync(null, "alice", ValidPassword);
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, first.Status);
        var handle = first.Pending!;

        // Step 2: Trigger temporary password lockout (5 wrong passwords)
        for (var i = 0; i < 5; i++)
            Assert.Equal(SpoSignInStatus.Failed, (await security.SignInWithPasswordAsync(null, "alice", "wrong-password-123456789")).Status);

        // Step 3: Repeatedly call CompleteWithRecoveryCodeAsync with the SAME handle while locked.
        // BUG: VerifyRecoveryAsync runs 10 full Argon2id derivations BEFORE IsLocked is checked,
        // and IsLocked returns Failed WITHOUT burning the challenge — allowing unlimited 10x Argon2id work!
        Interlocked.Exchange(ref derivations, 0);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var res = await security.CompleteWithRecoveryCodeAsync(null, handle, "AAAAAAAAAA");
            Assert.Equal(SpoSignInStatus.Failed, res.Status);
        }

        // Expected after fix: 0 derivations (or burned after at most 1 rejection). Currently: 10 calls * 10 codes = 100 derivations!
        Assert.Equal(0, Volatile.Read(ref derivations));

        // After the lock the same user completes the sign-in with a recovery code.
        clock.Current += TimeSpan.FromMinutes(16);
        var again = await security.SignInWithPasswordAsync(null, "alice", ValidPassword);
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, again.Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await security.CompleteWithRecoveryCodeAsync(null, again.Pending!, codes.Codes[0])).Status);
    }
}
