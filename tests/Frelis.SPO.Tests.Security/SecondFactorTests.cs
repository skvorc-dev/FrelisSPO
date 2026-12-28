using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>Authenticator and recovery-code conformance on each actual provider.</summary>
public abstract class SecondFactorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Password = "a temporary credential 3507";
    private const string Replacement = "a replaced credential 5279";

    private sealed class Clock : TimeProvider
    {
        // Finer than a microsecond, as the system clock is: a database that keeps microseconds refuses such a value.
        private DateTimeOffset now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

        /// <summary>The time as the sign-in rows keep it, in whole microseconds.</summary>
        internal DateTime Stored => new(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

        private int calls;

        /// <summary>The call, counted from one, from which time runs two hours ahead; zero for never.</summary>
        internal int JumpAt { get; set; }

        public override DateTimeOffset GetUtcNow() =>
            now.AddHours(JumpAt != 0 && Interlocked.Increment(ref calls) >= JumpAt ? 2 : 0);

        internal void Advance(TimeSpan interval) => now = now.Add(interval);
    }

    private sealed class TenantKeys : ISpoTenantKeyProvider, IDisposable
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        internal bool Available { get; set; } = true;
        public byte[]? GetRootKey(Guid tenantId) => Available ? key : throw new InvalidOperationException("test provider unavailable");
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GetRootKey(tenantId));
        public void Dispose() => CryptographicOperations.ZeroMemory(key);
    }

    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users, SecurityRealm Realm) : IDisposable
    {
        internal ISpoObjectSpace Open() => Factory.CreateSystemObjectSpace("test MFA setup and verification");
        public void Dispose() => Factory.Dispose();
    }

    private Setup Create(Clock clock, TenantKeys keys, SpoMfaRequirement requirement, bool company = false, RecordingTrace? trace = null,
        SpoExternalLoginMfa external = SpoExternalLoginMfa.TenantChooses, bool audit = false, Action<ISpoObjectSpace>? onSystemSpace = null, int? passes = null)
    {
        var builder = new SpoModelBuilder().UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, options => options.RequireMfa(requirement).ExternalLoginMfa(external)
                .PasswordHashing(passes: passes ?? PasswordHashSettings.Default.Passes, maxConcurrentPasswordHashes: 2)
                .Roles(roles => roles.Add("Test.Admin").Administrative()));
        if (company)
            builder.UseCompanyMode();
        if (trace is not null)
            builder.UseTrace(trace);
        if (trace is not null || audit)
            builder.UseAudit(SpoAuditLevel.Security, options => options.NoSeals());
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                options.UseTenantKeys(keys, TimeSpan.FromSeconds(1), TimeSpan.Zero);
                if (trace is not null)
                    options.LogParameterValues();
            }));
        // The service works through the probed factory, so a test can reach each system ObjectSpace it opens; the test's own spaces stay plain.
        var serviceFactory = factory;
        if (onSystemSpace is not null)
        {
            var probe = DispatchProxy.Create<ISpoObjectSpaceFactory, SignInTests.FactoryProbe>();
            var typed = (SignInTests.FactoryProbe)(object)probe;
            typed.Inner = factory;
            typed.OnSystemSpace = onSystemSpace;
            serviceFactory = probe;
        }
        return new(factory, SpoSecurity.Create(definition, serviceFactory), SpoSecurity.CreateUserService(definition), (SecurityRealm)definition.Options.ContextAdmission!);
    }

    private void DropAuditTables()
    {
        foreach (var table in new[] { "spo_audit_read_key", "spo_audit_read", "spo_audit_seal", "spo_audit_value" })
            try
            {
                Db.Execute($"DROP TABLE \"{table}\"");
            }
            catch (Exception)
            {
                // Not every audit configuration creates every table.
            }
        Db.Execute("DROP TABLE \"spo_audit\"");
    }

    private static async Task<Guid> AddUser(Setup setup, string name, bool replace = false, Guid? company = null)
    {
        await using var space = setup.Open();
        var user = await setup.Users.CreateUserAsync<SpoUser>(space, name, Password, replace);
        if (company is { } id)
        {
            await setup.Users.AllowCompanyAsync(space, user, id);
            await setup.Users.AssignRoleAsync(space, user, "Test.Admin", id);
        }
        await space.CommitChangesAsync();
        return user.Id;
    }

    private static SpoPendingHandle Pending(SpoSignInResult result, SpoSignInStatus expected)
    {
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Context);
        return Assert.IsType<SpoPendingHandle>(result.Pending);
    }

    private static async Task<(SpoAuthenticatorEnrollment Enrollment, SpoSecurityContext Context)> EnrollOptional(Setup setup, Clock clock, string name)
    {
        var signedIn = await setup.Security.SignInWithPasswordAsync(null, name, Password);
        Assert.Equal(SpoSignInStatus.Succeeded, signedIn.Status);
        var enrollment = await setup.Security.BeginTotpEnrollmentAsync(signedIn.Context!);
        var confirmed = await setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock));
        Assert.Equal(SpoSignInStatus.Succeeded, confirmed.Status);
        return (enrollment, Assert.IsType<SpoSecurityContext>(confirmed.Context));
    }

    [ConformanceFact]
    public void MfaConfigurationRefusesActivationWithoutATenantKeyProvider()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.RequireMfa(SpoMfaRequirement.Optional));
        Assert.Equal(SpoSecurityException.MfaKeysRequired, Assert.Throws<SpoSecurityException>(() => model.Build(NewProvider())).Code);
    }

    [ConformanceFact]
    public void AScaffoldKeepsTheKeyTablesWithoutATenantKeyProviderWhileActivationStillRefuses()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.RequireMfa(SpoMfaRequirement.Optional));
        var result = SpoMigrationScaffolder.Scaffold(model.Define(), NewProvider(), null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial" });
        Assert.Empty(result.Refused);
        Assert.NotEmpty(result.Operations);
        Assert.Equal(SpoSecurityException.MfaKeysRequired, Assert.Throws<SpoSecurityException>(() => model.Build(NewProvider())).Code);
    }

    [ConformanceFact]
    public async Task RequiredEnrollmentExpiresAndAnEnrolledFactorComesBeforePasswordReplacement()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Required);
        var id = await AddUser(setup, "member");
        var first = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.EnrollmentRequired);
        clock.Advance(TimeSpan.FromMinutes(2));
        var unconfirmed = await setup.Security.BeginRequiredTotpEnrollmentAsync(null, first);
        var deadline = clock.Stored.AddMinutes(3);
        Assert.Equal(deadline, unconfirmed.ExpiresUtc);
        clock.Advance(TimeSpan.FromMinutes(2));
        var renewed = await setup.Security.BeginRequiredTotpEnrollmentAsync(null, unconfirmed.Pending);
        Assert.Equal(deadline, renewed.ExpiresUtc);
        unconfirmed = renewed;
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.ConfirmTotpEnrollmentAsync(null, unconfirmed.Pending, Code(unconfirmed, clock))).Status);
        using (var read = setup.Open())
        {
            Assert.Null(read.Query<SpoLoginState>().Single().ConfirmedUtc);
            Assert.Equal(unconfirmed.ExpiresUtc, read.Query<SpoLoginState>().Single().EnrollmentExpiresUtc);
        }
        var second = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.EnrollmentRequired);
        var enrolled = await setup.Security.BeginRequiredTotpEnrollmentAsync(null, second);
        Assert.Equal(SpoSignInStatus.Succeeded,
            (await setup.Security.ConfirmTotpEnrollmentAsync(null, enrolled.Pending, Code(enrolled, clock))).Status);

        using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(manage.GetObjectByKey<SpoUser>(id));
            setup.Users.SetPassword(manage, user, Password, mustChangePassword: true);
            manage.CommitChanges();
        }
        clock.Advance(TimeSpan.FromSeconds(30));
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, pending, Replacement)).Status);
        var next = Pending(await setup.Security.CompleteWithTotpAsync(null, pending, Code(enrolled, clock)), SpoSignInStatus.PasswordChangeRequired);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompletePasswordChangeAsync(null, next, Replacement)).Status);
    }

    [ConformanceFact]
    public Task AnInitiallyRequiredEnrollmentStillFollowsPasswordReplacement() => CheckPasswordThenEnrollmentAsync(raiseAfterSignIn: false);

    [ConformanceFact]
    public Task AnEnrollmentRequiredAfterSignInStillFollowsPasswordReplacement() => CheckPasswordThenEnrollmentAsync(raiseAfterSignIn: true);

    private async Task CheckPasswordThenEnrollmentAsync(bool raiseAfterSignIn)
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, raiseAfterSignIn ? SpoMfaRequirement.Optional : SpoMfaRequirement.Required);
        await AddUser(setup, "member", replace: true);
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.PasswordChangeRequired);
        if (raiseAfterSignIn)
            await SetMfaRequirementAsync(setup, SpoMfaRequirement.Required);

        var enrollmentPending = Pending(await setup.Security.CompletePasswordChangeAsync(null, pending, Replacement), SpoSignInStatus.EnrollmentRequired);
        var enrollment = await setup.Security.BeginRequiredTotpEnrollmentAsync(null, enrollmentPending);
        var completed = await setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock));

        Assert.Equal(SpoSignInStatus.Succeeded, completed.Status);
        Assert.NotNull(completed.Context);
    }

    [ConformanceFact]
    public async Task AStrongerSecondFactorPolicyLeavesAPasswordChangeContinuationUnused()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Off);
        await SetMfaRequirementAsync(setup, SpoMfaRequirement.Optional);
        var key = await AddUser(setup, "member");
        await EnrollOptional(setup, clock, "member");
        await SetMfaRequirementAsync(setup, SpoMfaRequirement.Off);
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(key));
            await setup.Users.SetPasswordAsync(manage, user, Password, mustChangePassword: true);
            await manage.CommitChangesAsync();
        }
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.PasswordChangeRequired);

        await SetMfaRequirementAsync(setup, SpoMfaRequirement.Required);
        var refused = await setup.Security.CompletePasswordChangeAsync(null, pending, Replacement);
        Assert.Equal(SpoSignInStatus.Failed, refused.Status);
        Assert.Null(refused.Context);
        Assert.Null(refused.Pending);
        for (var attempt = 0; attempt < ChallengeStore.MaximumAttempts; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, pending, "short")).Status);

        await SetMfaRequirementAsync(setup, SpoMfaRequirement.Off);
        var completed = await setup.Security.CompletePasswordChangeAsync(null, pending, Replacement);
        Assert.Equal(SpoSignInStatus.Succeeded, completed.Status);
    }

    private static async Task SetMfaRequirementAsync(Setup setup, SpoMfaRequirement requirement)
    {
        await using var space = setup.Open();
        var settings = await space.Query<SpoSecuritySettings>().FirstOrDefaultAsync() ?? space.CreateObject<SpoSecuritySettings>();
        settings.Tenant = Guid.Empty;
        settings.MfaRequirement = requirement;
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task TheSameAuthenticatorStepAndTheImmediatelyOlderStepCannotBeReplayed()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        await AddUser(setup, "member");
        var (enrollment, _) = await EnrollOptional(setup, clock, "member");
        var older = Code(enrollment, clock);
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithTotpAsync(null, pending, older)).Status);
        clock.Advance(TimeSpan.FromSeconds(30));
        var current = Code(enrollment, clock);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompleteWithTotpAsync(null, pending, current)).Status);

        var replay = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithTotpAsync(null, replay, current)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithTotpAsync(null, replay, older)).Status);
    }

    [ConformanceFact]
    public async Task UnavailableKeysDoNotCountAgainstLockoutOrStopAPasswordOnlyUser()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        var memberId = await AddUser(setup, "member");
        await AddUser(setup, "password only");
        var (enrollment, _) = await EnrollOptional(setup, clock, "member");
        clock.Advance(TimeSpan.FromSeconds(30));
        keys.Available = false;

        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        var response = await setup.Security.CompleteWithTotpAsync(null, pending, Code(enrollment, clock));
        Assert.Equal(SpoSignInStatus.Failed, response.Status);
        Assert.Equal(SpoSignInFailureReason.KeyUnavailable, response.FailureReason);
        Assert.Null(response.Context);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "password only", Password)).Status);
        await using var read = setup.Open();
        Assert.Equal(0, read.Query<SpoUserState>().Single(row => row.UserId == memberId).FailedAttempts);
        Assert.Equal(0, read.Query<SpoSecurityChallenge>().Single(row => row.UserId == memberId && row.UsedUtc == null).FailedAttempts);
    }

    [ConformanceFact]
    public async Task AnEligibleRehashRunsBeforeTheSecondFactorChallengeIsIssued()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var original = Create(clock, keys, SpoMfaRequirement.Optional);
        var memberId = await AddUser(original, "member");
        await EnrollOptional(original, clock, "member");
        string before;
        await using (var read = original.Open())
            before = read.Query<SpoUser>().Single(row => row.Id == memberId).PasswordHash!;

        using var upgraded = Create(clock, keys, SpoMfaRequirement.Optional, passes: PasswordHashSettings.Default.Passes + 2);
        Pending(await upgraded.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);

        await using var inspect = upgraded.Open();
        var stored = inspect.Query<SpoUser>().Single(row => row.Id == memberId);
        Assert.NotEqual(before, stored.PasswordHash);
        Assert.Contains($",t={PasswordHashSettings.Default.Passes + 2},", stored.PasswordHash!, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task AFactorChangeWhoseEventCannotBeWrittenRollsBack()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, audit: true);
        var memberId = await AddUser(setup, "member");
        var signedIn = await setup.Security.SignInWithPasswordAsync(null, "member", Password);
        var enrollment = await setup.Security.BeginTotpEnrollmentAsync(signedIn.Context!);
        DropAuditTables();

        // Enrollment: the confirmation and its MfaEnrolled event are one unit.
        await Assert.ThrowsAnyAsync<Exception>(() => setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock)));
        await using (var read = setup.Open())
            Assert.Null(read.Query<SpoLoginState>().Single(row => row.UserId == memberId).ConfirmedUtc);
    }

    [ConformanceFact]
    public async Task RecoveryCodeRegenerationAndUseRollBackWhenTheirEventCannotBeWritten()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, audit: true);
        var memberId = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;
        List<Guid> before;
        await using (var read = setup.Open())
            before = [.. read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).Select(row => row.Id).ToList().Order()];
        Assert.Equal(10, before.Count);
        // A fresh context is made before the audit tables go, so the regeneration is refused for its event and not for a stale context.
        var first = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        var fresh = await setup.Security.CompleteWithRecoveryCodeAsync(null, first, codes[1]);
        Assert.Equal(SpoSignInStatus.Succeeded, fresh.Status);
        var freshContext = Assert.IsType<SpoSecurityContext>(fresh.Context);
        await using (var read = setup.Open())
            before = [.. read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).Select(row => row.Id).ToList().Order()];
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        DropAuditTables();

        await Assert.ThrowsAnyAsync<Exception>(() => setup.Security.RegenerateRecoveryCodesAsync(freshContext));
        await Assert.ThrowsAnyAsync<Exception>(() => setup.Security.CompleteWithRecoveryCodeAsync(null, pending, codes[0]));

        await using var inspect = setup.Open();
        var rows = inspect.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList();
        Assert.Equal(before, rows.Select(row => row.Id).Order().ToList());
        Assert.Single(rows, row => row.UsedUtc is not null); // only the code that made the fresh context
    }

    [ConformanceFact]
    public async Task AHostCommittingHandlerCannotKeepFactorRowsBackFromAFactorChange()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        var exclude = new List<Type>();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, onSystemSpace: space => space.Committing += (_, args) =>
        {
            foreach (var row in args.Pending.Where(item => exclude.Contains(item.GetType())).ToArray())
                args.Exclude(row);
        });
        var memberId = await AddUser(setup, "member");
        var signedIn = await setup.Security.SignInWithPasswordAsync(null, "member", Password);

        // Beginning an enrollment must save the factor row with its challenge.
        exclude.Add(typeof(SpoLoginState));
        var begin = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginTotpEnrollmentAsync(signedIn.Context!));
        Assert.Equal(SpoSecurityException.ServiceMisuse, begin.Code);
        await using (var read = setup.Open())
        {
            Assert.Empty(read.Query<SpoLoginState>().ToList());
            Assert.Empty(read.Query<SpoSecurityChallenge>().Where(row => row.UserId == memberId).ToList());
        }

        // Confirming must save the confirmation, with the challenge's consumption.
        exclude.Clear();
        var enrollment = await setup.Security.BeginTotpEnrollmentAsync(signedIn.Context!);
        exclude.Add(typeof(SpoLoginState));
        var confirm = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock)));
        Assert.Equal(SpoSecurityException.ServiceMisuse, confirm.Code);
        await using (var read = setup.Open())
        {
            Assert.Null(read.Query<SpoLoginState>().Single().ConfirmedUtc);
            Assert.Single(read.Query<SpoSecurityChallenge>().Where(row => row.UserId == memberId && row.UsedUtc == null).ToList());
        }

        exclude.Clear();
        var confirmed = await setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock));
        Assert.Equal(SpoSignInStatus.Succeeded, confirmed.Status);
        var context = Assert.IsType<SpoSecurityContext>(confirmed.Context);

        // Regenerating must save the replacement rows and the stamp change: without them nothing stands.
        exclude.Add(typeof(SpoRecoveryCode));
        var regenerate = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.RegenerateRecoveryCodesAsync(context));
        Assert.Equal(SpoSecurityException.ServiceMisuse, regenerate.Code);
        await using (var read = setup.Open())
            Assert.Empty(read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList());
        exclude.Clear();
        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;

        // Using a code must save its row, with the challenge's consumption.
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        exclude.Add(typeof(SpoRecoveryCode));
        var use = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.CompleteWithRecoveryCodeAsync(null, pending, codes[0]));
        Assert.Equal(SpoSecurityException.ServiceMisuse, use.Code);
        await using (var read = setup.Open())
            Assert.All(read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList(), row => Assert.Null(row.UsedUtc));
        exclude.Clear();
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompleteWithRecoveryCodeAsync(null, pending, codes[0])).Status);
    }

    // The slow hashes are made before the write transaction; the transaction applies the new codes only if the user is still the one they were made for.
    [ConformanceFact]
    public async Task RegeneratingRecoveryCodesWhileTheStampChangesFailsCleanlyAndStoresNoPartialCodes()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        var memberId = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;
        Assert.Equal(10, codes.Count);
        List<(Guid Id, string Digest)> Stored()
        {
            using var read = setup.Open();
            return read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList()
                .Select(row => (row.Id, Encoding.ASCII.GetString(row.Digest))).OrderBy(row => row.Id).ToList();
        }
        var before = Stored();
        Assert.Equal(10, before.Count);

        var service = new SecondFactorService(setup.Realm);
        await using var space = setup.Factory.CreateSystemObjectSpace("test recovery regeneration race");
        var plan = await service.PrepareRegenerationAsync(space, memberId, default);
        Assert.Equal(10, plan.Hashes.Count);

        await using (var other = setup.Open())
        {
            var user = other.Query<SpoUser>().Single(row => row.Id == memberId);
            SecurityVersions.TouchUser(other, user);
            await other.CommitChangesAsync();
        }

        var denied = await Assert.ThrowsAsync<SpoSecurityException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            var locked = await space.GetForUpdateAsync<SpoUser>(memberId, SpoLockMode.Exclusive);
            return await service.ApplyRegenerationAsync(space, locked!, plan, default);
        }));
        Assert.Equal(SpoSecurityException.ContextDenied().Code, denied.Code);
        Assert.Equal(before, Stored());
    }

    // Preparing the codes opens no transaction: the host's committed hook fires once for a regeneration, for the transaction that applies it.
    [ConformanceFact]
    public async Task RegeneratingRecoveryCodesRaisesTheHostsCommittedHookOnce()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        var raised = 0;
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, onSystemSpace: space => space.Committed += (_, _) => Interlocked.Increment(ref raised));
        await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        var before = Volatile.Read(ref raised);

        Assert.Equal(10, (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes.Count);

        Assert.Equal(1, Volatile.Read(ref raised) - before);
    }

    [ConformanceFact]
    public async Task ARegenerationWithContextReturnsAContextThatWorksWhileTheOldOneIsRefused()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");

        var result = await setup.Security.RegenerateRecoveryCodesAsync(context);

        Assert.Equal(10, result.Codes.Count);
        var fresh = Assert.IsType<SpoSecurityContext>(result.Context);
        Assert.Equal(context.UserKey, fresh.UserKey);
        Assert.Equal(context.TenantId, fresh.TenantId);
        Assert.Equal(context.CurrentCompanyId, fresh.CurrentCompanyId);
        Assert.NotEqual(context.SecurityStamp, fresh.SecurityStamp);
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.RegenerateRecoveryCodesAsync(context));
        Assert.Equal(10, (await setup.Security.RegenerateRecoveryCodesAsync(fresh)).Codes.Count);
    }

    [ConformanceFact]
    public async Task ARegenerationWithContextStillReturnsTheCodesWhenTheDatabaseFailsAfterTheCommit()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        var opened = 0;
        var failAt = 0;
        // The regeneration opens one system ObjectSpace; the check of the new context opens the next.
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, onSystemSpace: _ =>
        {
            if (++opened == failAt)
                throw new TimeoutException("The database does not answer.");
        });
        await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        failAt = opened + 2;

        var result = await setup.Security.RegenerateRecoveryCodesAsync(context);

        Assert.True(opened >= failAt);
        Assert.Equal(10, result.Codes.Count);
        Assert.Null(result.Context);
    }

    [ConformanceFact]
    public async Task ARegenerationWithContextStillReturnsTheCodesWhenTheNewContextIsRefused()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        var opened = 0;
        var deactivateAt = 0;
        Setup? created = null;
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, onSystemSpace: _ =>
        {
            // The regeneration opens one system ObjectSpace; the check of the new context opens the next, and the account goes away just before it.
            if (++opened != deactivateAt)
                return;
            using var write = created!.Open();
            write.Query<SpoUser>().Single().IsActive = false;
            write.CommitChangesAsync().GetAwaiter().GetResult();
        });
        created = setup;
        var memberId = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        deactivateAt = opened + 2;

        var result = await setup.Security.RegenerateRecoveryCodesAsync(context);

        Assert.Equal(10, result.Codes.Count);
        Assert.Null(result.Context);
        await using var read = setup.Open();
        Assert.Equal(10, read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList().Count);
    }

    // Both uses verified the code against the same snapshot of the rows; the conditional update lets exactly one of them consume it.
    [ConformanceFact]
    public async Task TwoUsesOfOneRecoveryCodeVerifiedTogetherConsumeItOnce()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        var memberId = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;

        var service = new SecondFactorService(setup.Realm);
        await using var first = setup.Factory.CreateSystemObjectSpace("test recovery use one");
        await using var second = setup.Factory.CreateSystemObjectSpace("test recovery use two");
        var proofs = await Task.WhenAll(service.VerifyRecoveryAsync(first, memberId, codes[0], default),
            service.VerifyRecoveryAsync(second, memberId, codes[0].ToLowerInvariant(), default));
        Assert.All(proofs, proof => Assert.Equal(SecondFactorService.Check.Accepted, proof.Status));
        Assert.Equal(proofs[0].RowId, proofs[1].RowId);

        var now = clock.Stored;
        async Task<SecondFactorService.Check> Consume(ISpoObjectSpace space, SecondFactorService.RecoveryProof proof) =>
            await space.ExecuteInTransactionAsync(async _ =>
            {
                var user = await space.GetForUpdateAsync<SpoUser>(memberId, SpoLockMode.Exclusive);
                var check = await service.ConsumeRecoveryAsync(space, user!, proof.RowId, now, default);
                await space.CommitChangesAsync();
                return check;
            });
        var results = new[] { await Consume(first, proofs[0]), await Consume(second, proofs[1]) };
        Assert.Single(results, check => check == SecondFactorService.Check.Accepted);
        Assert.Single(results, check => check == SecondFactorService.Check.Rejected);
        await using var read = setup.Open();
        Assert.Single(read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).ToList(), row => row.UsedUtc is not null);
    }

    // The winner verifies up to ten slow hashes inside its transaction, so on a loaded machine the other instance can wait past the database's
    // lock wait. That is the documented lock timeout (nothing written, run it again), not a result of this test: the retry still ends with
    // the code used by exactly one of the two.
    private static async Task<SpoSignInResult> RetryOnLockTimeout(Func<Task<SpoSignInResult>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (SpoLockTimeoutException) when (tries < 10)
            {
            }
        }
    }

    [ConformanceFact]
    public async Task RecoveryCodesAreReplacedAndOnlyOneInstanceCanConsumeOne()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var primary = Create(clock, keys, SpoMfaRequirement.Optional);
        using var other = Create(clock, keys, SpoMfaRequirement.Optional);
        await AddUser(primary, "member");
        var (enrollment, context) = await EnrollOptional(primary, clock, "member");
        var old = (await primary.Security.RegenerateRecoveryCodesAsync(context)).Codes;
        Assert.Equal(10, old.Count);
        Assert.Equal(10, old.Distinct(StringComparer.Ordinal).Count());

        clock.Advance(TimeSpan.FromSeconds(30));
        var proof = Pending(await primary.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        var signedIn = await primary.Security.CompleteWithTotpAsync(null, proof, Code(enrollment, clock));
        var codes = (await primary.Security.RegenerateRecoveryCodesAsync(Assert.IsType<SpoSecurityContext>(signedIn.Context))).Codes;
        var pending = Pending(await primary.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await primary.Security.CompleteWithRecoveryCodeAsync(null, pending, old[0])).Status);
        var typed = codes[0].Insert(5, "-").ToLowerInvariant();
        var attempts = await Task.WhenAll(RetryOnLockTimeout(() => primary.Security.CompleteWithRecoveryCodeAsync(null, pending, typed)),
            RetryOnLockTimeout(() => other.Security.CompleteWithRecoveryCodeAsync(null, new SpoPendingHandle(pending.Token), codes[0])));
        Assert.Single(attempts, result => result.Status == SpoSignInStatus.Succeeded);
        Assert.Single(attempts, result => result.Status == SpoSignInStatus.Failed);
        var another = Pending(await primary.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await primary.Security.CompleteWithRecoveryCodeAsync(null, another, codes[0])).Status);
        await using var read = primary.Open();
        var rows = read.Query<SpoRecoveryCode>().ToList();
        Assert.Equal(10, rows.Count);
        Assert.Single(rows, row => row.UsedUtc is not null);
        var salts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var salt = new byte[PhcString.SaltLength];
            var tag = new byte[PhcString.TagLength];
            Assert.True(PhcString.TryRead(Encoding.ASCII.GetString(row.Digest), PasswordHashSettings.Default, salt, tag,
                out var memoryKiB, out var passes));
            Assert.True(memoryKiB >= 19 * 1024);
            Assert.True(passes >= 2);
            Assert.True(salts.Add(Convert.ToHexString(salt)));
        }
    }

    [ConformanceFact]
    public async Task AnAuthenticatorDoesNotCountAsTheUsersLastPrimaryFactor()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        Guid userId;
        await using (var seed = setup.Open())
        {
            var user = await setup.Users.CreateUserAsync<SpoUser>(seed, "external user");
            await setup.Users.AddExternalLoginAsync(seed, user, "directory", "external subject");
            await seed.CommitChangesAsync();
            userId = user.Id;
        }
        var signIn = await setup.Security.SignInWithExternalAsync(null, "directory", "external subject");
        var enrollment = await setup.Security.BeginTotpEnrollmentAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        Assert.Equal(SpoSignInStatus.Succeeded,
            (await setup.Security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, Code(enrollment, clock))).Status);
        await using var manage = setup.Open();
        var userToManage = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(userId));
        await setup.Users.RemoveLoginAsync(manage, userToManage, "directory", "external subject");
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => manage.CommitChangesAsync());
        Assert.Contains(error.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
    }

    [ConformanceFact]
    public async Task FailedAuthenticatorAndRecoveryAttemptsShareTheAccountLockout()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional);
        await AddUser(setup, "member");
        var (enrollment, context) = await EnrollOptional(setup, clock, "member");
        _ = await setup.Security.RegenerateRecoveryCodesAsync(context);
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        var previous = Code(enrollment, clock);
        for (var index = 0; index < 3; index++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithTotpAsync(null, pending, previous)).Status);
        for (var index = 0; index < 2; index++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithRecoveryCodeAsync(null, pending, "invalid!")).Status);

        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", Password)).Status);
        // The session goes on and may regenerate its codes; no code is checked while the lock runs, not even the right one.
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompleteWithTotpAsync(null, pending, Code(enrollment, clock))).Status);
        Assert.Equal(10, (await setup.Security.RegenerateRecoveryCodesAsync(await setup.Security.CreateContextAsync(null, context.UserKey!.Value,
            await StampAsync(setup, context.UserKey!.Value)))).Codes.Count);
        await using var read = setup.Open();
        Assert.Equal(5, read.Query<SpoUserState>().Single().FailedAttempts);
    }

    private static async Task<Guid> StampAsync(Setup setup, Guid user)
    {
        await using var space = setup.Open();
        return (await space.GetObjectByKeyAsync<SpoUser>(user))!.SecurityStamp;
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AResetSecondFactorRemovesTheAuthenticatorAndRecoveryCodesAndAudits(bool async)
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, audit: true);
        var id = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        _ = await setup.Security.RegenerateRecoveryCodesAsync(context);
        var before = await StampAsync(setup, id);

        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(id));
            if (async)
            {
                await setup.Users.ResetSecondFactorAsync(manage, user);
                await manage.CommitChangesAsync();
            }
            else
            {
                setup.Users.ResetSecondFactor(manage, user);
                manage.CommitChanges();
            }
        }

        Assert.NotEqual(before, await StampAsync(setup, id));
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "member", Password)).Status);
        await using var read = setup.Open();
        Assert.Empty(read.Query<SpoLoginState>().ToList());
        Assert.Empty(read.Query<SpoRecoveryCode>().ToList());
        Assert.Single(await read.Audit.Query().ToListAsync(), item => item.Kind == SpoAuditKind.SecondFactorReset);
    }

    [ConformanceFact]
    public async Task RequiredForAdminsChecksEveryCompany()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.RequiredForAdmins, company: true);
        await setup.Security.SeedRolesAsync(null);
        await AddUser(setup, "admin", company: Guid.CreateVersion7());
        await AddUser(setup, "plain");

        Assert.Equal(SpoSignInStatus.EnrollmentRequired, (await setup.Security.SignInWithPasswordAsync(null, "admin", Password)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "plain", Password)).Status);
    }

    [ConformanceFact]
    public async Task ExternalAssuranceRequiresTheTenantToOptInAndTheModelToPermitIt()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Required);
        await using (var seed = setup.Open())
        {
            var user = await setup.Users.CreateUserAsync<SpoUser>(seed, "member");
            await setup.Users.AddExternalLoginAsync(seed, user, "directory", "external member");
            await seed.CommitChangesAsync();
        }
        Assert.Equal(SpoSignInStatus.EnrollmentRequired,
            (await setup.Security.SignInWithExternalAsync(null, "directory", "external member")).Status);

        await using (var settings = setup.Open())
        {
            var row = settings.CreateObject<SpoSecuritySettings>();
            row.Tenant = Guid.Empty;
            row.ExternalLoginSatisfiesMfa = true;
            await settings.CommitChangesAsync();
        }
        Assert.Equal(SpoSignInStatus.Succeeded,
            (await setup.Security.SignInWithExternalAsync(null, "directory", "external member")).Status);

        using var refusing = Create(clock, keys, SpoMfaRequirement.Required, external: SpoExternalLoginMfa.Never);
        Assert.Equal(SpoSignInStatus.EnrollmentRequired,
            (await refusing.Security.SignInWithExternalAsync(null, "directory", "external member")).Status);
        await using var refusedSettings = refusing.Open();
        var existing = refusedSettings.Query<SpoSecuritySettings>().Single();
        existing.MfaRequirement = SpoMfaRequirement.Optional;
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => refusedSettings.CommitChangesAsync());
        Assert.Contains(error.Rejections, rejection => rejection.Code == SpoSecurityException.MfaConfigurationInvalid);
    }

    [ConformanceFact]
    public async Task AuthenticatorAndRecoverySecretsAreAbsentFromTraceAndAudit()
    {
        var clock = new Clock();
        var trace = new RecordingTrace();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, trace: trace);
        await AddUser(setup, "member");
        var (enrollment, context) = await EnrollOptional(setup, clock, "member");
        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;
        var pending = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompleteWithRecoveryCodeAsync(null, pending, codes[0])).Status);

        var markers = new[] { enrollment.Secret, enrollment.Pending.Token, pending.Token, codes[0] };
        foreach (var entry in trace.Entries)
            foreach (var marker in markers)
            {
                Assert.DoesNotContain(marker, entry.AllText, StringComparison.Ordinal);
                foreach (var parameter in entry.Command?.Parameters ?? [])
                    Assert.DoesNotContain(marker, parameter.Value ?? "", StringComparison.Ordinal);
            }
        await using var read = setup.Open();
        var events = await read.Audit.Query().IncludeValues().ToListAsync();
        Assert.Single(events, row => row.Kind == SpoAuditKind.MfaEnrolled);
        Assert.Single(events, row => row.Kind == SpoAuditKind.RecoveryCodesRegenerated);
        Assert.Single(events, row => row.Kind == SpoAuditKind.RecoveryCodeUsed);
        Assert.All(events, entry => Assert.DoesNotContain(entry.Values, value => markers.Any(marker =>
            (value.NewValue ?? "").Contains(marker, StringComparison.Ordinal) || (value.OldValue ?? "").Contains(marker, StringComparison.Ordinal))));
        Assert.Equal(48, read.Query<SpoLoginState>().Single().EncryptedSecret.Length);
    }

    private static string Code(SpoAuthenticatorEnrollment enrollment, Clock clock)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        Span<byte> secret = stackalloc byte[Totp.SecretLength];
        var buffer = 0;
        var bits = 0;
        var offset = 0;
        try
        {
            foreach (var character in enrollment.Secret)
            {
                buffer = (buffer << 5) | alphabet.IndexOf(character, StringComparison.Ordinal);
                bits += 5;
                if (bits < 8)
                    continue;
                bits -= 8;
                secret[offset++] = (byte)(buffer >> bits);
            }
            Assert.Equal(Totp.SecretLength, offset);
            return Totp.CodeAt(secret, Totp.StepAt(clock.GetUtcNow())).ToString("D6", CultureInfo.InvariantCulture);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    [ConformanceFact]
    public async Task AnEnrollmentThatExpiresWhileItIsSetUpStoresNeitherTheSetupNorTheConsumption()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Required);
        var memberId = await AddUser(setup, "member");
        var signedIn = await setup.Security.SignInWithPasswordAsync(null, "member", Password);
        Assert.Equal(SpoSignInStatus.EnrollmentRequired, signedIn.Status);
        // Calls of the service's clock: 1 finds the continuation, 2 and 3 are taken inside the unit, 4 is the check before the commit.
        clock.JumpAt = 4;

        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginRequiredTotpEnrollmentAsync(null, signedIn.Pending!));

        clock.JumpAt = 0;
        await using var inspect = setup.Open();
        Assert.Empty(inspect.Query<SpoLoginState>().Where(row => row.UserId == memberId).ToList());
        Assert.All(inspect.Query<SpoSecurityChallenge>().Where(row => row.UserId == memberId).ToList(), row => Assert.Null(row.UsedUtc));
    }

    [ConformanceFact]
    public async Task RecoveryCodeRegenerationReturnsItsCodesWhenAnAfterCommitHandlerFails()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        var fail = false;
        using var setup = Create(clock, keys, SpoMfaRequirement.Optional, onSystemSpace: space => space.Committed += (_, _) =>
        {
            if (fail)
                throw new InvalidOperationException("handler of the host");
        });
        var memberId = await AddUser(setup, "member");
        var (_, context) = await EnrollOptional(setup, clock, "member");
        List<Guid> before;
        await using (var read = setup.Open())
            before = [.. read.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).Select(row => row.Id).ToList()];
        fail = true;

        var codes = (await setup.Security.RegenerateRecoveryCodesAsync(context)).Codes;

        fail = false;
        Assert.Equal(10, codes.Count);
        await using var inspect = setup.Open();
        var after = inspect.Query<SpoRecoveryCode>().Where(row => row.UserId == memberId).Select(row => row.Id).ToList();
        Assert.Equal(10, after.Count);
        Assert.Empty(after.Intersect(before));
    }
}
