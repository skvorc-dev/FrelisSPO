using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

[SpoCompanyOwned]
[SpoEntity("a1111111-1111-4111-8111-111111111101")]
public partial class ProtectedPayEmployee : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
}

[SpoEntity("a1111111-1111-4111-8111-111111111102"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class ProtectedPayManager : ProtectedPayEmployee
{
    [SpoField(3), SpoMaxLength(40)] public string Department { get => field; set => SetPropertyValue(nameof(Department), ref field, value); } = "";
}

public sealed class ProtectedPayModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ProtectedPayEmployee.SpoMetadata, ProtectedPayManager.SpoMetadata];
}

/// <summary>Who may change protected fields, roles, rules and users: inherited protected fields, derived user classes, stored roles and refused commits.</summary>
public abstract class SecurityChangeRightsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [ConformanceFact]
    public async Task AnInheritedProtectedFieldNeedsItsGrantInTheCompanyOfTheRow()
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();

        var definition = new SpoModelBuilder()
            .UseCompanyMode()
            .UseSecurity(o => o
                .ExternalIdentity()
                .ProtectField<ProtectedPayEmployee>(e => e.Salary)
                .Roles(r =>
                {
                    r.Add("CompA_ReaderWriter")
                        .Allow<ProtectedPayEmployee>(SpoOperations.Read | SpoOperations.Create | SpoOperations.Write)
                        .AllowField<ProtectedPayEmployee>(e => e.Salary, SpoOperations.Read | SpoOperations.Write);
                    // Company B grants Create ONLY (no Read, and NO write grant on protected field Salary)
                    r.Add("CompB_CreatorOnly")
                        .Allow<ProtectedPayEmployee>(SpoOperations.Create);
                }))
            .AddModule<ProtectedPayModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        var ctx = security.CreateContext(new SpoExternalIdentity
        {
            UserId = "alice",
            AllowedCompanyIds = [companyA, companyB],
            CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>>
            {
                [companyA] = ["CompA_ReaderWriter"],
                [companyB] = ["CompB_CreatorOnly"],
            },
        }, companyA, [companyA, companyB]);

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var mgr = space.CreateObject<ProtectedPayManager>();
            mgr.Name = "Bob";
            mgr.Salary = 999_999;
            space.SetCompanyOf(mgr, companyB);
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }

        // Without the protected field, and in the company that grants it, the same class is saved.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var inB = space.CreateObject<ProtectedPayManager>();
            inB.Name = "Carol";
            space.SetCompanyOf(inB, companyB);
            var inA = space.CreateObject<ProtectedPayManager>();
            inA.Name = "Dave";
            inA.Salary = 5;
            await space.CommitChangesAsync();
        }
    }

    [ConformanceFact]
    public async Task LockingAUserOfADerivedClassIsSeenAtOnce()
    {
        var clock = new FixedTime(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .UseSecurity(SpoPasswordPolicy.Default, o => o
                .UserType<AppUser>()
                .PasswordHashing(maxConcurrentPasswordHashes: 2)
                .SecurityRefreshInterval(TimeSpan.FromMinutes(30))
                .Roles(r =>
                {
                    r.Add("Reader").Allow<RuleAsset>(SpoOperations.Read);
                }))
            .AddModule<AppUserModule>()
            .AddModule<RuleModelModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);
        await security.SeedRolesAsync(null);

        Guid userId;
        Guid stamp;
        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var asset = sys.CreateObject<RuleAsset>();
            asset.Name = "Confidential-Asset";
            var user = await users.CreateUserAsync<AppUser>(sys, "alice", "sample-domain-password-42");
            await users.AssignRoleAsync(sys, user, "Reader", Guid.Empty);
            await sys.CommitChangesAsync();
            userId = user.Id;
            stamp = user.SecurityStamp;
        }

        // 1. Alice obtains a sealed context and warms the local cache with a read.
        var aliceCtx = await security.CreateContextAsync(null, userId, stamp);
        using (var s1 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = aliceCtx }))
        {
            var rows = await s1.Query<RuleAsset>().ToListAsync();
            Assert.Single(rows);
        }

        // 2. Alice is locked and deactivated through the same instance.
        using (var sys = factory.CreateSystemObjectSpace("revoke"))
        {
            var alice = await sys.GetObjectByKeyAsync<AppUser>(userId);
            Assert.NotNull(alice);
            await users.LockAsync(sys, alice);
            await users.DeactivateAsync(sys, alice);
            await sys.CommitChangesAsync();
        }

        // Verify in DB that Alice is deactivated, locked, and has a rotated stamp.
        using (var check = factory.CreateSystemObjectSpace("check"))
        {
            var stored = await check.GetObjectByKeyAsync<AppUser>(userId);
            Assert.NotNull(stored);
            Assert.False(stored.IsActive);
            Assert.True(stored.IsLocked);
            Assert.NotEqual(stamp, stored.SecurityStamp);
        }

        clock.Current += TimeSpan.FromMinutes(10);
        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(async () =>
        {
            using var s2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = aliceCtx });
            await s2.Query<RuleAsset>().ToListAsync();
        });
    }

    [ConformanceFact]
    public async Task ARoleThatMayManageSecurityIsChangedByAnAdministratorOnly()
    {
        var definition = new SpoModelBuilder()
            .UseSecurity(o => o.ExternalIdentity())
            .AddModule<RuleModelModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var mgrRole = sys.CreateObject<SpoRole>();
            mgrRole.Name = "DelegatedManager";
            var manageGrant = sys.CreateObject<SpoOperationGrant>();
            manageGrant.Role = mgrRole;
            manageGrant.Operation = SpoSecurityOperations.SecurityManage;

            var viewerRole = sys.CreateObject<SpoRole>();
            viewerRole.Name = "ExternalViewer";
            await sys.CommitChangesAsync();
        }

        var managerCtx = security.CreateContext(new SpoExternalIdentity { UserId = "alice-manager", Roles = ["DelegatedManager"] });
        var viewerCtx = security.CreateContext(new SpoExternalIdentity { UserId = "bob-viewer", Roles = ["ExternalViewer"] });

        Assert.True(await security.HasPermissionAsync(managerCtx, SpoSecurityOperations.SecurityManage));
        Assert.False(await security.HasPermissionAsync(viewerCtx, SpoSecurityOperations.SecurityManage));

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = managerCtx }))
        {
            space.Delete(await space.Query<SpoRole>().FirstAsync(r => r.Name == "ExternalViewer"));
            await space.CommitChangesAsync();
            var manager = await space.Query<SpoRole>().FirstAsync(r => r.Name == "DelegatedManager");
            manager.Name = "ExternalViewer";
            await RejectedAsync(space, SpoSecurityException.AdministratorRequired);
        }
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = managerCtx }))
        {
            space.Delete(await space.Query<SpoRole>().FirstAsync(r => r.Name == "DelegatedManager"));
            await RejectedAsync(space, SpoSecurityException.AdministratorRequired);
        }
        Assert.False(await security.HasPermissionAsync(viewerCtx, SpoSecurityOperations.SecurityManage));
    }

    [ConformanceFact]
    public async Task ARefusedChangeOfAnAdministratorsRolesLeavesTheirSessionsAlone()
    {
        var companyA = Guid.CreateVersion7();

        var definition = new SpoModelBuilder()
            .UseCompanyMode()
            .UseSecurity(SpoPasswordPolicy.Default, o => o
                .PasswordHashing(maxConcurrentPasswordHashes: 2)
                .Roles(r =>
                {
                    r.Add("Admin").Administrative();
                    r.Add("CompanyManager").AllowOperation(SpoSecurityOperations.SecurityManage);
                    r.Add("Clerk").Allow<RuleAsset>(SpoOperations.Read);
                }))
            .AddModule<RuleModelModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);
        await security.SeedRolesAsync(null);

        Guid adminId, managerId, clerkId, clerkStamp;
        Guid adminStampBefore, managerStamp;
        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var admin = await users.CreateUserAsync<SpoUser>(sys, "admin", "sample-domain-password-42");
            await users.AllowCompanyAsync(sys, admin, companyA);
            await users.AssignRoleAsync(sys, admin, "Admin", Guid.Empty);
            await users.AssignRoleAsync(sys, admin, "Clerk", companyA);

            var manager = await users.CreateUserAsync<SpoUser>(sys, "compA-manager", "sample-domain-password-42");
            await users.AllowCompanyAsync(sys, manager, companyA);
            // Manager ONLY has security.manage inside companyA (not tenant-wide, not admin!)
            await users.AssignRoleAsync(sys, manager, "CompanyManager", companyA);

            var clerk = await users.CreateUserAsync<SpoUser>(sys, "clerk", "sample-domain-password-42");
            await users.AllowCompanyAsync(sys, clerk, companyA);
            await users.AssignRoleAsync(sys, clerk, "Clerk", companyA);

            await sys.CommitChangesAsync();
            clerkId = clerk.Id;
            clerkStamp = clerk.SecurityStamp;
            adminId = admin.Id;
            adminStampBefore = admin.SecurityStamp;
            managerId = manager.Id;
            managerStamp = manager.SecurityStamp;
        }

        // Admin has an active valid context.
        var adminCtx = await security.CreateContextAsync(null, adminId, adminStampBefore, companyA);
        Assert.True(await security.CanAsync(adminCtx, SpoOperations.Read, typeof(RuleAsset)));

        // Manager opens an ObjectSpace in companyA.
        var mgrCtx = await security.CreateContextAsync(null, managerId, managerStamp, companyA);
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var link = await space.Query<SpoUserRole>().FirstAsync(r => r.UserId == adminId && r.Company == companyA);
            space.Delete(link);
            await RejectedAsync(space, SpoSecurityException.AdministratorRequired);
            await space.ReloadObjectAsync(link);
            await space.CommitChangesAsync();
        }
        // The refusal of a new link comes after the user was given a new stamp in memory: that one is not saved alone either.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            var link = await space.Query<SpoUserRole>().FirstAsync(r => r.UserId == adminId && r.Company == companyA);
            var other = await space.Query<SpoRole>().FirstAsync(r => r.Name == "CompanyManager");
            link.Role = other;
            await RejectedAsync(space, SpoSecurityException.AdministratorRequired);
            await space.ReloadObjectAsync(link);
            await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        }
        using (var sys = factory.CreateSystemObjectSpace("verify"))
            Assert.Equal(adminStampBefore, (await sys.GetObjectByKeyAsync<SpoUser>(adminId))!.SecurityStamp); // Safe: created above
        Assert.True(await security.CanAsync(adminCtx, SpoOperations.Read, typeof(RuleAsset)));

        // The manager still changes the roles of an ordinary user of the company, and that ends the user's sessions.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = mgrCtx }))
        {
            space.Delete(await space.Query<SpoUserRole>().FirstAsync(r => r.UserId == clerkId && r.Company == companyA));
            await space.CommitChangesAsync();
        }
        using (var sys = factory.CreateSystemObjectSpace("verify"))
            Assert.NotEqual(clerkStamp, (await sys.GetObjectByKeyAsync<SpoUser>(clerkId))!.SecurityStamp); // Safe: created above
    }

    [ConformanceFact]
    public async Task TheRowsOfACodeDefinedRoleStayWithIt()
    {
        var definition = new SpoModelBuilder()
            .UseSecurity(o => o
                .ExternalIdentity()
                .Roles(r =>
                {
                    r.Add("CodeReader").Allow<RuleAsset>(SpoOperations.Read);
                }))
            .AddModule<RuleModelModule>()
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        using (var sys = factory.CreateSystemObjectSpace("setup"))
        {
            var mgr = sys.CreateObject<SpoRole>();
            mgr.Name = "Manager";
            var grant = sys.CreateObject<SpoOperationGrant>();
            grant.Role = mgr;
            grant.Operation = SpoSecurityOperations.SecurityManage;

            var dataRole = sys.CreateObject<SpoRole>();
            dataRole.Name = "DataRole";
            await sys.CommitChangesAsync();
        }

        var managerCtx = security.CreateContext(new SpoExternalIdentity { UserId = "alice", Roles = ["Manager"] });
        var codeReaderCtx = security.CreateContext(new SpoExternalIdentity { UserId = "bob", Roles = ["CodeReader"] });
        Assert.True(await security.CanAsync(codeReaderCtx, SpoOperations.Read, typeof(RuleAsset)));

        await RefusedAsync(async space => (await RuleAsync(space)).Role = await RoleAsync(space, "DataRole"));
        await RefusedAsync(async space => space.Delete(await RuleAsync(space)));
        await RefusedAsync(async space =>
        {
            var rule = await RuleAsync(space);
            rule.Role = await RoleAsync(space, "DataRole");
            space.Delete(rule);
        });
        await RefusedAsync(async space =>
        {
            var role = await RoleAsync(space, "CodeReader");
            role.IsCodeDefined = false;
            space.Delete(role);
        });
        Assert.True(await security.CanAsync(codeReaderCtx, SpoOperations.Read, typeof(RuleAsset)));

        async Task RefusedAsync(Func<ISpoObjectSpace, Task> change)
        {
            using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = managerCtx }))
            {
                await change(space);
                await RejectedAsync(space, SpoSecurityException.CodeRoleLocked);
            }
            using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = managerCtx }))
            {
                await change(space);
                var refused = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);
                Assert.Contains(refused.Rejections, r => r.Code == SpoSecurityException.CodeRoleLocked);
            }
        }

        static Task<SpoRole> RoleAsync(ISpoObjectSpace space, string name) => space.Query<SpoRole>().FirstAsync(r => r.Name == name);
        static async Task<SpoAccessRule> RuleAsync(ISpoObjectSpace space)
        {
            var id = (await RoleAsync(space, "CodeReader")).Id;
            return await space.Query<SpoAccessRule>().FirstAsync(r => r.Role.Id == id);
        }
    }

    private static async Task RejectedAsync(ISpoObjectSpace space, string code)
    {
        var refused = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Contains(refused.Rejections, r => r.Code == code);
    }
}
