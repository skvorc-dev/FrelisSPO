using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>Exercises the public user administration service through real transactional ObjectSpaces.</summary>
public abstract class UserServiceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string FirstPassword = "sample-domain-password-42";
    private const string NextPassword = "a different test password-27";

    private readonly record struct UserIdentity(Guid Id, Guid Stamp);
    private sealed record Setup(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users) : IDisposable
    {
        public void Dispose() => Factory.Dispose();
        internal ISpoObjectSpace OpenSystem(Guid? tenant = null) =>
            Factory.CreateSystemObjectSpace("test onboarding", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);
        internal ISpoObjectSpace Open(SpoSecurityContext context) => Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        internal Task<SpoSecurityContext> Context(UserIdentity user, Guid? tenant = null, Guid? company = null) =>
            Security.CreateContextAsync(tenant, user.Id, user.Stamp, company);
    }

    private Setup Create(SpoPasswordLogin mode = SpoPasswordLogin.Enabled, bool tenant = false, bool company = false, RecordingTrace? trace = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options
            .PasswordLogin(mode).PasswordHashing(maxConcurrentPasswordHashes: 1)
            .Roles(roles =>
            {
                roles.Add("Test.Admin").Administrative();
                roles.Add("Test.Manager").AllowOperation("security.manage");
                roles.Add("Test.Reader").Allow<SpoUser>(SpoOperations.Read).Allow<SpoRole>(SpoOperations.Read);
            }));
        if (tenant)
            builder.UseTenantMode();
        if (company)
            builder.UseCompanyMode();
        if (trace is not null)
            builder.UseTrace(trace);
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                if (trace is not null)
                    options.LogParameterValues();
            }));
        return new(factory, SpoSecurity.Create(definition, factory), SpoSecurity.CreateUserService(definition));
    }

    private static UserIdentity Identity(SpoUser user) => new(user.Id, user.SecurityStamp);

    private static async Task<UserIdentity> CreateActor(Setup setup, string shortName, string roleName)
    {
        await setup.Security.SeedRolesAsync(null);
        await using var space = setup.OpenSystem();
        var actor = await setup.Users.CreateUserAsync<SpoUser>(space, shortName);
        await setup.Users.AddExternalLoginAsync(space, actor, "test", shortName);
        await setup.Users.AssignRoleAsync(space, actor, roleName, Guid.Empty);
        await space.CommitChangesAsync();
        return Identity(actor);
    }

    [ConformanceFact]
    public async Task AdminCanSetAndChangePasswordAndTheOldContextExpires()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "admin", "Test.Admin");
        UserIdentity target;
        using (var onboarding = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(onboarding, "test user", FirstPassword, mustChangePassword: true);
            onboarding.CommitChanges();
            Assert.True(user.MustChangePassword);
            target = Identity(user);
        }
        var previous = await setup.Context(target);
        var adminContext = await setup.Context(admin);
        await using (var enabled = setup.Open(adminContext))
        {
            var loaded = Assert.IsType<SpoUser>(await enabled.GetObjectByKeyAsync<SpoUser>(target.Id));
            Assert.Throws<SpoFieldNotGrantedException>(() => _ = loaded.PasswordHash);
            await setup.Users.SetPasswordAsync(enabled, loaded, NextPassword, mustChangePassword: true);
            await enabled.CommitChangesAsync();
        }
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Context(target));
        using (var expired = setup.Open(previous))
            await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => expired.GetObjectByKeyAsync<SpoUser>(target.Id));

        await using (var enabled = setup.Open(adminContext))
        {
            var loaded = Assert.IsType<SpoUser>(await enabled.GetObjectByKeyAsync<SpoUser>(target.Id));
            var error = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.ChangePasswordAsync(enabled, loaded, FirstPassword, NextPassword));
            Assert.Equal(SpoSecurityException.PasswordChangeRefused, error.Code);
            Assert.DoesNotContain(FirstPassword, error.ToString(), StringComparison.Ordinal);
            Assert.False(enabled.IsModified);

            await setup.Users.ChangePasswordAsync(enabled, loaded, NextPassword, FirstPassword);
            await enabled.CommitChangesAsync();
        }
        using var read = setup.OpenSystem();
        var updated = Assert.IsType<SpoUser>(read.GetObjectByKey<SpoUser>(target.Id));
        Assert.False(updated.MustChangePassword);
        Assert.NotEqual(target.Stamp, updated.SecurityStamp);
        Assert.True(updated.IsActive);
    }

    [ConformanceFact]
    public async Task DelegatedManagerCanLinkAndRemoveAnOrdinaryUsersExternalLogin()
    {
        using var setup = Create(SpoPasswordLogin.Disabled);
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        UserIdentity target;
        using (var seed = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(seed, "member");
            setup.Users.AddExternalLogin(seed, user, "test", "member primary");
            seed.CommitChanges();
            target = Identity(user);
        }

        var managerContext = await setup.Context(manager);
        using (var space = setup.Open(managerContext))
        {
            var user = Assert.IsType<SpoUser>(space.GetObjectByKey<SpoUser>(target.Id));
            setup.Users.AddExternalLogin(space, user, "test", "member replacement");
            space.CommitChanges();
        }
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Context(target));

        await using (var space = setup.Open(managerContext))
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(target.Id));
            await setup.Users.RemoveLoginAsync(space, user, "test", "member primary");
            await space.CommitChangesAsync();
        }

        using var read = setup.OpenSystem();
        Assert.Equal("member replacement", read.Query<SpoUserLogin>().Single(login => login.UserId == target.Id).SubjectId);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoginManagementDoesNotMaterializeAnUnrelatedLogin(bool remove)
    {
        using var setup = Create(SpoPasswordLogin.Disabled);
        var unrelated = await CreateActor(setup, "unrelated", "Test.Admin");
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        UserIdentity target;
        using (var seed = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(seed, "managed member");
            setup.Users.AddExternalLogin(seed, user, "test", "managed primary");
            seed.CommitChanges();
            target = Identity(user);
        }

        await using var space = setup.Open(await setup.Context(manager));
        var managed = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(target.Id));
        var unrelatedLoads = new List<Guid>();
        space.ObjectLoaded += (_, args) =>
        {
            if (args.Object is SpoUserLogin login && login.UserId == unrelated.Id)
                unrelatedLoads.Add(login.Id);
        };
        if (remove)
        {
            await setup.Users.RemoveLoginAsync(space, managed, "test", "unrelated");
            await setup.Users.RemoveLoginAsync(space, managed, "test", "absent");
            Assert.False(space.IsModified);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<SpoSecurityException>(
                () => setup.Users.AddExternalLoginAsync(space, managed, "test", "unrelated"));
            Assert.Equal(SpoSecurityException.ExternalLoginInvalid, failure.Code);
            Assert.False(space.IsModified);
        }
        Assert.Empty(unrelatedLoads);
    }

    [ConformanceFact]
    public async Task PasswordPolicyReadDoesNotMaterializeSettingsInTheCallerSpace()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "policy-admin", "Test.Admin");
        using (var seed = setup.OpenSystem())
        {
            seed.CreateObject<SpoSecuritySettings>().Tenant = Guid.Empty;
            seed.CommitChanges();
        }
        await using var space = setup.Open(await setup.Context(admin));
        var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(admin.Id));
        var settingsLoaded = 0;
        space.ObjectLoaded += (_, args) => { if (args.Object is SpoSecuritySettings) settingsLoaded++; };
        await setup.Users.SetPasswordAsync(space, user, FirstPassword);
        Assert.Equal(0, settingsLoaded);
    }

    [ConformanceFact]
    public async Task PasswordPolicyReadsTheCommittedConfiguration()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "policy-admin", "Test.Admin");
        using (var seed = setup.OpenSystem())
        {
            seed.CreateObject<SpoSecuritySettings>().Tenant = Guid.Empty;
            seed.CommitChanges();
        }
        using (var seed = setup.OpenSystem())
        {
            seed.Query<SpoSecuritySettings>().Single().PasswordMinimumLength = 40;
            seed.CommitChanges();
        }
        await using var space = setup.Open(await setup.Context(admin));
        var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(admin.Id));
        // The uncommitted, lower minimum must not count: the stored one of 40 characters does.
        space.Query<SpoSecuritySettings>().Single().PasswordMinimumLength = 1;
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.SetPasswordAsync(space, user, FirstPassword));
        await setup.Users.SetPasswordAsync(space, user, "a considerably longer replacement password for the committed minimum 7349");
        space.Rollback();
    }

    [ConformanceFact]
    public async Task DeniedRoleAssignmentDoesNotMaterializeTheTargetRole()
    {
        using var setup = Create();
        var reader = await CreateActor(setup, "reader", "Test.Reader");
        await using var space = setup.Open(await setup.Context(reader));
        var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(reader.Id));
        var roleLoads = 0;
        space.ObjectLoaded += (_, args) => { if (args.Object is SpoRole) roleLoads++; };
        Assert.Equal(SpoSecurityException.SecurityDataDenied,
            (await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.AssignRoleAsync(space, user, "Test.Reader", Guid.Empty))).Code);
        Assert.Equal(0, roleLoads);
    }

    [ConformanceFact]
    public async Task AReaderCannotStageAnyUserServiceOperation()
    {
        using var setup = Create();
        var reader = await CreateActor(setup, "reader", "Test.Reader");
        await using var space = setup.Open(await setup.Context(reader));
        var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(reader.Id));
        var calls = new Func<Task>[]
        {
            () => setup.Users.CreateUserAsync<SpoUser>(space, "new", FirstPassword),
            () => setup.Users.SetPasswordAsync(space, user, FirstPassword),
            () => setup.Users.ChangePasswordAsync(space, user, FirstPassword, NextPassword),
            () => setup.Users.AddExternalLoginAsync(space, user, "test", "another subject"),
            () => setup.Users.RemoveLoginAsync(space, user, "test", "reader"),
            () => setup.Users.LockAsync(space, user),
            () => setup.Users.UnlockAsync(space, user),
            () => setup.Users.DeactivateAsync(space, user),
            () => setup.Users.AssignRoleAsync(space, user, "Test.Reader", Guid.Empty),
            () => setup.Users.RemoveRoleAsync(space, user, "Test.Reader", Guid.Empty),
            () => setup.Users.AllowCompanyAsync(space, user, Guid.Empty),
        };
        foreach (var call in calls)
            Assert.Equal(SpoSecurityException.SecurityDataDenied, (await Assert.ThrowsAsync<SpoSecurityException>(call)).Code);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public async Task ADelegatedManagerCannotAssignAnAdministrativeRoleOrChangeItsHolder()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "administrator", "Test.Admin");
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        await using var space = setup.Open(await setup.Context(manager));
        var administrator = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(admin.Id));
        var ordinary = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(manager.Id));
        Assert.Equal(SpoSecurityException.AdministratorRequired,
            (await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.AssignRoleAsync(space, ordinary, "Test.Admin", Guid.Empty))).Code);
        Assert.Equal(SpoSecurityException.AdministratorRequired,
            Assert.Throws<SpoSecurityException>(() => setup.Users.Lock(space, administrator)).Code);
        Assert.Equal(SpoSecurityException.AdministratorRequired,
            (await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.RemoveLoginAsync(space, administrator, "test", "administrator"))).Code);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public async Task OnlyAnAdministratorGivesARoleThatCarriesSecurityManage()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "administrator", "Test.Admin");
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        var friend = await CreateActor(setup, "friend", "Test.Reader");
        Guid plainRole, managerRole, wrapperRole;
        using (var system = setup.OpenSystem())
        {
            var wrapper = system.CreateObject<SpoRole>();
            wrapper.Name = "Test.Wrapper";
            var edge = system.CreateObject<SpoRoleImplies>();
            edge.Role = wrapper;
            edge.ImpliedRole = system.Query<SpoRole>().Single(role => role.Name == "Test.Manager");
            var plain = system.CreateObject<SpoRole>();
            plain.Name = "Test.Plain";
            system.CommitChanges();
            wrapperRole = wrapper.Id;
            managerRole = edge.ImpliedRole.Id;
            plainRole = plain.Id;
        }

        await using (var space = setup.Open(await setup.Context(manager)))
        {
            var other = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(friend.Id));
            foreach (var name in new[] { "Test.Manager", "Test.Wrapper" })
                Assert.Equal(SpoSecurityException.AdministratorRequired,
                    (await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.AssignRoleAsync(space, other, name, Guid.Empty))).Code);
            // An ordinary role is the manager's to give, to itself too.
            await setup.Users.AssignRoleAsync(space, Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(manager.Id)), "Test.Reader", Guid.Empty);
            await space.CommitChangesAsync();
        }

        // The same rule for rows made without the service.
        foreach (var roleId in new[] { managerRole, wrapperRole })
        {
            await using var direct = setup.Open(await setup.Context(await Current(setup, manager.Id)));
            var link = direct.CreateObject<SpoUserRole>();
            link.User = Assert.IsType<SpoUser>(await direct.GetObjectByKeyAsync<SpoUser>(friend.Id));
            link.Role = Assert.IsType<SpoRole>(await direct.GetObjectByKeyAsync<SpoRole>(roleId));
            var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => direct.CommitChangesAsync());
            Assert.Contains(error.Rejections, item => item.Code == SpoSecurityException.AdministratorRequired);
        }
        await using (var direct = setup.Open(await setup.Context(await Current(setup, manager.Id))))
        {
            var edge = direct.CreateObject<SpoRoleImplies>();
            edge.Role = Assert.IsType<SpoRole>(await direct.GetObjectByKeyAsync<SpoRole>(plainRole));
            edge.ImpliedRole = Assert.IsType<SpoRole>(await direct.GetObjectByKeyAsync<SpoRole>(wrapperRole));
            var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => direct.CommitChangesAsync());
            Assert.Contains(error.Rejections, item => item.Code == SpoSecurityException.AdministratorRequired);
        }

        await using var administrators = setup.Open(await setup.Context(admin));
        await setup.Users.AssignRoleAsync(administrators, Assert.IsType<SpoUser>(await administrators.GetObjectByKeyAsync<SpoUser>(friend.Id)),
            "Test.Manager", Guid.Empty);
        await administrators.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task ADelegatedManagerCannotRemoveAnAdministratorsFactors()
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "administrator", "Test.Admin");
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        await using var space = setup.Open(await setup.Context(manager));
        var administrator = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(admin.Id));

        Assert.Equal(SpoSecurityException.AdministratorRequired,
            (await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.RemovePasskeysAsync(space, administrator))).Code);
        Assert.Equal(SpoSecurityException.AdministratorRequired,
            Assert.Throws<SpoSecurityException>(() => setup.Users.ResetSecondFactor(space, administrator)).Code);
        Assert.False(space.IsModified);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingFactorsAUserDoesNotHaveStillEndsTheSessions(bool passkeys)
    {
        using var setup = Create();
        var target = await CreateActor(setup, "target", "Test.Admin");
        await using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(target.Id));
            if (passkeys)
                await setup.Users.RemovePasskeysAsync(space, user);
            else
                await setup.Users.ResetSecondFactorAsync(space, user);
            await space.CommitChangesAsync();
        }

        Assert.NotEqual(target.Stamp, (await Current(setup, target.Id)).Stamp);
        await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Context(target));
    }

    [ConformanceFact]
    public async Task ADelegatedManagerEndsTheSessionsOfAUserWithoutFactors()
    {
        using var setup = Create();
        var target = await CreateActor(setup, "target", "Test.Reader");
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        await using (var space = setup.Open(await setup.Context(manager)))
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(target.Id));
            await setup.Users.ResetSecondFactorAsync(space, user);
            await setup.Users.RemovePasskeysAsync(space, user);
            await space.CommitChangesAsync();
        }

        Assert.NotEqual(target.Stamp, (await Current(setup, target.Id)).Stamp);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APasswordChangeRefusesTheSamePassword(bool async)
    {
        using var setup = Create();
        var admin = await CreateActor(setup, "administrator", "Test.Admin");
        using var space = setup.OpenSystem();
        var user = setup.Users.CreateUser<SpoUser>(space, "target", FirstPassword);
        space.CommitChanges();

        var error = async
            ? await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.ChangePasswordAsync(space, user, FirstPassword, FirstPassword))
            : Assert.Throws<SpoSecurityException>(() => setup.Users.ChangePassword(space, user, FirstPassword, FirstPassword));

        Assert.Equal(SpoSecurityException.PasswordRequirementsNotMet, error.Code);
        Assert.False(space.IsModified);
        Assert.NotEqual(Guid.Empty, admin.Id);
    }

    private static async Task<UserIdentity> Current(Setup setup, Guid user)
    {
        using var read = setup.OpenSystem();
        return Identity(Assert.IsType<SpoUser>(await read.GetObjectByKeyAsync<SpoUser>(user)));
    }

    [ConformanceFact]
    public async Task AnExternalLoginRemovesThePasswordOnlyInTheConfiguredMode()
    {
        using var setup = Create(SpoPasswordLogin.DisabledWhenExternalLinked);
        Guid id;
        using (var space = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(space, "first", FirstPassword, mustChangePassword: true);
            space.CommitChanges();
            id = user.Id;
        }
        using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(space.GetObjectByKey<SpoUser>(id));
            var stamp = user.SecurityStamp;
            setup.Users.AddExternalLogin(space, user, "test", "first external");
            space.CommitChanges();
            Assert.Null(user.PasswordHash);
            Assert.Null(user.MustChangePassword);
            Assert.NotEqual(stamp, user.SecurityStamp);
            Assert.Equal(SpoSecurityException.PasswordLoginUnavailable,
                Assert.Throws<SpoSecurityException>(() => setup.Users.SetPassword(space, user, FirstPassword)).Code);
        }
        await using var retry = setup.OpenSystem();
        var target = Assert.IsType<SpoUser>(await retry.GetObjectByKeyAsync<SpoUser>(id));
        await setup.Users.RemoveLoginAsync(retry, target, "test", "first external");
        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => retry.CommitChangesAsync());
        Assert.Contains(rejected.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
        retry.Rollback();
        Assert.Single(retry.Query<SpoUserLogin>().ToList());
    }

    [ConformanceFact]
    public async Task AdministratorCanClearAWithheldPasswordWhenLinkingAnExternalLogin()
    {
        using var setup = Create(SpoPasswordLogin.DisabledWhenExternalLinked);
        var admin = await CreateActor(setup, "administrator", "Test.Admin");
        UserIdentity target;
        using (var seed = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(seed, "password member", FirstPassword, mustChangePassword: true);
            seed.CommitChanges();
            target = Identity(user);
        }
        await using (var space = setup.Open(await setup.Context(admin)))
        {
            var member = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(target.Id));
            Assert.Throws<SpoFieldNotGrantedException>(() => _ = member.PasswordHash);
            await setup.Users.AddExternalLoginAsync(space, member, "test", "external member");
            await space.CommitChangesAsync();
        }
        using var read = setup.OpenSystem();
        var saved = Assert.IsType<SpoUser>(read.GetObjectByKey<SpoUser>(target.Id));
        Assert.Null(saved.PasswordHash);
        Assert.Null(saved.MustChangePassword);
        Assert.NotEqual(target.Stamp, saved.SecurityStamp);
        Assert.Single(read.Query<SpoUserLogin>().Where(login => login.UserId == target.Id));
    }

    [ConformanceTheory]
    [InlineData("allow company")]
    [InlineData("assign role")]
    [InlineData("remove role")]
    public async Task CompanyManagerCannotChangeAnAdministrativeUsersAssignments(string operation)
    {
        using var setup = Create(company: true);
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        await setup.Security.SeedRolesAsync(null);
        UserIdentity administrator, manager;
        using (var seed = setup.OpenSystem())
        {
            var admin = setup.Users.CreateUser<SpoUser>(seed, "administrator", FirstPassword);
            setup.Users.AllowCompany(seed, admin, companyB);
            setup.Users.AssignRole(seed, admin, "Test.Admin", companyB);
            if (operation != "allow company")
                setup.Users.AllowCompany(seed, admin, companyA);
            if (operation == "remove role")
                setup.Users.AssignRole(seed, admin, "Test.Reader", companyA);
            var actor = setup.Users.CreateUser<SpoUser>(seed, "company manager", FirstPassword);
            setup.Users.AllowCompany(seed, actor, companyA);
            setup.Users.AssignRole(seed, actor, "Test.Manager", companyA);
            seed.CommitChanges();
            administrator = Identity(admin);
            manager = Identity(actor);
        }
        await using (var space = setup.Open(await setup.Context(manager, company: companyA)))
        {
            var member = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(administrator.Id));
            var error = await Record.ExceptionAsync(async () =>
            {
                switch (operation)
                {
                    case "allow company": await setup.Users.AllowCompanyAsync(space, member, companyA); break;
                    case "assign role": await setup.Users.AssignRoleAsync(space, member, "Test.Reader", companyA); break;
                    case "remove role": await setup.Users.RemoveRoleAsync(space, member, "Test.Reader", companyA); break;
                    default: throw new InvalidOperationException(operation);
                }
                await space.CommitChangesAsync();
            });
            if (error is SpoCommitRejectedException rejected)
                Assert.Contains(rejected.Rejections, item => item.Code == SpoSecurityException.AdministratorRequired);
            else
                Assert.Equal(SpoSecurityException.AdministratorRequired, Assert.IsType<SpoSecurityException>(error).Code);
            space.Rollback();
        }
        using var read = setup.OpenSystem();
        Assert.Equal(administrator.Stamp, read.GetObjectByKey<SpoUser>(administrator.Id)!.SecurityStamp);
    }

    [ConformanceFact]
    public async Task UserDeletionAuthorizationIsRecheckedAtCommit()
    {
        using var setup = Create();
        await setup.Security.SeedRolesAsync(null);
        UserIdentity target, manager;
        Guid grantId;
        using (var system = setup.OpenSystem())
        {
            var role = system.CreateObject<SpoRole>();
            role.Name = "Temporary.Manager";
            var grant = system.CreateObject<SpoOperationGrant>();
            grant.Role = role;
            grant.Operation = "security.manage";
            var member = setup.Users.CreateUser<SpoUser>(system, "managed member", FirstPassword);
            var actor = setup.Users.CreateUser<SpoUser>(system, "manager", FirstPassword);
            system.CommitChanges();
            setup.Users.AssignRole(system, member, "Test.Reader", Guid.Empty);
            setup.Users.AssignRole(system, actor, role.Name, Guid.Empty);
            system.CommitChanges();
            target = Identity(member);
            manager = Identity(actor);
            grantId = grant.Id;
        }
        await using var pending = setup.Open(await setup.Context(manager));
        var user = Assert.IsType<SpoUser>(await pending.GetObjectByKeyAsync<SpoUser>(target.Id));
        await setup.Users.RemoveRoleAsync(pending, user, "Test.Reader", Guid.Empty);
        using (var revoke = setup.OpenSystem())
        {
            revoke.Delete(Assert.IsType<SpoOperationGrant>(revoke.GetObjectByKey<SpoOperationGrant>(grantId)));
            revoke.CommitChanges();
        }
        var error = await Record.ExceptionAsync(() => pending.CommitChangesAsync());
        if (error is SpoCommitRejectedException rejected)
            Assert.Contains(rejected.Rejections, item => item.Code == SpoSecurityException.SecurityDataDenied);
        else
            Assert.Equal(SpoSecurityException.SecurityDataDenied, Assert.IsType<SpoSecurityException>(error).Code);
        using var read = setup.OpenSystem();
        Assert.Single(read.Query<SpoUserRole>().Where(link => link.UserId == target.Id));
    }

    [ConformanceFact]
    public async Task AccountLockChangesRequireAuthorizedServicePreparation()
    {
        using var setup = Create();
        var manager = await CreateActor(setup, "manager", "Test.Manager");
        UserIdentity target;
        using (var seed = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(seed, "managed member", FirstPassword);
            seed.CommitChanges();
            target = Identity(user);
        }
        var context = await setup.Context(manager);
        await using (var direct = setup.Open(context))
        {
            var user = Assert.IsType<SpoUser>(await direct.GetObjectByKeyAsync<SpoUser>(target.Id));
            user.IsLocked = true;
            var error = await Record.ExceptionAsync(() => direct.CommitChangesAsync());
            if (error is SpoCommitRejectedException rejected)
                Assert.Contains(rejected.Rejections, item => item.Code == SpoSecurityException.SecurityDataDenied);
            else
                Assert.Equal(SpoSecurityException.SecurityDataDenied, Assert.IsType<SpoAccessDeniedException>(error).ReasonCode);
            direct.Rollback();
        }
        await using (var service = setup.Open(context))
        {
            var user = Assert.IsType<SpoUser>(await service.GetObjectByKeyAsync<SpoUser>(target.Id));
            await setup.Users.LockAsync(service, user);
            await service.CommitChangesAsync();
        }
        using var read = setup.OpenSystem();
        var saved = read.GetObjectByKey<SpoUser>(target.Id)!;
        Assert.True(saved.IsLocked);
        Assert.NotEqual(target.Stamp, saved.SecurityStamp);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CurrentPasswordChangeRefusesInactiveOrAdministratorLockedAccounts(bool deactivate)
    {
        using var setup = Create();
        using var space = setup.OpenSystem();
        var user = setup.Users.CreateUser<SpoUser>(space, "restricted account", FirstPassword);
        space.CommitChanges();
        if (deactivate)
            setup.Users.Deactivate(space, user);
        else
            setup.Users.Lock(space, user);
        space.CommitChanges();
        var error = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.ChangePasswordAsync(space, user, FirstPassword, NextPassword));
        Assert.Equal(SpoSecurityException.PasswordChangeRefused, error.Code);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public async Task RemovingEveryExternalLoginInOneCommitIsRefusedAndRolledBack()
    {
        using var setup = Create(SpoPasswordLogin.Disabled);
        Guid id;
        using (var space = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(space, "external user");
            setup.Users.AddExternalLogin(space, user, "test", "one");
            setup.Users.AddExternalLogin(space, user, "test", "two");
            space.CommitChanges();
            id = user.Id;
        }
        using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(space.GetObjectByKey<SpoUser>(id));
            setup.Users.RemoveLogin(space, user, "test", "one");
            setup.Users.RemoveLogin(space, user, "test", "two");
            var error = Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
            Assert.Contains(error.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
        }
        await using var inspect = setup.OpenSystem();
        Assert.Equal(2, inspect.Query<SpoUserLogin>().Count());
    }

    [ConformanceFact]
    public async Task AnIndependentSpaceCannotRemoveTheLastFactorUsingStaleState()
    {
        using var setup = Create(SpoPasswordLogin.Disabled);
        Guid id;
        using (var seed = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(seed, "shared user");
            setup.Users.AddExternalLogin(seed, user, "test", "one");
            setup.Users.AddExternalLogin(seed, user, "test", "two");
            seed.CommitChanges();
            id = user.Id;
        }

        await using var winner = setup.OpenSystem();
        await using var stale = setup.OpenSystem();
        var first = Assert.IsType<SpoUser>(await winner.GetObjectByKeyAsync<SpoUser>(id));
        var second = Assert.IsType<SpoUser>(await stale.GetObjectByKeyAsync<SpoUser>(id));
        await setup.Users.RemoveLoginAsync(winner, first, "test", "one");
        await setup.Users.RemoveLoginAsync(stale, second, "test", "two");
        await winner.CommitChangesAsync();
        var refusal = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => stale.CommitChangesAsync());
        Assert.Contains(refusal.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
        using var read = setup.OpenSystem();
        Assert.Equal("two", read.Query<SpoUserLogin>().Single().SubjectId);
    }

    [ConformanceFact]
    public void ANewUserMustHaveAPrimaryFactorWhenTheServiceCommitsIt()
    {
        using var setup = Create();
        using var space = setup.OpenSystem();
        var user = setup.Users.CreateUser<SpoUser>(space, "no enrolled factor");
        var error = Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        Assert.Contains(error.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
        Assert.True(space.IsNewObject(user));
        space.Rollback();
        Assert.Empty(space.Query<SpoUser>().ToList());
    }

    [ConformanceFact]
    public async Task AnExternalSubjectIsOrdinalTenantIsolatedAndRedactedFromTrace()
    {
        const string subject = "example'); DROP TABLE spo_user;--";
        var trace = new RecordingTrace();
        using var setup = Create(tenant: true, trace: trace);
        var firstTenant = Guid.CreateVersion7();
        var secondTenant = Guid.CreateVersion7();
        using (var first = setup.OpenSystem(firstTenant))
        {
            var user = setup.Users.CreateUser<SpoUser>(first, "tenant one", FirstPassword);
            setup.Users.AddExternalLogin(first, user, "test", subject);
            setup.Users.AddExternalLogin(first, user, "test", subject + " ");
            first.CommitChanges();
            Assert.NotNull(user.PasswordHash);
            Assert.Equal(2, first.Query<SpoUserLogin>().Count());
        }
        using (var second = setup.OpenSystem(secondTenant))
        {
            var user = setup.Users.CreateUser<SpoUser>(second, "tenant two");
            await setup.Users.AddExternalLoginAsync(second, user, "test", subject);
            await second.CommitChangesAsync();
            Assert.Single(second.Query<SpoUserLogin>().ToList());
        }
        using (var first = setup.OpenSystem(firstTenant))
        {
            var other = setup.Users.CreateUser<SpoUser>(first, "another user");
            var error = Assert.Throws<SpoSecurityException>(() => setup.Users.AddExternalLogin(first, other, "test", subject));
            Assert.Equal(SpoSecurityException.ExternalLoginInvalid, error.Code);
            Assert.DoesNotContain(subject, error.ToString(), StringComparison.Ordinal);
            Assert.Equal(SpoSecurityException.ExternalLoginInvalid,
                Assert.Throws<SpoSecurityException>(() => setup.Users.AddExternalLogin(first, other, "test'); --", subject)).Code);
            Assert.Equal(2, first.Query<SpoUserLogin>().Count());
        }
        Assert.Contains(trace.Entries, entry => entry.Command?.Sql.Contains("spo_user_login", StringComparison.Ordinal) == true);
        Assert.All(trace.Entries, entry =>
        {
            Assert.DoesNotContain(subject, entry.AllText, StringComparison.Ordinal);
            foreach (var parameter in entry.Command?.Parameters ?? [])
                Assert.DoesNotContain(subject, parameter.Value ?? "", StringComparison.Ordinal);
        });
    }

    [ConformanceFact]
    public async Task ManualLockUnlockAndDeactivationRotateTheStamp()
    {
        using var setup = Create();
        var before = await CreateActor(setup, "member", "Test.Reader");
        var beforeContext = await setup.Context(before);
        using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(space.GetObjectByKey<SpoUser>(before.Id));
            setup.Users.Lock(space, user);
            space.CommitChanges();
            Assert.NotEqual(before.Stamp, user.SecurityStamp);
            Assert.True(user.IsLocked);
            await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Context(Identity(user)));
        }
        using (var expired = setup.Open(beforeContext))
            Assert.Throws<SpoSecurityContextExpiredException>(() => expired.GetObjectByKey<SpoUser>(before.Id));

        UserIdentity unlocked;
        await using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(before.Id));
            var locked = Identity(user);
            await setup.Users.UnlockAsync(space, user);
            await space.CommitChangesAsync();
            Assert.Null(user.IsLocked);
            Assert.NotEqual(locked.Stamp, user.SecurityStamp);
            unlocked = Identity(user);
        }
        _ = await setup.Context(unlocked);
        await using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(before.Id));
            await setup.Users.DeactivateAsync(space, user);
            await space.CommitChangesAsync();
            Assert.False(user.IsActive);
            Assert.NotEqual(unlocked.Stamp, user.SecurityStamp);
        }
    }

    [ConformanceFact]
    public async Task CompanyAndRoleChangesAffectOnlyTheSpecifiedAssignment()
    {
        using var setup = Create(company: true);
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        await setup.Security.SeedRolesAsync(null);
        UserIdentity initial;
        using (var space = setup.OpenSystem())
        {
            var user = setup.Users.CreateUser<SpoUser>(space, "company user");
            setup.Users.AddExternalLogin(space, user, "test", "company subject");
            setup.Users.AllowCompany(space, user, companyA);
            setup.Users.AllowCompany(space, user, companyB);
            setup.Users.AssignRole(space, user, "Test.Admin", companyA);
            setup.Users.AssignRole(space, user, "Test.Admin", companyB);
            space.CommitChanges();
            Assert.Equal(2, space.Query<SpoUserCompany>().Count());
            Assert.Equal(2, space.Query<SpoUserRole>().Count());
            initial = Identity(user);
        }

        await using var change = setup.OpenSystem();
        var member = Assert.IsType<SpoUser>(await change.GetObjectByKeyAsync<SpoUser>(initial.Id));
        await setup.Users.RemoveRoleAsync(change, member, "Test.Admin", companyA);
        await change.CommitChangesAsync();
        Assert.NotEqual(initial.Stamp, member.SecurityStamp);
        Assert.Equal(companyB, change.Query<SpoUserRole>().Single().Company);
        Assert.Equal(2, change.Query<SpoUserCompany>().Count());
        _ = await setup.Context(Identity(member), company: companyB);
    }

    [ConformanceFact]
    public async Task RemovingTheOnlyStagedLinkDoesNotRestoreTheClearedPasswordAndTheFinalCheckRefusesTheUser()
    {
        using var setup = Create(SpoPasswordLogin.DisabledWhenExternalLinked);
        Guid id;
        using (var space = setup.OpenSystem())
        {
            id = setup.Users.CreateUser<SpoUser>(space, "first", FirstPassword).Id;
            space.CommitChanges();
        }

        await using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(id));
            await setup.Users.AddExternalLoginAsync(space, user, "test", "first external");
            await setup.Users.RemoveLoginAsync(space, user, "test", "first external");
            Assert.Null(user.PasswordHash);
            var refused = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
            Assert.Contains(refused.Rejections, rejection => rejection.Code == SpoSecurityException.PrimaryFactorRequired);
        }

        await using var inspect = setup.OpenSystem();
        Assert.NotNull(Assert.IsType<SpoUser>(await inspect.GetObjectByKeyAsync<SpoUser>(id)).PasswordHash);
    }

    [ConformanceFact]
    public async Task AUserNameThatCannotBeNormalizedIsRefusedBeforeAnythingIsTracked()
    {
        using var setup = Create();
        await using var space = setup.OpenSystem();

        var refused = await Assert.ThrowsAsync<SpoSecurityException>(() => setup.Users.CreateUserAsync<SpoUser>(space, "broken\uD800name", FirstPassword));

        Assert.Equal(SpoSecurityException.IdentityInvalid, refused.Code);
        Assert.False(space.IsModified);
        Assert.NotNull(await setup.Users.CreateUserAsync<SpoUser>(space, "valid \u00e9\U0001F600 name", FirstPassword));
    }

    [ConformanceFact]
    public async Task ASystemCallerThatClearsThePasswordDirectlyMayLinkAnExternalLoginInTheSameUnit()
    {
        using var setup = Create(SpoPasswordLogin.DisabledWhenExternalLinked);
        Guid id;
        using (var space = setup.OpenSystem())
        {
            id = setup.Users.CreateUser<SpoUser>(space, "first", FirstPassword).Id;
            space.CommitChanges();
        }

        await using (var space = setup.OpenSystem())
        {
            var user = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(id));
            user.PasswordHash = null;
            var login = space.CreateObject<SpoUserLogin>();
            login.User = user;
            login.Kind = LoginKind.External;
            login.Provider = "test";
            login.SubjectId = "direct";
            Assert.True(ExternalLoginKey.TryCreate("test", "direct", out var key));
            login.IdentityKey = key;
            await space.CommitChangesAsync();
        }

        await using var inspect = setup.OpenSystem();
        Assert.Null(Assert.IsType<SpoUser>(await inspect.GetObjectByKeyAsync<SpoUser>(id)).PasswordHash);
    }

    [ConformanceFact]
    public async Task ADeniedUserDeletionDoesNotStageTheDeletionOfTheSignInRows()
    {
        using var setup = Create();
        var reader = await CreateActor(setup, "reader", "Test.Reader");
        Guid targetId;
        using (var seed = setup.OpenSystem())
        {
            targetId = setup.Users.CreateUser<SpoUser>(seed, "target", FirstPassword).Id;
            seed.CommitChanges();
        }
        Assert.Equal(SpoSignInStatus.Succeeded, (await setup.Security.SignInWithPasswordAsync(null, "target", FirstPassword)).Status);

        await using var space = setup.Open(await setup.Context(reader));
        space.Delete(Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(targetId)));
        await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());

        Assert.DoesNotContain(space.ModifiedObjects, item => item is SpoUserState or SpoSecurityChallenge);
    }
}
