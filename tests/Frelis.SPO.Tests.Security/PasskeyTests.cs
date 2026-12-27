using System.Formats.Asn1;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>WebAuthn registration and sign-in against each configured provider.</summary>
public abstract class PasskeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Origin = "https://login.example.com";
    private const string Password = "conformance password 37556";
    private const string UserName = "member";
    private const int JumpRead = 3;

    private sealed class Clock : TimeProvider
    {
        // Finer than a microsecond, as the system clock is: a database that keeps microseconds refuses such a value.
        private DateTimeOffset now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

        /// <summary>The time as the sign-in rows keep it, in whole microseconds.</summary>
        internal DateTime Stored => new(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

        internal void Advance(TimeSpan interval) => now = now.Add(interval);

        internal int Reads { get; private set; }

        // Moves the clock when the service reads it for the given time, so a test can cross a deadline inside one asynchronous step.
        internal int? JumpAtRead { get; set; }

        internal TimeSpan Jump { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            if (++Reads == JumpAtRead)
                now = now.Add(Jump);
            return now;
        }
    }

    private sealed class Keys : ISpoTenantKeyProvider, IDisposable
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        public byte[]? GetRootKey(Guid tenantId) => key;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(key);
        public void Dispose() => CryptographicOperations.ZeroMemory(key);
    }

    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users, SpoModelDefinition Definition) : IDisposable
    {
        internal ISpoObjectSpace Open(Guid? tenant = null) =>
            Factory.CreateSystemObjectSpace("test passkey setup and verification", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);

        public void Dispose() => Factory.Dispose();
    }

    private Setup Create(Clock clock, Keys? keys = null, SpoMfaRequirement requirement = SpoMfaRequirement.Off, bool tenant = false,
        bool removePassword = false, RecordingTrace? trace = null, Action<ISpoObjectSpace>? onSystemSpace = null, bool audit = false)
    {
        var builder = new SpoModelBuilder().UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, options =>
            {
                options.Passkeys("example.com", Origin).RequireMfa(requirement).PasswordHashing(maxConcurrentPasswordHashes: 2);
                if (removePassword)
                    options.RemovePasswordOnPasskey();
            });
        if (tenant)
            builder.UseTenantMode();
        if (trace is not null)
            builder.UseTrace(trace);
        if (audit || trace is not null)
            builder.UseAudit(SpoAuditLevel.Security, settings => settings.NoSeals());
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                if (keys is not null)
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
        return new(factory, SpoSecurity.Create(definition, serviceFactory), SpoSecurity.CreateUserService(definition), definition);
    }

    private static Action<ISpoObjectSpace> Excluding(List<Type> exclude) => space => space.Committing += (_, args) =>
    {
        foreach (var row in args.Pending.Where(item => exclude.Contains(item.GetType())).ToArray())
            args.Exclude(row);
    };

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

    private static async Task<Guid> AddUser(Setup setup, Guid? tenant = null, string name = UserName)
    {
        await using var space = setup.Open(tenant);
        var user = await setup.Users.CreateUserAsync<SpoUser>(space, name, Password);
        await space.CommitChangesAsync();
        return user.Id;
    }

    private static async Task<(SpoSecurityContext Context, SpoPasskeyRequest Request)> RegisterAsync(Setup setup, SoftwareAuthenticator authenticator,
        Guid? tenant = null, uint counter = 0)
    {
        var signIn = await setup.Security.SignInWithPasswordAsync(tenant, UserName, Password);
        var request = signIn.Status == SpoSignInStatus.EnrollmentRequired
            ? await setup.Security.BeginRequiredPasskeyRegistrationAsync(tenant, signIn.Pending!)
            : await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        var registration = await setup.Security.CompletePasskeyRegistrationAsync(tenant, request.Pending, authenticator.Register(request, Origin, counter));
        Assert.True(registration.Registered);
        var result = registration.SignIn;
        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        return (Assert.IsType<SpoSecurityContext>(result.Context), request);
    }

    private static async Task<SpoSignInResult> AssertAsync(Setup setup, SoftwareAuthenticator authenticator, Guid? tenant = null, uint counter = 0)
    {
        var request = await setup.Security.BeginPasskeySignInAsync(tenant, "host-source-test");
        return await setup.Security.CompletePasskeySignInAsync(tenant, request.Pending, authenticator.Assert(request, Origin, counter));
    }

    [ConformanceFact]
    public void IncompleteOrUnrelatedRelyingPartyConfigIsRefused()
    {
        Assert.Equal(SpoSecurityException.PasskeyConfigurationInvalid,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.Passkeys("example.com"))).Code);
        Assert.Equal(SpoSecurityException.PasskeyConfigurationInvalid,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.Passkeys("example.com", "https://other.example"))).Code);
        Assert.Equal(SpoSecurityException.PasskeyConfigurationInvalid,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.Passkeys("example.com", "https://login.example.com/path"))).Code);
        Assert.Equal(SpoSecurityException.PasskeyConfigurationInvalid,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.RemovePasswordOnPasskey())).Code);
        Assert.Equal(SpoSecurityException.ExternalIdentityWithBuiltInOption,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(options => options.Passkeys("example.com", Origin).ExternalIdentity())).Code);
    }

    [ConformanceFact]
    public async Task RequiredEnrollmentDiscoverableAndPasswordSecondFactorUseTheSameCredential()
    {
        using var keys = new Keys();
        using var setup = Create(new Clock(), keys, SpoMfaRequirement.Required);
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);

        var (context, registration) = await RegisterAsync(setup, authenticator, counter: 1);
        Assert.Equal(id, context.UserKey);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeyRegistrationAsync(null, registration.Pending, "{}")).SignIn.Status);

        var next = await setup.Security.BeginPasskeyRegistrationAsync(context);
        using var nextOptions = JsonDocument.Parse(next.OptionsJson);
        var existing = Assert.Single(nextOptions.RootElement.GetProperty("excludeCredentials").EnumerateArray());
        Assert.Equal(authenticator.CredentialId, existing.GetProperty("id").GetString());
        Assert.Equal("none", nextOptions.RootElement.GetProperty("attestation").GetString());
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.CompletePasskeyRegistrationAsync(null, next.Pending, authenticator.Register(next, Origin))).SignIn.Status);

        var password = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, password.Status);
        var second = await setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompletePasskeySignInAsync(null, second.Pending,
            authenticator.Assert(second, Origin, counter: 2, verified: false, includeHandle: false))).Status);
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!));

        var discoverable = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        using var discoverableOptions = JsonDocument.Parse(discoverable.OptionsJson);
        Assert.Empty(discoverableOptions.RootElement.GetProperty("allowCredentials").EnumerateArray());
        Assert.Equal("required", discoverableOptions.RootElement.GetProperty("userVerification").GetString());
        var signature = authenticator.Assert(discoverable, Origin, counter: 3);
        Assert.Equal(id, (await setup.Security.CompletePasskeySignInAsync(null, discoverable.Pending, signature)).Context?.UserKey);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, discoverable.Pending, signature)).Status);

        using var read = setup.Open();
        var stored = Assert.Single(read.Query<SpoPasskey>().ToList());
        Assert.Equal(SoftwareAuthenticator.ModelId, stored.AuthenticatorModelId);
        Assert.Equal(3, stored.SignatureCounter);
        Assert.NotEmpty(stored.PublicKey);
        Assert.NotNull(read.Query<SpoUser>().Single().PasswordHash);
    }

    [ConformanceFact]
    public async Task TenantOriginRelyingPartyUserHandleAndVerificationAreEnforced()
    {
        using var setup = Create(new Clock(), tenant: true);
        using var authenticator = new SoftwareAuthenticator();
        var tenant = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await AddUser(setup, tenant);
        await AddUser(setup, other);
        await RegisterAsync(setup, authenticator, tenant);

        var wrongTenant = await setup.Security.BeginPasskeySignInAsync(other, "host-source-test");
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(other, wrongTenant.Pending,
            authenticator.Assert(wrongTenant, Origin))).Status);

        var request = await setup.Security.BeginPasskeySignInAsync(tenant, "host-source-test");
        var valid = authenticator.Assert(request, Origin);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(other, request.Pending, valid)).Status);
        var invalid = new[]
        {
            authenticator.Assert(request, "https://other.example.com"),
            authenticator.Assert(request, Origin, relyingParty: "other.example.com"),
            authenticator.Assert(request, Origin, overrideHandle: Guid.NewGuid().ToByteArray()),
            authenticator.Assert(request, Origin, verified: false),
        };
        foreach (var response in invalid)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(tenant, request.Pending, response)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompletePasskeySignInAsync(tenant, request.Pending, valid)).Status);
    }

    [ConformanceFact]
    public async Task CounterRollbackIsAuditedAndSyncedCredentialsCanKeepZero()
    {
        var trace = new RecordingTrace();
        using var setup = Create(new Clock(), trace: trace);
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var (_, registration) = await RegisterAsync(setup, authenticator);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator, counter: 5)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await AssertAsync(setup, authenticator, counter: 4)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await AssertAsync(setup, authenticator)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator, counter: 6)).Status);

        var marks = new[] { authenticator.CredentialId, registration.Pending.Token };
        foreach (var entry in trace.Entries)
            foreach (var mark in marks)
            {
                Assert.DoesNotContain(mark, entry.AllText, StringComparison.Ordinal);
                foreach (var parameter in entry.Command?.Parameters ?? [])
                    Assert.DoesNotContain(mark, parameter.Value ?? "", StringComparison.Ordinal);
            }
        await using var read = setup.Open();
        var events = await read.Audit.Query().IncludeValues().ToListAsync();
        Assert.Single(events, row => row.Kind == SpoAuditKind.PasskeyRegistered);
        Assert.Equal(2, events.Count(row => row.Kind == SpoAuditKind.PasskeyCloneSuspected));
        Assert.All(events, entry => Assert.DoesNotContain(entry.Values, value => marks.Any(mark =>
            (value.NewValue ?? "").Contains(mark, StringComparison.Ordinal) || (value.OldValue ?? "").Contains(mark, StringComparison.Ordinal))));
    }

    [ConformanceFact]
    public async Task APasskeySignsInDuringAPasswordLockoutButNotUnderAnAdministratorLock()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        await RegisterAsync(setup, authenticator);

        for (var index = 0; index < 5; index++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, UserName, "wrong")).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, UserName, Password)).Status);
        var during = await AssertAsync(setup, authenticator);
        Assert.Equal(id, during.Context?.UserKey);
        // The success lifts nothing, and the session it made can register another passkey.
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, UserName, Password)).Status);
        await using (var read = setup.Open())
            Assert.Equal(5, read.Query<SpoUserState>().Single().FailedAttempts);
        using var second = new SoftwareAuthenticator();
        var request = await setup.Security.BeginPasskeyRegistrationAsync(during.Context!);
        Assert.True((await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, second.Register(request, Origin))).Registered);
        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, UserName, Password)).Status);

        await using var manage = setup.Open();
        var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(id));
        user.IsLocked = true;
        await manage.CommitChangesAsync();
        Assert.Equal(SpoSignInStatus.Failed, (await AssertAsync(setup, authenticator)).Status);
        user.IsLocked = null;
        user.IsActive = false;
        await manage.CommitChangesAsync();
        Assert.Equal(SpoSignInStatus.Failed, (await AssertAsync(setup, authenticator)).Status);
    }

    [ConformanceFact]
    public async Task ReissuingASecondFactorChallengeKeepsThePasswordContinuationAttemptLimit()
    {
        using var keys = new Keys();
        using var setup = Create(new Clock(), keys, SpoMfaRequirement.Required);
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        await RegisterAsync(setup, authenticator);
        var password = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, password.Status);
        for (var index = 0; index < ChallengeStore.MaximumAttempts; index++)
        {
            var next = await setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!);
            var rejected = await setup.Security.CompletePasskeySignInAsync(null, next.Pending, "{}");
            Assert.Equal(SpoSignInStatus.Failed, rejected.Status);
        }
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, UserName, Password)).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator)).Status);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedPasskeysNoLongerSignInAndTheUserGetsANewStamp(bool async)
    {
        using var setup = Create(new Clock(), audit: true);
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        var (context, _) = await RegisterAsync(setup, authenticator);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator)).Status);

        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(id));
            if (async)
            {
                await setup.Users.RemovePasskeysAsync(manage, user);
                await manage.CommitChangesAsync();
            }
            else
            {
                setup.Users.RemovePasskeys(manage, user);
                manage.CommitChanges();
            }
        }

        Assert.Equal(SpoSignInStatus.Failed, (await AssertAsync(setup, authenticator)).Status);
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.CreateContextAsync(null, id, context.SecurityStamp!.Value));
        await using var read = setup.Open();
        Assert.Empty(read.Query<SpoPasskey>().ToList());
        Assert.Single(await read.Audit.Query().ToListAsync(), item => item.Kind == SpoAuditKind.PasskeyRemoved);
    }

    [ConformanceFact]
    public async Task AUserWithPasskeysOnlyNeedsAPasswordBeforeTheyAreRemoved()
    {
        using var setup = Create(new Clock(), removePassword: true);
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        await RegisterAsync(setup, authenticator);
        await using var manage = setup.Open();
        var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(id));

        var error = await Record.ExceptionAsync(async () =>
        {
            await setup.Users.RemovePasskeysAsync(manage, user);
            await manage.CommitChangesAsync();
        });
        Assert.Equal(SpoSecurityException.PrimaryFactorRequired, Assert.Single(Assert.IsType<SpoCommitRejectedException>(error).Rejections).Code);
        manage.Rollback();
        await setup.Users.SetPasswordAsync(manage, user, "another strong password 7!");
        await setup.Users.RemovePasskeysAsync(manage, user);
        await manage.CommitChangesAsync();
        Assert.Empty(manage.Query<SpoPasskey>().ToList());
    }

    [ConformanceFact]
    public async Task DiscoverableAssertionHonorsRequiredPasswordChange()
    {
        using var setup = Create(new Clock());
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        await RegisterAsync(setup, authenticator);
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(id));
            await setup.Users.SetPasswordAsync(manage, user, Password, mustChangePassword: true);
            await manage.CommitChangesAsync();
        }
        var result = await AssertAsync(setup, authenticator);
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, result.Status);
        Assert.Null(result.Context);
        Assert.NotNull(result.Pending);
    }

    [ConformanceFact]
    public void ParserExceptionClassificationIsUniform()
    {
        var classifier = typeof(PasskeyService).GetMethod("IsRejectedInput", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True((bool)classifier.Invoke(null, [new AsnContentException()])!);
        Assert.True((bool)classifier.Invoke(null, [new InvalidOperationException()])!);
        Assert.False((bool)classifier.Invoke(null, [new OperationCanceledException()])!);
    }

    [ConformanceFact]
    public async Task MalformedBinaryCeremonyInputsAreRefused()
    {
        using var setup = Create(new Clock());
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var registration = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        var malformedAttestation = JsonNode.Parse(authenticator.Register(registration, Origin))!;
        malformedAttestation["response"]!["attestationObject"] = "AQID";
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeyRegistrationAsync(null, registration.Pending, malformedAttestation.ToJsonString())).SignIn.Status);
        // Use a fresh enrolled fixture for the local assertion parser checks.
        using var enrolled = new SoftwareAuthenticator();
        await RegisterAsync(setup, enrolled);
        var assertion = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        var malformedSignature = JsonNode.Parse(enrolled.Assert(assertion, Origin))!;
        malformedSignature["response"]!["signature"] = "AQID";
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, assertion.Pending, malformedSignature.ToJsonString())).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, assertion.Pending, "{")).Status);
    }

    [ConformanceFact]
    public async Task CredentialCanReplacePasswordAndCountsAsAPrimaryFactor()
    {
        using var setup = Create(new Clock(), removePassword: true);
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        await RegisterAsync(setup, authenticator);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, UserName, Password)).Status);
        Assert.Equal(id, (await AssertAsync(setup, authenticator)).Context?.UserKey);

        await using var read = setup.Open();
        Assert.Null(read.Query<SpoUser>().Single().PasswordHash);
    }

    [ConformanceFact]
    public async Task AHostCommittingHandlerCannotKeepPasskeyRowsBackFromARegistration()
    {
        var exclude = new List<Type>();
        using var setup = Create(new Clock(), new Keys(), SpoMfaRequirement.Required, removePassword: true, onSystemSpace: Excluding(exclude));
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);

        foreach (var excluded in new[] { typeof(SpoPasskey), typeof(SpoUser) })
        {
            exclude.Clear();
            var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
            Assert.Equal(SpoSignInStatus.EnrollmentRequired, signIn.Status);
            var request = await setup.Security.BeginRequiredPasskeyRegistrationAsync(null, signIn.Pending!);
            exclude.Add(excluded);
            var failure = await Assert.ThrowsAsync<SpoSecurityException>(() =>
                setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, authenticator.Register(request, Origin)));
            Assert.Equal(SpoSecurityException.ServiceMisuse, failure.Code);

            // Nothing of the unit stands: no credential, the password, and a continuation that can still finish.
            await using (var read = setup.Open())
            {
                Assert.Empty(read.Query<SpoPasskey>().ToList());
                Assert.NotNull(read.Query<SpoUser>().Single().PasswordHash);
                Assert.Empty(read.Query<SpoSecurityChallenge>().Where(row => row.UserId == id && row.UsedUtc != null).ToList());
            }
            exclude.Clear();
            if (excluded == typeof(SpoUser))
                Assert.Equal(SpoSignInStatus.Succeeded,
                    (await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, authenticator.Register(request, Origin))).SignIn.Status);
        }
    }

    [ConformanceFact]
    public async Task APasskeyChallengeWhoseRowWasExcludedIsNotHandedOut()
    {
        var exclude = new List<Type>();
        using var setup = Create(new Clock(), new Keys(), SpoMfaRequirement.Optional, onSystemSpace: Excluding(exclude));
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var (context, _) = await RegisterAsync(setup, authenticator);
        var password = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, password.Status);

        exclude.Add(typeof(SpoSecurityChallenge));
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeyRegistrationAsync(context));
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeySignInAsync(null, "host-source-test"));
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!));
        exclude.Clear();
        await setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!);
    }

    [ConformanceFact]
    public async Task APasskeyRejectionAndAnAcceptedCounterAreVerifiedAsPersisted()
    {
        var exclude = new List<Type>();
        using var setup = Create(new Clock(), new Keys(), SpoMfaRequirement.Optional, onSystemSpace: Excluding(exclude));
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        await RegisterAsync(setup, authenticator, counter: 5);

        // A rejected second-factor assertion counts toward the lockout only if the account state was stored.
        var password = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var second = await setup.Security.BeginPasskeySecondFactorAsync(null, password.Pending!);
        exclude.Add(typeof(SpoUserState));
        var refused = await Assert.ThrowsAsync<SpoSecurityException>(() =>
            setup.Security.CompletePasskeySignInAsync(null, second.Pending, authenticator.Assert(second, Origin, 3)));
        Assert.Equal(SpoSecurityException.ServiceMisuse, refused.Code);
        await using (var read = setup.Open())
        {
            Assert.All(read.Query<SpoUserState>().Where(row => row.UserId == id).ToList(), row => Assert.Equal(0, row.FailedAttempts));
        }

        // An accepted counter must be stored with the sign-in that consumed it.
        exclude.Clear();
        var discoverable = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        exclude.Add(typeof(SpoPasskey));
        var excluded = await Assert.ThrowsAsync<SpoSecurityException>(() =>
            setup.Security.CompletePasskeySignInAsync(null, discoverable.Pending, authenticator.Assert(discoverable, Origin, 9)));
        Assert.Equal(SpoSecurityException.ServiceMisuse, excluded.Code);
        await using (var read = setup.Open())
            Assert.Equal(5, read.Query<SpoPasskey>().Single().SignatureCounter);
        exclude.Clear();
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator, counter: 9)).Status);
    }

    [ConformanceFact]
    public async Task AFailedPasskeyEventWriteRollsRegistrationBackButNeverReplacesARefusal()
    {
        var trace = new RecordingTrace();
        using var setup = Create(new Clock(), trace: trace);
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var (_, _) = await RegisterAsync(setup, authenticator, counter: 5);
        await using (var read = setup.Open())
            Assert.Single((await read.Audit.Query().ToListAsync()), row => row.Kind == SpoAuditKind.PasskeyRegistered);

        // The clone suspicion is best effort: with the audit storage gone the rejection is still the answer.
        var request = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        var rejected = authenticator.Assert(request, Origin, 2);
        DropAuditTables();
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, request.Pending, rejected)).Status);
    }

    [ConformanceFact]
    public async Task APasskeyRegistrationWhoseEventCannotBeWrittenDoesNotStand()
    {
        using var setup = Create(new Clock(), trace: new RecordingTrace());
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        var response = authenticator.Register(request, Origin);
        DropAuditTables();
        await Assert.ThrowsAnyAsync<Exception>(() => setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, response));
        await using var read = setup.Open();
        Assert.Empty(read.Query<SpoPasskey>().ToList());
    }

    [ConformanceFact]
    public async Task PasskeyRegistrationIsRefusedWhenItsVerificationCrossesTheEnrollmentDeadline()
    {
        var clock = new Clock();
        using var setup = Create(clock, new Keys(), SpoMfaRequirement.Required, removePassword: true);
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginRequiredPasskeyRegistrationAsync(null, signIn.Pending!);
        var response = authenticator.Register(request, Origin);

        // The deadline passes between the check before the verification and the consumption after it.
        clock.JumpAtRead = clock.Reads + JumpRead;
        clock.Jump = TimeSpan.FromMinutes(30);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, response)).SignIn.Status);
        await using var inspect = setup.Open();
        Assert.Empty(inspect.Query<SpoPasskey>().ToList());
        Assert.NotNull(inspect.Query<SpoUser>().Single().PasswordHash);
    }

    [ConformanceFact]
    public async Task ExpiredMalformedAndExhaustedRequestsFailClosed()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        await RegisterAsync(setup, authenticator);

        var expired = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, expired.Pending, authenticator.Assert(expired, Origin))).Status);
        var limited = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        string[] invalid = ["{", "{}", "[]", "marker-'quoted'", new('x', 129 * 1024)];
        foreach (var response in invalid)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, limited.Pending, response)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasskeySignInAsync(null, limited.Pending,
            authenticator.Assert(limited, Origin))).Status);
        Assert.Equal(SpoSignInStatus.Succeeded, (await AssertAsync(setup, authenticator)).Status);
        using var read = setup.Open();
        Assert.Equal(1, read.Query<SpoPasskey>().Count());
    }

    [ConformanceFact]
    public async Task TwoServiceInstancesHaveOneChallengeWinner()
    {
        using var setup = Create(new Clock());
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        await RegisterAsync(setup, authenticator);
        var other = SpoSecurity.Create(setup.Definition, setup.Factory);
        var request = await setup.Security.BeginPasskeySignInAsync(null, "host-source-test");
        var response = authenticator.Assert(request, Origin, counter: 1);
        var results = await Task.WhenAll(setup.Security.CompletePasskeySignInAsync(null, request.Pending, response),
            other.CompletePasskeySignInAsync(null, request.Pending, response));
        Assert.Single(results, result => result.Status == SpoSignInStatus.Succeeded);
        Assert.Single(results, result => result.Status == SpoSignInStatus.Failed);
    }

    [ConformanceFact]
    public async Task DiscoverableChallengeLimitIsSourceScopedAndExpires()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var independent = SpoSecurity.Create(setup.Definition, setup.Factory);
        for (var index = 0; index < ChallengeStore.MaximumDiscoverablePerSource; index++)
            await setup.Security.BeginPasskeySignInAsync(null, "host-source-one");
        var full = await Assert.ThrowsAsync<SpoSecurityException>(() => independent.BeginPasskeySignInAsync(null, "host-source-one"));
        Assert.Equal(SpoSecurityException.PasskeyChallengesFull, full.Code);
        await independent.BeginPasskeySignInAsync(null, "host-source-two");
        clock.Advance(TimeSpan.FromMinutes(5));
        await independent.BeginPasskeySignInAsync(null, "host-source-one");
        using var read = setup.Open();
        Assert.Single(read.Query<SpoSecurityChallenge>().ToList());
    }

    [ConformanceFact]
    public async Task DiscoverableChallengeLimitIsTenantLocalAndExpiredRowsReleaseCapacity()
    {
        var clock = new Clock();
        using var setup = Create(clock, tenant: true);
        var tenant = Guid.CreateVersion7();
        await using (var seed = setup.Open(tenant))
        {
            for (var index = 0; index < ChallengeStore.MaximumDiscoverable; index++)
            {
                var challenge = seed.CreateObject<SpoSecurityChallenge>();
                challenge.Purpose = ChallengePurpose.PasskeyDiscoverable;
                challenge.TokenHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                challenge.ExpiresUtc = clock.Stored.AddMinutes(5);
            }
            await seed.CommitChangesAsync();
        }
        var error = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.BeginPasskeySignInAsync(tenant, "host-source-test"));
        Assert.Equal(SpoSecurityException.PasskeyChallengesFull, error.Code);
        await setup.Security.BeginPasskeySignInAsync(Guid.CreateVersion7(), "host-source-test");
        clock.Advance(TimeSpan.FromMinutes(5));
        await setup.Security.BeginPasskeySignInAsync(tenant, "host-source-test");
        using var read = setup.Open(tenant);
        Assert.Single(read.Query<SpoSecurityChallenge>().ToList());
    }

    [ConformanceFact]
    public async Task ARegistrationThatCompletesTheSignInClearsTheFailedAttemptsInTheSameUnit()
    {
        using var setup = Create(new Clock());
        using var authenticator = new SoftwareAuthenticator();
        var id = await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        await using (var write = setup.Open())
        {
            write.Query<SpoUserState>().Single(row => row.UserId == id).FailedAttempts = 3;
            await write.CommitChangesAsync();
        }

        var result = await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, authenticator.Register(request, Origin));

        Assert.True(result.Registered);
        Assert.Equal(SpoSignInStatus.Succeeded, result.SignIn.Status);
        await using var read = setup.Open();
        Assert.Equal(0, read.Query<SpoUserState>().Single(row => row.UserId == id).FailedAttempts);
    }

    [ConformanceFact]
    public async Task ARegistrationReportsTheStoredCredentialAndTheGrantedSession()
    {
        using var setup = Create(new Clock());
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));

        var result = await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, authenticator.Register(request, Origin));

        Assert.True(result.Registered);
        Assert.Equal(SpoSignInStatus.Succeeded, result.SignIn.Status);
        Assert.NotNull(result.SignIn.Context);
        await using var read = setup.Open();
        Assert.Single(read.Query<SpoPasskey>().ToList());
    }

    [ConformanceFact]
    public async Task ARegistrationStaysRegisteredWhenTheSessionIsRefusedAfterTheCommit()
    {
        var opened = 0;
        var deactivateAt = 0;
        Setup? created = null;
        using var setup = Create(new Clock(), onSystemSpace: _ =>
        {
            // The context check opens the next system ObjectSpace after the registration's own: the account goes away in between.
            if (++opened != deactivateAt)
                return;
            using var write = created!.Open();
            write.Query<SpoUser>().Single().IsActive = false;
            write.CommitChangesAsync().GetAwaiter().GetResult();
        });
        created = setup;
        using var authenticator = new SoftwareAuthenticator();
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));
        var response = authenticator.Register(request, Origin);
        deactivateAt = opened + 2;

        var result = await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, response);

        Assert.True(result.Registered);
        Assert.Equal(SpoSignInStatus.Failed, result.SignIn.Status);
        Assert.Equal(SpoSignInFailureReason.SessionRefused, result.SignIn.FailureReason);
        Assert.Null(result.SignIn.Context);
        await using var read = setup.Open();
        Assert.Single(read.Query<SpoPasskey>().ToList());
    }

    [ConformanceFact]
    public async Task ARegistrationThatCouldNotBeCommittedReportsNothingStored()
    {
        using var setup = Create(new Clock());
        await AddUser(setup);
        var signIn = await setup.Security.SignInWithPasswordAsync(null, UserName, Password);
        var request = await setup.Security.BeginPasskeyRegistrationAsync(Assert.IsType<SpoSecurityContext>(signIn.Context));

        var result = await setup.Security.CompletePasskeyRegistrationAsync(null, request.Pending, "{}");

        Assert.False(result.Registered);
        Assert.Equal(SpoSignInStatus.Failed, result.SignIn.Status);
        await using var read = setup.Open();
        Assert.Empty(read.Query<SpoPasskey>().ToList());
    }

    [ConformanceFact]
    public async Task AnOverlongSourceKeyIsRefusedWithTheLocalizedMessage()
    {
        using var setup = Create(new Clock());

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => setup.Security.BeginPasskeySignInAsync(null, new string('s', 257)));

        Assert.Equal("sourceKey", refused.ParamName);
        Assert.StartsWith(Frelis.SPO.Security.Resources.SecurityMessages.PasskeySourceKeyTooLong, refused.Message, StringComparison.Ordinal);
    }
}
