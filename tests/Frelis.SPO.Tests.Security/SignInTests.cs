using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Security.Passwords.Argon2Port;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>Exercises the server authentication entry points using the provider's actual database.</summary>
public abstract class SignInTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string InitialPassword = "sample-domain-password-42";
    private const string NewPassword = "replacement password 32612";

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        internal void Advance(TimeSpan interval) => now = now.Add(interval);
    }

    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users, SecurityRealm Realm) : IDisposable
    {
        internal ISpoObjectSpace Open(Guid? tenant = null) =>
            Factory.CreateSystemObjectSpace("test credential and audit inspection", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);

        public void Dispose() => Factory.Dispose();
    }

    private Setup Create(Clock clock, bool audit = false, RecordingTrace? trace = null, bool tenant = false, int passes = 3)
    {
        var builder = new SpoModelBuilder().UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, options => options.PasswordHashing(passes: passes, maxConcurrentPasswordHashes: 2));
        if (audit)
            builder.UseAudit(SpoAuditLevel.Security, options => options.NoSeals());
        if (trace is not null)
            builder.UseTrace(trace);
        if (tenant)
            builder.UseTenantMode();
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                if (trace is not null)
                    options.LogParameterValues();
            }));
        return new(factory, SpoSecurity.Create(definition, factory), SpoSecurity.CreateUserService(definition), (SecurityRealm)definition.Options.ContextAdmission!);
    }

    private static async Task<(Guid Id, Guid Stamp)> FormUserAsync(Setup setup, bool mustChange = false, string name = "member", Guid? tenant = null)
    {
        await using var space = setup.Open(tenant);
        var user = await setup.Users.CreateUserAsync<SpoUser>(space, name, InitialPassword, mustChange);
        await space.CommitChangesAsync();
        return (user.Id, user.SecurityStamp);
    }

    [ConformanceFact]
    public async Task TransparentRehashKeepsTheAccessStampAndDoesNotAuditAPasswordChange()
    {
        var clock = new Clock();
        using var original = Create(clock, audit: true);
        var member = await FormUserAsync(original);
        string? before;
        await using (var read = original.Open())
            before = read.GetObjectByKey<SpoUser>(member.Id)!.PasswordHash;
        var context = await original.Security.CreateContextAsync(null, member.Id, member.Stamp);

        using var upgraded = Create(clock, audit: true, passes: 4);
        var result = await upgraded.Security.SignInWithPasswordAsync(null, "member", InitialPassword);
        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        await using var inspect = upgraded.Open();
        var stored = inspect.GetObjectByKey<SpoUser>(member.Id)!;
        Assert.NotEqual(before, stored.PasswordHash);
        Assert.Contains(",t=4,", stored.PasswordHash!, StringComparison.Ordinal);
        Assert.Equal(member.Stamp, stored.SecurityStamp);
        Assert.DoesNotContain(await inspect.Audit.Query().ToListAsync(), item => item.Kind == SpoAuditKind.PasswordChanged);
        Assert.NotNull(await original.Security.CreateContextAsync(null, member.Id, member.Stamp));
        Assert.NotNull(context);
    }

    [ConformanceFact]
    public async Task RehashDoesNotRunBeforeLockAndRequiredChangeChecks()
    {
        var clock = new Clock();
        using var original = Create(clock);
        var locked = await FormUserAsync(original, name: "locked");
        await FormUserAsync(original, mustChange: true, name: "change-required");
        await using (var manage = original.Open())
        {
            var user = manage.GetObjectByKey<SpoUser>(locked.Id)!;
            await original.Users.LockAsync(manage, user);
            await manage.CommitChangesAsync();
        }

        using var upgraded = Create(clock, passes: 4);
        var derivations = 0;
        using var verifier = new PasswordHasher(upgraded.Realm.PasswordHashSettings, derive: (password, salt, memory, passes, tag) =>
        {
            Interlocked.Increment(ref derivations);
            var generator = new Argon2BytesGenerator();
            generator.Init(new Argon2Parameters(memory, passes, 1, salt));
            generator.GenerateBytes(password, tag);
        });
        var signIn = new SignInService((SecurityService)upgraded.Security, upgraded.Realm, upgraded.Factory, clock, verifier);
        Assert.Equal(SpoSignInStatus.LockedOut, (await signIn.PasswordAsync(null, "locked", InitialPassword, default)).Status);
        var lockedDerivations = derivations;
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, (await signIn.PasswordAsync(null, "change-required", InitialPassword, default)).Status);
        Assert.Equal(1, lockedDerivations);
        Assert.Equal(1, derivations - lockedDerivations);
    }

    [ConformanceFact]
    public async Task RejectedContinuationsAndLockedAttemptsAreAuditedWithoutCredentialValues()
    {
        var clock = new Clock();
        using var setup = Create(clock, audit: true);
        var member = await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, handle, "short")).Status);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, handle, NewPassword)).Status);
        await using (var manage = setup.Open())
        {
            await setup.Users.LockAsync(manage, manage.GetObjectByKey<SpoUser>(member.Id)!);
            await manage.CommitChangesAsync();
        }
        Assert.Equal(SpoSignInStatus.LockedOut, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        await using var inspect = setup.Open();
        var failures = (await inspect.Audit.Query().ToListAsync()).Where(item => item.Kind == SpoAuditKind.SignInFailed).ToArray();
        Assert.Equal(3, failures.Length);
        Assert.All(failures, item => Assert.DoesNotContain(handle.Token, item.Reason ?? "", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task OnlyTheCorrectPasswordRevealsALockoutAndFailuresDoNotExtendIt()
    {
        var clock = new Clock();
        using var setup = Create(clock, audit: true);
        var member = await FormUserAsync(setup);

        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "MEMBER", "bad")).Status);

        var deadline = clock.GetUtcNow().UtcDateTime.AddMinutes(15);
        Assert.Equal(SpoSignInStatus.LockedOut, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        Assert.Throws<SpoSecurityException>(() => setup.Security.CreateContext(new SpoExternalIdentity { UserId = "member" }));
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.CreateContextAsync(null, member.Id, member.Stamp));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", "bad")).Status);

        await using (var read = setup.Open())
        {
            var state = read.Query<SpoUserState>().Single();
            Assert.Equal(deadline, state.LockedUntilUtc);
            Assert.Equal(5, state.FailedAttempts);
            var events = await read.Audit.Query().ToListAsync();
            Assert.Single(events, item => item.Kind == SpoAuditKind.LockedOut);
        }

        clock.Advance(TimeSpan.FromMinutes(5));
        var succeeded = await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword);
        Assert.Equal(SpoSignInStatus.Succeeded, succeeded.Status);
        Assert.NotNull(succeeded.Context);
        await using var later = setup.Open();
        var stored = later.Query<SpoUserState>().Single();
        Assert.Null(stored.LockedUntilUtc);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, stored.LastSignInUtc);
    }

    [ConformanceFact]
    public async Task UnknownInputIsNeverAuditedOrTracedAsAnIdentity()
    {
        const string unknownName = "mistyped password'); -- 9x4";
        var trace = new RecordingTrace();
        using var setup = Create(new Clock(), audit: true, trace: trace);
        var known = await FormUserAsync(setup);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, unknownName, "wrong")).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", "wrong")).Status);

        await using var inspect = setup.Open();
        Assert.Single(inspect.Query<SpoUser>().ToList());
        Assert.Equal(known.Id, inspect.Query<SpoUserState>().Single().UserId);
        var failed = (await inspect.Audit.Query().ToListAsync()).Where(item => item.Kind == SpoAuditKind.SignInFailed).ToArray();
        Assert.Equal(2, failed.Length);
        Assert.Single(failed, row => row.EntityKey is null);
        Assert.Single(failed, row => string.Equals(row.EntityKey, known.Id.ToString("D"), StringComparison.OrdinalIgnoreCase));
        Assert.All(failed, row => Assert.DoesNotContain(unknownName, row.Reason ?? "", StringComparison.Ordinal));
        Assert.All(trace.Entries, entry =>
        {
            Assert.DoesNotContain(unknownName, entry.AllText, StringComparison.OrdinalIgnoreCase);
            foreach (var parameter in entry.Command?.Parameters ?? [])
                Assert.DoesNotContain(unknownName, parameter.Value ?? "", StringComparison.OrdinalIgnoreCase);
        });
    }

    [ConformanceFact]
    public async Task TrustedExternalLoginUsesExactProviderAndSubjectAndNeverCreatesAnUnknownUser()
    {
        var tenant = Guid.CreateVersion7();
        var unrelatedTenant = Guid.CreateVersion7();
        using var setup = Create(new Clock(), tenant: true);
        await using (var seed = setup.Open(tenant))
        {
            var user = await setup.Users.CreateUserAsync<SpoUser>(seed, "member");
            await setup.Users.AddExternalLoginAsync(seed, user, "directory", "verified@example.test");
            await seed.CommitChangesAsync();
        }

        Assert.Equal(SpoSignInStatus.Succeeded,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", "verified@example.test")).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "Directory", "verified@example.test")).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", "Verified@example.test")).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", "verified@example.test ")).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(unrelatedTenant, "directory", "verified@example.test")).Status);
        await using var emptyTenant = setup.Open(unrelatedTenant);
        Assert.Empty(emptyTenant.Query<SpoUser>().ToList());
    }

    [ConformanceFact]
    public async Task OnlyOneInstanceCanConsumeAPasswordChangeHandle()
    {
        var clock = new Clock();
        using var publisher = Create(clock);
        using var consumer = Create(clock);
        await FormUserAsync(publisher, mustChange: true);
        var first = await publisher.Security.SignInWithPasswordAsync(null, "member", InitialPassword);
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, first.Status);
        Assert.Null(first.Context);
        var handle = Assert.IsType<SpoPendingHandle>(first.Pending);
        Assert.DoesNotContain(handle.Token, handle.ToString() ?? "", StringComparison.Ordinal);

        await using (var inspect = publisher.Open())
        {
            var persisted = inspect.Query<SpoSecurityChallenge>().Single();
            Assert.Equal(64, persisted.TokenHash.Length);
            Assert.NotEqual(handle.Token, persisted.TokenHash);
        }

        var attempts = await Task.WhenAll(publisher.Security.CompletePasswordChangeAsync(null, handle, NewPassword),
            consumer.Security.CompletePasswordChangeAsync(null, new SpoPendingHandle(handle.Token), NewPassword));
        Assert.Single(attempts, result => result.Status == SpoSignInStatus.Succeeded);
        Assert.Single(attempts, result => result.Status == SpoSignInStatus.Failed);
        Assert.Equal(SpoSignInStatus.Failed, (await consumer.Security.CompletePasswordChangeAsync(null, handle, NewPassword)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await consumer.Security.SignInWithPasswordAsync(null, "member", NewPassword)).Status);
    }

    [ConformanceFact]
    public async Task AContinuationExpiresBurnsAfterFiveRefusalsAndCannotSurviveAdministrativeLock()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var user = await FormUserAsync(setup, mustChange: true);
        var initial = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, initial, "short")).Status);
        await using (var view = setup.Open())
        {
            var burned = view.Query<SpoSecurityChallenge>().Single();
            Assert.NotNull(burned.UsedUtc);
            Assert.Equal(5, burned.FailedAttempts);
        }
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, initial, NewPassword)).Status);

        var expired = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, expired, NewPassword)).Status);

        var stale = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        await using (var manage = setup.Open())
        {
            var member = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(user.Id));
            await setup.Users.LockAsync(manage, member);
            await manage.CommitChangesAsync();
        }
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, stale, NewPassword)).Status);
    }

    [ConformanceFact]
    public async Task OnlyCommittedAdministrationWritesGenerateTypedAuditEvents()
    {
        using var setup = Create(new Clock(), audit: true);
        var member = await FormUserAsync(setup);
        await using (var ordinary = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await ordinary.GetObjectByKeyAsync<SpoUser>(member.Id));
            var rolledBack = await Assert.ThrowsAsync<InvalidOperationException>(() => ordinary.ExecuteInTransactionAsync(async _ =>
            {
                await setup.Users.LockAsync(ordinary, user);
                await ordinary.CommitChangesAsync();
                throw new InvalidOperationException("Rollback the outer unit.");
            }));
            Assert.Equal("Rollback the outer unit.", rolledBack.Message);
        }
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id));
            await setup.Users.LockAsync(manage, user);
            await setup.Users.AddExternalLoginAsync(manage, user, "directory", "test subject");
            await manage.CommitChangesAsync();
        }
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id));
            await manage.ExecuteInTransactionAsync(async _ =>
            {
                await setup.Users.UnlockAsync(manage, user);
                await setup.Users.SetPasswordAsync(manage, user, NewPassword);
                await setup.Users.RemoveLoginAsync(manage, user, "directory", "test subject");
                await manage.CommitChangesAsync();
            });
        }
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id));
            await setup.Users.DeactivateAsync(manage, user);
            var settings = manage.CreateObject<SpoSecuritySettings>();
            settings.Tenant = Guid.Empty;
            settings.PasswordMinimumLength = 16;
            await manage.CommitChangesAsync();
        }

        await using var read = setup.Open();
        var entries = await read.Audit.Query().ToListAsync();
        foreach (var kind in new[] { SpoAuditKind.UserLocked, SpoAuditKind.UserUnlocked, SpoAuditKind.PasswordChanged,
            SpoAuditKind.LoginAdded, SpoAuditKind.LoginRemoved, SpoAuditKind.UserDeactivated, SpoAuditKind.SettingsChanged })
            Assert.Single(entries, entry => entry.Kind == kind);
    }

    [ConformanceFact]
    public void TheSecondFactorStageComesBeforePasswordReplacementAndEnrollment()
    {
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, SignInService.NextStage(true, true, true));
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, SignInService.NextStage(false, true, true));
        Assert.Equal(SpoSignInStatus.EnrollmentRequired, SignInService.NextStage(false, false, true));
        Assert.Equal(SpoSignInStatus.Succeeded, SignInService.NextStage(false, false, false));
    }
}
