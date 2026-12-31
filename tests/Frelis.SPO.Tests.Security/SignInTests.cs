using System.Reflection;
using System.Runtime.ExceptionServices;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Metadata;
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
        // Finer than a microsecond, as the system clock is: a database that keeps microseconds refuses such a value.
        private DateTimeOffset now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

        /// <summary>The time as the sign-in rows keep it, in whole microseconds.</summary>
        internal DateTime Stored => new(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

        public override DateTimeOffset GetUtcNow() => now;

        internal void Advance(TimeSpan interval) => now = now.Add(interval);
    }

    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users, SecurityRealm Realm) : IDisposable
    {
        internal ISpoObjectSpace Open(Guid? tenant = null) =>
            Factory.CreateSystemObjectSpace("test credential and audit inspection", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);

        public void Dispose() => Factory.Dispose();
    }

    private Setup Create(Clock clock, bool audit = false, ISpoTrace? trace = null, bool tenant = false, int passes = 3, bool roles = false, int memoryKiB = 65_536,
        SpoAuditLevel auditLevel = SpoAuditLevel.Security, ISpoSecurityChangeSink? changeSink = null)
    {
        var builder = new SpoModelBuilder().UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, options =>
            {
                options.PasswordHashing(memoryKiB: memoryKiB, passes: passes, maxConcurrentPasswordHashes: 2);
                if (roles)
                    options.Roles(r => r.Add("Test.Clerk"));
            });
        if (audit)
            builder.UseAudit(auditLevel, options => options.NoSeals());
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
                if (changeSink is not null)
                    options.UseSecurityChangeSink(changeSink);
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
        var entries = await inspect.Audit.Query().ToListAsync();
        Assert.DoesNotContain(entries, item => item.Kind == SpoAuditKind.PasswordChanged);
        Assert.Single(entries, item => item.Kind == SpoAuditKind.SignIn);
        Assert.NotNull(await original.Security.CreateContextAsync(null, member.Id, member.Stamp));
        Assert.NotNull(context);
    }

    private sealed class ThrowingSink : ISpoSecurityChangeSink
    {
        public bool Armed { get; set; }

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types)
        {
            if (Armed)
                throw new InvalidOperationException("the host's cache is down");
        }
    }

    // CR-23: the credential change is durable, so the caller gets the committed result; the failing sink is traced, with its exception type only.
    [ConformanceFact]
    public async Task AFailingSecurityChangeSinkAfterAPasswordChangeGivesTheCommittedResultAndATrace()
    {
        var clock = new Clock();
        var trace = new RecordingTrace();
        var sink = new ThrowingSink();
        using var setup = Create(clock, trace: trace, changeSink: sink);
        var member = await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        trace.Clear();
        sink.Armed = true;

        var result = await setup.Security.CompletePasswordChangeAsync(null, handle, NewPassword);

        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        var failed = Assert.Single(trace.Entries, entry => entry.Id == SpoTraceEvent.SecurityChangeSinkFailed);
        Assert.Contains(nameof(InvalidOperationException), failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cache is down", failed.Message, StringComparison.Ordinal);
        sink.Armed = false;
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "member", NewPassword)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        await using var inspect = setup.Open();
        Assert.NotEqual(member.Stamp, (await inspect.GetObjectByKeyAsync<SpoUser>(member.Id))!.SecurityStamp);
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
        Assert.Equal(SpoSignInStatus.Failed, (await signIn.PasswordAsync(null, "locked", InitialPassword, default)).Status);
        var lockedDerivations = derivations;
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, (await signIn.PasswordAsync(null, "change-required", InitialPassword, default)).Status);
        Assert.Equal(1, lockedDerivations);
        Assert.Equal(1, derivations - lockedDerivations);
    }

    [ConformanceFact]
    public async Task AFailedAttemptCommittedDuringTheRehashDoesNotFailTheValidSignIn()
    {
        var clock = new Clock();
        using var original = Create(clock);
        await FormUserAsync(original);
        using var upgraded = Create(clock, passes: 4);
        // A first failure gives the user a state row, the one the preflight would otherwise track.
        Assert.Equal(SpoSignInStatus.Failed, (await upgraded.Security.SignInWithPasswordAsync(null, "member", "wrong password 1")).Status);

        var derivations = 0;
        var raced = false;
        using var verifier = new PasswordHasher(upgraded.Realm.PasswordHashSettings, derive: (password, salt, memory, passes, tag) =>
        {
            // The first derivation verifies the password; the second is the upgraded hash, made before the write transaction opens.
            if (Interlocked.Increment(ref derivations) == 2 && !raced)
            {
                raced = true;
                Task.Run(async () => Assert.Equal(SpoSignInStatus.Failed,
                    (await upgraded.Security.SignInWithPasswordAsync(null, "member", "wrong password 2")).Status)).GetAwaiter().GetResult();
            }
            var generator = new Argon2BytesGenerator();
            generator.Init(new Argon2Parameters(memory, passes, 1, salt));
            generator.GenerateBytes(password, tag);
        });
        var signIn = new SignInService((SecurityService)upgraded.Security, upgraded.Realm, upgraded.Factory, clock, verifier);

        var result = await signIn.PasswordAsync(null, "member", InitialPassword, default);

        Assert.True(raced);
        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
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
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        await using var inspect = setup.Open();
        var failures = (await inspect.Audit.Query().ToListAsync()).Where(item => item.Kind == SpoAuditKind.SignInFailed).ToArray();
        Assert.Equal(3, failures.Length);
        Assert.Single(failures, item => item.Reason == "SignInFailed: account locked");
        Assert.All(failures, item => Assert.DoesNotContain(handle.Token, item.Reason ?? "", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task ALockedAccountAnswersARightPasswordLikeAWrongOneAndAttemptsDoNotExtendTheLock()
    {
        var clock = new Clock();
        using var setup = Create(clock, audit: true);
        var member = await FormUserAsync(setup);

        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "MEMBER", "bad")).Status);

        var deadline = clock.Stored.AddMinutes(15);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        Assert.Throws<SpoSecurityException>(() => setup.Security.CreateContext(new SpoExternalIdentity { UserId = "member" }));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", "bad")).Status);

        await using (var read = setup.Open())
        {
            var state = read.Query<SpoUserState>().Single();
            Assert.Equal(deadline, state.LockedUntilUtc);
            Assert.Equal(5, state.FailedAttempts);
            var events = await read.Audit.Query().ToListAsync();
            Assert.Single(events, item => item.Kind == SpoAuditKind.LockedOut);
            // The right and the wrong password on the locked account leave the same entry.
            Assert.Equal(2, events.Count(item => item.Reason == "SignInFailed: account locked"));
        }

        clock.Advance(TimeSpan.FromMinutes(5));
        var succeeded = await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword);
        Assert.Equal(SpoSignInStatus.Succeeded, succeeded.Status);
        Assert.NotNull(succeeded.Context);
        await using var later = setup.Open();
        var stored = later.Query<SpoUserState>().Single();
        Assert.Null(stored.LockedUntilUtc);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(clock.Stored, stored.LastSignInUtc);
    }

    [ConformanceFact]
    public async Task SimultaneousFailedSignInsCountBothAttemptsAndLockTheAccountOnce()
    {
        var clock = new Clock();
        using var first = Create(clock, audit: true);
        using var second = Create(clock, audit: true);
        await FormUserAsync(first);
        const string wrongPassword = "wrong test password";
        for (var attempt = 0; attempt < 3; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await first.Security.SignInWithPasswordAsync(null, "member", wrongPassword)).Status);
        // Activate both instances before exercising sign-in.
        await using (var ready = second.Open())
            Assert.Single(ready.Query<SpoUser>().ToList());

        // Both requests reach password verification before either records its failure.
        using var rendezvous = new Barrier(2);
        using var firstVerifier = Verifier(first);
        using var secondVerifier = Verifier(second);
        var firstSignIn = new SignInService((SecurityService)first.Security, first.Realm, first.Factory, clock, firstVerifier);
        var secondSignIn = new SignInService((SecurityService)second.Security, second.Realm, second.Factory, clock, secondVerifier);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));

        var failures = await Task.WhenAll(
            Task.Run(() => firstSignIn.PasswordAsync(null, "member", wrongPassword, timeout.Token)),
            Task.Run(() => secondSignIn.PasswordAsync(null, "member", wrongPassword, timeout.Token)));
        Assert.All(failures, result => Assert.Equal(SpoSignInStatus.Failed, result.Status));

        await using var inspect = first.Open();
        var state = inspect.Query<SpoUserState>().Single();
        Assert.Equal(5, state.FailedAttempts);
        Assert.Equal(clock.Stored.AddMinutes(15), state.LockedUntilUtc);
        var events = await inspect.Audit.Query().ToListAsync();
        Assert.Single(events, entry => entry.Kind == SpoAuditKind.LockedOut);
        Assert.Equal(5, events.Count(entry => entry.Kind == SpoAuditKind.SignInFailed));

        PasswordHasher Verifier(Setup setup) => new(setup.Realm.PasswordHashSettings, derive: (password, salt, memory, passes, tag) =>
        {
            Assert.True(rendezvous.SignalAndWait(TimeSpan.FromSeconds(30)));
            var generator = new Argon2BytesGenerator();
            generator.Init(new Argon2Parameters(memory, passes, 1, salt));
            generator.GenerateBytes(password, tag);
        });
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
        const string subject = "verified owner's note; review -- %_";
        var trace = new RecordingTrace();
        var tenant = Guid.CreateVersion7();
        var unrelatedTenant = Guid.CreateVersion7();
        using var setup = Create(new Clock(), tenant: true, trace: trace);
        await using (var seed = setup.Open(tenant))
        {
            var user = await setup.Users.CreateUserAsync<SpoUser>(seed, "member");
            await setup.Users.AddExternalLoginAsync(seed, user, "directory", subject);
            await seed.CommitChangesAsync();
        }

        trace.Clear();
        Assert.Equal(SpoSignInStatus.Succeeded,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", subject)).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "Directory", subject)).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", "Verified" + subject["verified".Length..])).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(tenant, "directory", subject + " ")).Status);
        Assert.Equal(SpoSignInStatus.Failed,
            (await setup.Security.SignInWithExternalAsync(unrelatedTenant, "directory", subject)).Status);
        var lookups = trace.Entries
            .Where(entry => entry.Command?.Sql.Contains("spo_user_login", StringComparison.OrdinalIgnoreCase) == true)
            .Select(entry => entry.Command!)
            .ToArray();
        Assert.NotEmpty(lookups);
        Assert.All(lookups, command =>
        {
            Assert.NotEmpty(command.Parameters);
            Assert.DoesNotContain(subject, command.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain(command.Parameters, parameter =>
                parameter.Value?.Contains(subject, StringComparison.Ordinal) == true);
        });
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

        // Both instances hold the unused challenge before either may go on to consume it: each stops when it derives the new hash,
        // which happens after the challenge was found and before the unit that consumes it starts.
        using var rendezvous = new Barrier(2);
        var armed = true;
        foreach (var instance in new[] { publisher, consumer })
        {
            var settings = instance.Realm.PasswordHashSettings;
            instance.Realm.Passwords = new PasswordHasher(settings, derive: (password, salt, memory, passes, tag) =>
            {
                if (Volatile.Read(ref armed))
                    Assert.True(rendezvous.SignalAndWait(TimeSpan.FromSeconds(30)));
                var generator = new Argon2BytesGenerator();
                generator.Init(new Argon2Parameters(memory, passes, 1, salt));
                generator.GenerateBytes(password, tag);
            });
        }
        var attempts = await Task.WhenAll(Task.Run(() => publisher.Security.CompletePasswordChangeAsync(null, handle, NewPassword)),
            Task.Run(() => consumer.Security.CompletePasswordChangeAsync(null, new SpoPendingHandle(handle.Token), NewPassword)));
        Volatile.Write(ref armed, false);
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

    // The audit tables are gone, so every audit write fails; nothing else about the database changes.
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

    /// <summary>Wraps a factory so a test can reach each system ObjectSpace a service creates, for example to add a Committing handler.</summary>
    public class FactoryProbe : DispatchProxy
    {
        internal ISpoObjectSpaceFactory Inner { get; set; } = null!;

        internal Action<ISpoObjectSpace>? OnSystemSpace { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            try
            {
                var result = targetMethod!.Invoke(Inner, args);
                if (targetMethod.Name == nameof(ISpoObjectSpaceFactory.CreateSystemObjectSpace) && result is ISpoObjectSpace space)
                    OnSystemSpace?.Invoke(space);
                return result;
            }
            catch (TargetInvocationException failure)
            {
                ExceptionDispatchInfo.Capture(failure.InnerException!).Throw();
                throw;
            }
        }
    }

    private static ISpoObjectSpaceFactory Probe(ISpoObjectSpaceFactory inner, Action<ISpoObjectSpace> onSystemSpace)
    {
        var probe = DispatchProxy.Create<ISpoObjectSpaceFactory, FactoryProbe>();
        var typed = (FactoryProbe)(object)probe;
        typed.Inner = inner;
        typed.OnSystemSpace = onSystemSpace;
        return probe;
    }

    private sealed class SkewClock(Clock inner) : TimeProvider
    {
        private int calls;

        /// <summary>The call, counted from one, from which time runs ten minutes ahead; zero for never.</summary>
        internal int JumpAt { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            var number = Interlocked.Increment(ref calls);
            return inner.GetUtcNow().AddMinutes(JumpAt != 0 && number >= JumpAt ? 10 : 0);
        }
    }

    [ConformanceFact]
    public async Task ATypedEventThatCannotBeWrittenRollsItsChangeBack()
    {
        using var setup = Create(new Clock(), audit: true);
        var member = await FormUserAsync(setup);
        DropAuditTables();
        await using (var manage = setup.Open())
        {
            var user = Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id));
            await setup.Users.LockAsync(manage, user);
            await Assert.ThrowsAnyAsync<Exception>(() => manage.CommitChangesAsync());
        }
        await using var check = setup.Open();
        Assert.NotEqual(true, Assert.IsType<SpoUser>(await check.GetObjectByKeyAsync<SpoUser>(member.Id)).IsLocked);
    }

    [ConformanceFact]
    public async Task ASecuritySeedEventThatCannotBeWrittenLeavesTheRolesUnseeded()
    {
        using var setup = Create(new Clock(), audit: true, roles: true);
        await using (var prepare = setup.Open())
            await prepare.GetObjectByKeyAsync<SpoUser>(Guid.Empty);
        DropAuditTables();
        await Assert.ThrowsAnyAsync<Exception>(() => setup.Security.SeedRolesAsync(null));
        await using var check = setup.Open();
        Assert.Empty(check.Query<SpoRole>().ToList());
    }

    [ConformanceFact]
    public async Task AFailedSignInEventKeepsTheCommittedSucceededAndLockedResults()
    {
        var clock = new Clock();
        using var setup = Create(clock, audit: true);
        await FormUserAsync(setup);
        var other = await FormUserAsync(setup, name: "other");
        await using (var manage = setup.Open())
        {
            await setup.Users.LockAsync(manage, Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(other.Id)));
            await manage.CommitChangesAsync();
        }
        DropAuditTables();

        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "other", InitialPassword)).Status);
        for (var attempt = 0; attempt < SignInService.MaximumFailedAttempts; attempt++)
            Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", "wrong password 999")).Status);
    }

    [ConformanceFact]
    public async Task ARehashKeepsTheLargerMemoryCostOfTheStoredHash()
    {
        var clock = new Clock();
        // The stored hash has more memory than the model asks for now, and fewer passes.
        using var original = Create(clock, memoryKiB: 98_304);
        var member = await FormUserAsync(original);

        using var upgraded = Create(clock, passes: 4);
        Assert.Equal(SpoSignInStatus.Succeeded, (await upgraded.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        await using var inspect = upgraded.Open();
        Assert.Contains("m=98304,t=4,", inspect.GetObjectByKey<SpoUser>(member.Id)!.PasswordHash!, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ARefusedContextAfterAPasswordChangeDoesNotAdvanceTheLastSignIn()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var member = await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        var deactivated = false;
        var factory = Probe(setup.Factory, space => space.Committed += (_, _) =>
        {
            if (deactivated)
                return;
            deactivated = true;
            using var other = setup.Open();
            setup.Users.DeactivateAsync(other, other.GetObjectByKey<SpoUser>(member.Id)!).GetAwaiter().GetResult();
            other.CommitChanges();
        });
        var signIn = new SignInService((SecurityService)setup.Security, setup.Realm, factory, clock);

        var result = await signIn.CompletePasswordAsync(null, handle, NewPassword, default);

        Assert.Equal(SpoSignInStatus.Failed, result.Status);
        await using var inspect = setup.Open();
        var state = inspect.Query<SpoUserState>().Where(item => item.UserId == member.Id).ToList();
        Assert.All(state, item => Assert.Null(item.LastSignInUtc));
    }

    [ConformanceFact]
    public async Task APasswordChangeIsRefusedWhenTheContinuationExpiresDuringTheUnit()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        // Calls of the service's own clock: 1 finds the continuation, 2 starts the unit, 3 is the moment the challenge changes.
        var skewed = new SkewClock(clock) { JumpAt = 3 };
        var signIn = new SignInService((SecurityService)setup.Security, setup.Realm, setup.Factory, skewed);

        Assert.Equal(SpoSignInStatus.Failed, (await signIn.CompletePasswordAsync(null, handle, NewPassword, default)).Status);

        await using var inspect = setup.Open();
        Assert.Null(inspect.Query<SpoSecurityChallenge>().Single().UsedUtc);
    }

    private sealed class FactorDecisionTrace(Clock clock) : ISpoTrace
    {
        public bool IsActive { get; set; }
        internal bool Advanced { get; private set; }

        public void CommandStart(SpoTraceCommand command)
        {
            if (Advanced || command.Entity != typeof(SpoSecuritySettings).FullName
                || !command.Sql.Contains(nameof(SpoSecuritySettings.MfaRequirement), StringComparison.Ordinal))
                return;
            clock.Advance(ChallengeStore.Lifetime);
            Advanced = true;
        }

        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
        public void Message(SpoTraceEvent id, string message) { }
    }

    [ConformanceFact]
    public async Task APasswordChangeIsRefusedWhenTheContinuationExpiresDuringTheSecondFactorDecision()
    {
        var clock = new Clock();
        var trace = new FactorDecisionTrace(clock);
        using var setup = Create(clock, trace: trace);
        await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);
        trace.IsActive = true;

        var result = await setup.Security.CompletePasswordChangeAsync(null, handle, NewPassword);

        Assert.True(trace.Advanced);
        Assert.Equal(SpoSignInStatus.Failed, result.Status);
        await using var inspect = setup.Open();
        Assert.Null(inspect.Query<SpoSecurityChallenge>().Single().UsedUtc);
    }

    [ConformanceFact]
    public async Task ATemporaryPasswordLockEndsNoSessionSoOnlyAnAdministratorLockNeedsTheOutcomeLookup()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var member = await FormUserAsync(setup);
        var key = member.Id.ToString("D");
        Assert.False(await setup.Realm.CanReadLockedOutcomeAsync(key, null, default));
        for (var attempt = 0; attempt < SignInService.MaximumFailedAttempts; attempt++)
            await setup.Security.SignInWithPasswordAsync(null, "member", "wrong password 999");

        Assert.False(await setup.Realm.CanReadLockedOutcomeAsync(key, null, default));
        Assert.NotNull(await setup.Security.CreateContextAsync(null, member.Id, member.Stamp));
        await using (var manage = setup.Open())
        {
            await setup.Users.LockAsync(manage, manage.GetObjectByKey<SpoUser>(member.Id)!);
            await manage.CommitChangesAsync();
        }
        Assert.True(await setup.Realm.CanReadLockedOutcomeAsync(key, null, default));
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Security.CreateContextAsync(null, member.Id, member.Stamp));
    }

    [ConformanceFact]
    public async Task AnExternalSignInPassesATemporaryPasswordLockAndLeavesItInPlace()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var member = await FormUserAsync(setup);
        await using (var manage = setup.Open())
        {
            await setup.Users.AddExternalLoginAsync(manage, manage.GetObjectByKey<SpoUser>(member.Id)!, "test", "subject");
            await manage.CommitChangesAsync();
        }
        for (var attempt = 0; attempt < SignInService.MaximumFailedAttempts; attempt++)
            await setup.Security.SignInWithPasswordAsync(null, "member", "wrong password 999");

        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithExternalAsync(null, "test", "subject")).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        await using (var manage = setup.Open())
        {
            Assert.Equal(SignInService.MaximumFailedAttempts, manage.Query<SpoUserState>().Single().FailedAttempts);
            await setup.Users.LockAsync(manage, manage.GetObjectByKey<SpoUser>(member.Id)!);
            await manage.CommitChangesAsync();
        }
        Assert.Equal(SpoSignInStatus.LockedOut, (await setup.Security.SignInWithExternalAsync(null, "test", "subject")).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
    }

    [ConformanceFact]
    public async Task ARequiredPasswordChangeRefusesTheSamePassword()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        await FormUserAsync(setup, mustChange: true);
        var handle = Assert.IsType<SpoPendingHandle>((await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Pending);

        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.CompletePasswordChangeAsync(null, handle, InitialPassword)).Status);
        // The refusal spent one attempt and changed nothing: the same handle still takes a new password.
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.CompletePasswordChangeAsync(null, handle, NewPassword)).Status);
    }

    [ConformanceFact]
    public async Task DeletingAUserRemovesItsSignInStateAndChallenges()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var member = await FormUserAsync(setup, mustChange: true);
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        Assert.Equal(SpoSignInStatus.Failed, (await setup.Security.SignInWithPasswordAsync(null, "member", "wrong password 999")).Status);
        await using (var check = setup.Open())
        {
            Assert.Single(check.Query<SpoUserState>().ToList());
            Assert.Single(check.Query<SpoSecurityChallenge>().ToList());
        }

        await using (var manage = setup.Open())
        {
            manage.Delete(manage.GetObjectByKey<SpoUser>(member.Id)!);
            await manage.CommitChangesAsync();
        }

        await using var inspect = setup.Open();
        Assert.Empty(inspect.Query<SpoUser>().ToList());
        Assert.Empty(inspect.Query<SpoUserState>().ToList());
        Assert.Empty(inspect.Query<SpoSecurityChallenge>().ToList());
    }

    [ConformanceFact]
    public async Task ACommittingHandlerThatKeepsSecurityRowsBackFailsTheSignIn()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        await FormUserAsync(setup);
        var factory = Probe(setup.Factory, space => space.Committing += (_, args) =>
        {
            foreach (var row in args.Pending.OfType<SpoUserState>().ToArray())
                args.Exclude(row);
        });
        var signIn = new SignInService((SecurityService)setup.Security, setup.Realm, factory, clock);

        var failure = await Assert.ThrowsAsync<SpoSecurityException>(() => signIn.PasswordAsync(null, "member", InitialPassword, default));

        Assert.Equal(SpoSecurityException.ServiceMisuse, failure.Code);
        await using var inspect = setup.Open();
        Assert.Empty(inspect.Query<SpoUserState>().ToList());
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
    public async Task ATypedSecurityEventSharesTheTransactionIdOfItsChangeEntries()
    {
        using var setup = Create(new Clock(), audit: true, auditLevel: SpoAuditLevel.Changes);
        var member = await FormUserAsync(setup);
        await using (var manage = setup.Open())
        {
            await setup.Users.LockAsync(manage, Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id)));
            await manage.CommitChangesAsync();
        }

        await using var read = setup.Open();
        var entries = await read.Audit.Query().ToListAsync();
        var locked = Assert.Single(entries, entry => entry.Kind == SpoAuditKind.UserLocked);
        Assert.Contains(entries, entry => entry.Kind == SpoAuditKind.Update && entry.EntityName?.EndsWith(nameof(SpoUser), StringComparison.Ordinal) == true
            && entry.TransactionId == locked.TransactionId);
    }

    [ConformanceFact]
    public void TheSecondFactorStageComesBeforePasswordReplacementAndEnrollment()
    {
        Assert.Equal(SpoSignInStatus.SecondFactorRequired, SignInService.NextStage(true, true, true));
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, SignInService.NextStage(false, true, true));
        Assert.Equal(SpoSignInStatus.EnrollmentRequired, SignInService.NextStage(false, false, true));
        Assert.Equal(SpoSignInStatus.Succeeded, SignInService.NextStage(false, false, false));
    }

    [ConformanceFact]
    public async Task ASignInNeverMovesTheLastSignInTimeBackwards()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        await FormUserAsync(setup);
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);
        var newer = clock.Stored.AddDays(1);
        await using (var write = setup.Open())
        {
            write.Query<SpoUserState>().Single().LastSignInUtc = newer;
            await write.CommitChangesAsync();
        }

        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "member", InitialPassword)).Status);

        await using var read = setup.Open();
        Assert.Equal(newer, read.Query<SpoUserState>().Single().LastSignInUtc);
    }

    [ConformanceFact]
    public async Task ACancellationAfterTheCommitDoesNotTurnTheSignInIntoAnException()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        await FormUserAsync(setup);
        using var cancellation = new CancellationTokenSource();
        var factory = Probe(setup.Factory, space => space.Committed += (_, _) => cancellation.Cancel());
        var signIn = new SignInService((SecurityService)setup.Security, setup.Realm, factory, clock);

        var result = await signIn.PasswordAsync(null, "member", InitialPassword, cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        Assert.NotNull(result.Context);
    }

    [ConformanceFact]
    public async Task AFailingAfterCommitHandlerDoesNotTurnACommittedFailureCountIntoAnException()
    {
        var clock = new Clock();
        using var setup = Create(clock);
        var member = await FormUserAsync(setup);
        var factory = Probe(setup.Factory, space => space.Committed += (_, _) => throw new InvalidOperationException("handler of the host"));
        var signIn = new SignInService((SecurityService)setup.Security, setup.Realm, factory, clock);

        var result = await signIn.PasswordAsync(null, "member", InitialPassword, default);

        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        await using var read = setup.Open();
        Assert.Equal(clock.Stored, read.Query<SpoUserState>().Single(row => row.UserId == member.Id).LastSignInUtc);
    }

    [ConformanceFact]
    public async Task TheUserLockedEventTakesTheExplicitAuditCorrelationId()
    {
        using var setup = Create(new Clock(), audit: true);
        var member = await FormUserAsync(setup);
        await using (var manage = setup.Open())
        {
            manage.AuditCorrelationId = "batch-7";
            await setup.Users.LockAsync(manage, Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id)));
            await manage.CommitChangesAsync();
        }

        await using var read = setup.Open();
        var locked = Assert.Single(await read.Audit.Query().ToListAsync(), entry => entry.Kind == SpoAuditKind.UserLocked);
        Assert.Equal("batch-7", locked.CorrelationId);
    }

    [ConformanceFact]
    public async Task ChangingTheLockFromNothingToFalseIsNotAnUnlock()
    {
        using var setup = Create(new Clock(), audit: true);
        var member = await FormUserAsync(setup);
        await using (var manage = setup.Open())
        {
            Assert.IsType<SpoUser>(await manage.GetObjectByKeyAsync<SpoUser>(member.Id)).IsLocked = false;
            await manage.CommitChangesAsync();
        }

        await using var read = setup.Open();
        Assert.DoesNotContain(await read.Audit.Query().ToListAsync(), entry => entry.Kind is SpoAuditKind.UserUnlocked or SpoAuditKind.UserLocked);
    }
}
