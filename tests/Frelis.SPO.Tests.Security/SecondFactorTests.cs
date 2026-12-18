using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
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
        private DateTimeOffset now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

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

    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users) : IDisposable
    {
        internal ISpoObjectSpace Open() => Factory.CreateSystemObjectSpace("test MFA setup and verification");
        public void Dispose() => Factory.Dispose();
    }

    private Setup Create(Clock clock, TenantKeys keys, SpoMfaRequirement requirement, bool company = false, RecordingTrace? trace = null,
        SpoExternalLoginMfa external = SpoExternalLoginMfa.TenantChooses)
    {
        var builder = new SpoModelBuilder().UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, options => options.RequireMfa(requirement).ExternalLoginMfa(external)
                .PasswordHashing(maxConcurrentPasswordHashes: 2)
                .Roles(roles => roles.Add("Test.Admin").Administrative()));
        if (company)
            builder.UseCompanyMode();
        if (trace is not null)
            builder.UseTrace(trace).UseAudit(SpoAuditLevel.Security, audit => audit.NoSeals());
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
        return new(factory, SpoSecurity.Create(definition, factory), SpoSecurity.CreateUserService(definition));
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
    public async Task RequiredEnrollmentExpiresAndAnEnrolledFactorComesBeforePasswordReplacement()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var setup = Create(clock, keys, SpoMfaRequirement.Required);
        var id = await AddUser(setup, "member");
        var first = Pending(await setup.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.EnrollmentRequired);
        clock.Advance(TimeSpan.FromMinutes(2));
        var unconfirmed = await setup.Security.BeginRequiredTotpEnrollmentAsync(null, first);
        var deadline = clock.GetUtcNow().UtcDateTime.AddMinutes(3);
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
    public async Task RecoveryCodesAreReplacedAndOnlyOneInstanceCanConsumeOne()
    {
        var clock = new Clock();
        using var keys = new TenantKeys();
        using var primary = Create(clock, keys, SpoMfaRequirement.Optional);
        using var other = Create(clock, keys, SpoMfaRequirement.Optional);
        await AddUser(primary, "member");
        var (enrollment, context) = await EnrollOptional(primary, clock, "member");
        var old = await primary.Security.RegenerateRecoveryCodesAsync(context);
        Assert.Equal(10, old.Count);
        Assert.Equal(10, old.Distinct(StringComparer.Ordinal).Count());

        clock.Advance(TimeSpan.FromSeconds(30));
        var proof = Pending(await primary.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        var signedIn = await primary.Security.CompleteWithTotpAsync(null, proof, Code(enrollment, clock));
        var codes = await primary.Security.RegenerateRecoveryCodesAsync(Assert.IsType<SpoSecurityContext>(signedIn.Context));
        var pending = Pending(await primary.Security.SignInWithPasswordAsync(null, "member", Password), SpoSignInStatus.SecondFactorRequired);
        Assert.Equal(SpoSignInStatus.Failed, (await primary.Security.CompleteWithRecoveryCodeAsync(null, pending, old[0])).Status);
        var typed = codes[0].Insert(5, "-").ToLowerInvariant();
        var attempts = await Task.WhenAll(primary.Security.CompleteWithRecoveryCodeAsync(null, pending, typed),
            other.Security.CompleteWithRecoveryCodeAsync(null, new SpoPendingHandle(pending.Token), codes[0]));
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

        Assert.Equal(SpoSignInStatus.LockedOut, (await setup.Security.SignInWithPasswordAsync(null, "member", Password)).Status);
        await using var read = setup.Open();
        Assert.Equal(5, read.Query<SpoUserState>().Single().FailedAttempts);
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
        var codes = await setup.Security.RegenerateRecoveryCodesAsync(context);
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
}
