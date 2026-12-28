using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>Role administration in real ObjectSpaces, shared by the provider suites.</summary>
public abstract class RoleServiceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Admin = "Test.Admin";
    private const string Manager = "Test.Manager";
    private const string Clerk = "Data.Officer'--";
    private const string Operation = "documents.export";
    private static readonly EntityId Employee = RuleEmployee.SpoMetadata.Id;

    private sealed record Env(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoRoleService Roles, SpoModelDefinition Definition, Guid Tenant) : IDisposable
    {
        public void Dispose() => Factory.Dispose();
        internal ISpoObjectSpace System(Guid? tenant = null) => Factory.CreateSystemObjectSpace("role service test", SpoTenantScope.ForTenant(tenant ?? Tenant));
        private Guid Company { get; } = Guid.NewGuid();
        internal SpoSecurityContext Identity(params string[] roles) => Security.CreateContext(new SpoExternalIdentity
        {
            UserId = string.Join('+', roles), Roles = roles, TenantId = Tenant, AllowedCompanyIds = [Company],
        }).WithCompany(Company);
        internal ISpoObjectSpace Open(params string[] roles) => Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Identity(roles) });
    }

    private async Task<Env> CreateAsync(bool builtIn = false, bool withViews = false)
    {
        var builder = new SpoModelBuilder().UseTenantMode().UseCompanyMode().UseSecurity(o =>
        {
            if (!builtIn)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                r.Add(Admin).Administrative();
                r.Add(Manager).AllowOperation(SpoSecurityOperations.SecurityManage);
            });
        }).AddModule<RuleModelModule>();
        if (withViews)
            builder.AddModule<ViewSecurityCoreModule>();
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        var tenant = Guid.NewGuid();
        await security.SeedRolesAsync(tenant);
        return new(factory, security, SpoSecurity.CreateRoleService(definition), definition, tenant);
    }

    private static async Task CommitAsync(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static async Task<SpoRoleData> ReadAsync(Env env, ISpoObjectSpace space, bool async, string name = Clerk) =>
        Assert.IsType<SpoRoleData>(async ? await env.Roles.GetRoleAsync(space, name) : env.Roles.GetRole(space, name));

    private static async Task<Guid> SaveAsync(Env env, ISpoObjectSpace space, SpoRoleData role, bool async, bool removeProblems = false) =>
        async ? await env.Roles.SaveRoleAsync(space, role, removeProblems) : env.Roles.SaveRole(space, role, removeProblems);

    private static async Task ProtectAsync(Env env, ISpoObjectSpace space, bool protect, bool async)
    {
        if (async)
            await env.Roles.SetFieldProtectedAsync(space, Employee, nameof(RuleEmployee.Name), protect);
        else
            env.Roles.SetFieldProtected(space, Employee, nameof(RuleEmployee.Name), protect);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullRoleRoundTripsWithoutWritesAndAChildEditRefreshesPermissionsAndConflicts(bool async)
    {
        using var env = await CreateAsync();
        var actor = env.Identity(Clerk);
        Assert.False(await env.Security.HasPermissionAsync(actor, Operation));
        Guid id;
        var filter = SpoFilter.FromLambda<RuleEmployee>(e => e.Name == "O'Brien");
        using (var space = env.Open(Admin))
        {
            await SaveAsync(env, space, new() { Name = "Data.Base" }, async);
            id = await SaveAsync(env, space, new()
            {
                Name = Clerk, Implies = ["Data.Base"], Rules = [new(Employee, SpoOperations.Read, filter)],
                Fields = [new(Employee, nameof(RuleEmployee.Name), SpoOperations.Read)],
            }, async);
            await ProtectAsync(env, space, true, async);
            await CommitAsync(space, async);
        }
        using var otherTenant = env.System(Guid.NewGuid());
        Assert.Empty(async ? await env.Roles.GetRolesAsync(otherTenant) : env.Roles.GetRoles(otherTenant));
        using var edit = env.Open(Admin);
        var snapshot = await ReadAsync(env, edit, async);
        Assert.Equal(id, snapshot.Id);
        Assert.Equal("Data.Base", Assert.Single(snapshot.Implies));
        var rule = Assert.Single(snapshot.Rules);
        Assert.Equal(filter.ToJson(), rule.Criteria?.ToJson());
        Assert.Equal(nameof(RuleEmployee.Name), Assert.Single(snapshot.Fields).Field);
        Assert.Empty(snapshot.Problems);
        Assert.Equal(nameof(RuleEmployee.Name), Assert.Single(async ? await env.Roles.GetProtectedFieldsAsync(edit) : env.Roles.GetProtectedFields(edit)).Field);
        using var original = env.System();
        var before = original.Query<SpoSecurityVersion>().Select(v => v.Counter).Single();
        Assert.Equal(id, await SaveAsync(env, edit, snapshot, async));
        Assert.False(edit.IsModified);
        await CommitAsync(edit, async);
        Assert.Equal(before, original.Query<SpoSecurityVersion>().Select(v => v.Counter).Single());

        using var stale = env.Open(Admin);
        var staleSnapshot = await ReadAsync(env, stale, async);
        await SaveAsync(env, edit, snapshot with { Rules = [rule with { Operations = SpoOperations.Read | SpoOperations.Write }] }, async);
        await CommitAsync(edit, async);
        var changedRules = await ReadAsync(env, edit, async);
        Assert.True(changedRules.Version > snapshot.Version);
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => SaveAsync(env, stale, staleSnapshot, async));
        Assert.False(stale.IsModified);

        await SaveAsync(env, edit, changedRules with { Operations = [Operation] }, async);
        await CommitAsync(edit, async);
        Assert.True(await env.Security.HasPermissionAsync(actor, Operation));

        using var remove = env.Open(Admin);
        var beforeDelete = async ? await env.Roles.GetRolesAsync(remove) : env.Roles.GetRoles(remove);
        Assert.Contains(beforeDelete, role => role.Name == Clerk);
        if (async)
            await env.Roles.DeleteRoleAsync(remove, Clerk);
        else
            env.Roles.DeleteRole(remove, Clerk);
        await CommitAsync(remove, async);
        var afterDelete = async ? await env.Roles.GetRoleAsync(remove, Clerk) : env.Roles.GetRole(remove, Clerk);
        Assert.Null(afterDelete);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnusableStoredRowsAreDiagnosedPreservedAndExplicitlyRemovable(bool async)
    {
        using var env = await CreateAsync();
        var unknown = Guid.NewGuid();
        const string invalidCriteria = "unreadable criteria";
        using (var setup = env.System())
        {
            var role = setup.CreateObject<SpoRole>();
            role.Name = Clerk;
            var broken = setup.CreateObject<SpoAccessRule>();
            broken.Role = role;
            broken.EntityId = Employee.Value;
            broken.Operations = (int)SpoOperations.Read;
            broken.Criteria = invalidCriteria;
            var unknownEntity = setup.CreateObject<SpoAccessRule>();
            unknownEntity.Role = role;
            unknownEntity.EntityId = unknown;
            unknownEntity.Operations = (int)SpoOperations.Read;
            var field = setup.CreateObject<SpoMemberGrant>();
            field.Role = role;
            field.EntityId = Employee.Value;
            field.FieldNumber = 42000;
            field.Operations = (int)SpoOperations.Read;
            var protection = setup.CreateObject<SpoProtectedField>();
            protection.EntityId = unknown;
            protection.FieldNumber = 42000;
            await CommitAsync(setup, async);
        }
        using var space = env.Open(Admin);
        var original = await ReadAsync(env, space, async);
        Assert.Empty(original.Rules);
        Assert.Empty(original.Fields);
        Assert.Contains(original.Problems, p => p.Kind == SpoRuleProblemKind.CriteriaInvalid && p.Entity == Employee);
        Assert.Contains(original.Problems, p => p.Kind == SpoRuleProblemKind.UnknownType && p.Entity == new EntityId(unknown));
        Assert.Contains(original.Problems, p => p.Kind == SpoRuleProblemKind.UnknownField && p.FieldNumber == 42000);
        var info = Assert.Single(async ? await env.Roles.GetProtectedFieldsAsync(space) : env.Roles.GetProtectedFields(space));
        Assert.Equal(new EntityId(unknown), info.Entity);
        Assert.Equal(42000, info.FieldNumber);
        Assert.Null(info.Field);
        await SaveAsync(env, space, original with { Operations = [Operation], Problems = [] }, async);
        await CommitAsync(space, async);
        using (var check = env.System())
        {
            var criteria = check.Query<SpoAccessRule>().Select(r => r.Criteria).ToList();
            Assert.Equal(2, criteria.Count);
            Assert.Contains(invalidCriteria, criteria);
        }
        var after = await ReadAsync(env, space, async);
        Assert.Empty(after.Rules);
        Assert.Equal(3, after.Problems.Count);
        await SaveAsync(env, space, after, async, removeProblems: true);
        await CommitAsync(space, async);
        Assert.Empty((await ReadAsync(env, space, async)).Problems);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidModelInputAndCodeRolesAreRefusedWithoutStaging(bool async)
    {
        using var env = await CreateAsync();
        using var space = env.Open(Admin);
        var code = await ReadAsync(env, space, async, Admin);
        Assert.True(code.IsCodeDefined);
        Assert.Equal(SpoSecurityException.CodeRoleLocked, (await Assert.ThrowsAsync<SpoSecurityException>(() => SaveAsync(env, space, code, async))).Code);
        var missing = new EntityId(Guid.NewGuid());
        foreach (var role in new SpoRoleData[]
        {
            new() { Name = Clerk, Rules = [new(missing, SpoOperations.Read, null)] },
            new() { Name = Clerk, Fields = [new(Employee, "NotAField", SpoOperations.Read)] },
        })
            Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, (await Assert.ThrowsAsync<SpoSecurityException>(() => SaveAsync(env, space, role, async))).Code);
        async Task SetUnknown()
        {
            if (async)
                await env.Roles.SetFieldProtectedAsync(space, missing, "NotAField", true);
            else
                env.Roles.SetFieldProtected(space, missing, "NotAField", true);
        }
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, (await Assert.ThrowsAsync<SpoSecurityException>(SetUnknown)).Code);
        Assert.False(space.IsModified);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagerStagingDoesNotReplaceTheAdministratorOnlyHooks(bool async)
    {
        using var env = await CreateAsync();
        using (var admin = env.Open(Admin))
        {
            await SaveAsync(env, admin, new() { Name = "Data.Manager", Operations = [SpoSecurityOperations.SecurityManage] }, async);
            await ProtectAsync(env, admin, true, async);
            await CommitAsync(admin, async);
        }
        foreach (var role in new SpoRoleData[]
        {
            new() { Name = Clerk, IsAdministrative = true },
            new() { Name = Clerk, Implies = [Admin] },
            new() { Name = Clerk, Implies = [Manager] },
            new() { Name = Clerk, Operations = [SpoSecurityOperations.SecurityManage] },
        })
        {
            using var manager = env.Open(Manager);
            await SaveAsync(env, manager, role, async);
            await RefusedAsync(manager, async, SpoSecurityException.AdministratorRequired);
        }
        using (var manager = env.Open(Manager))
        {
            var original = await ReadAsync(env, manager, async, "Data.Manager");
            await SaveAsync(env, manager, original with { Name = Clerk }, async);
            await RefusedAsync(manager, async, SpoSecurityException.AdministratorRequired);
        }
        using (var manager = env.Open(Manager))
        {
            await ProtectAsync(env, manager, false, async);
            await RefusedAsync(manager, async, SpoSecurityException.AdministratorRequired);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CyclesAndCaseConflictsKeepTheHookCodes(bool async)
    {
        using var env = await CreateAsync();
        using (var admin = env.Open(Admin))
        {
            await SaveAsync(env, admin, new() { Name = "Data.Loop", Implies = ["Data.Loop"] }, async);
            await RefusedAsync(admin, async, SpoSecurityException.RoleCycle);
        }
        using (var admin = env.Open(Admin))
        {
            await SaveAsync(env, admin, new() { Name = "test.admin" }, async);
            await RefusedAsync(admin, async, SpoSecurityException.RoleNameCaseConflict);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteRemovesAssignmentsAndUserServiceCanReactivateAndRemoveCompany(bool async)
    {
        using var env = await CreateAsync(builtIn: true);
        var users = SpoSecurity.CreateUserService(env.Definition);
        var company = Guid.NewGuid();
        using var setup = env.System();
        var id = await SaveAsync(env, setup, new() { Name = Clerk }, async);
        var user = users.CreateUser<SpoUser>(setup, "clerk");
        users.AddExternalLogin(setup, user, "test", "clerk");
        await CommitAsync(setup, async);
        users.AssignRole(setup, user, Clerk, Guid.Empty);
        users.AllowCompany(setup, user, company);
        users.Deactivate(setup, user);
        await CommitAsync(setup, async);
        if (async)
        {
            await users.ActivateAsync(setup, user);
            await users.RemoveCompanyAsync(setup, user, company);
            await env.Roles.DeleteRoleAsync(setup, Clerk);
        }
        else
        {
            users.Activate(setup, user);
            users.RemoveCompany(setup, user, company);
            env.Roles.DeleteRole(setup, Clerk);
        }
        await CommitAsync(setup, async);
        Assert.True(user.IsActive);
        Assert.Empty(setup.Query<SpoUserCompany>().Where(r => r.UserId == user.Id));
        Assert.Empty(setup.Query<SpoUserRole>().Where(r => r.RoleId == id));
        Assert.Null(async ? await env.Roles.GetRoleAsync(setup, Clerk) : env.Roles.GetRole(setup, Clerk));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReferencePathAndViewRulesKeepTheHookCodes(bool async)
    {
        using var env = await CreateAsync(withViews: true);
        var path = SpoFilter.FromLambda<VsTicket>(row => row.Customer != null && row.Customer.Name == "North");
        using (var space = env.Open(Admin))
        {
            await SaveAsync(env, space, new() { Name = Clerk, Rules = [new(VsTicket.SpoMetadata.Id, SpoOperations.Read, path)] }, async);
            await RefusedAsync(space, async, SpoSecurityException.RuleReferencePath);
        }
        using (var space = env.Open(Admin))
        {
            await SaveAsync(env, space, new() { Name = Clerk, Rules = [new(VsTicketView.SpoMetadata.Id, SpoOperations.Write, null)] }, async);
            await RefusedAsync(space, async, SpoSecurityException.RuleViewNotAllowed);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagerCanReactivateAManagerButCannotChangeAnAdministratorsAccount(bool async)
    {
        using var env = await CreateAsync(builtIn: true);
        var users = SpoSecurity.CreateUserService(env.Definition);
        var company = Guid.NewGuid();
        var otherCompany = Guid.NewGuid();
        Guid actorId, stamp, localId, localStamp, adminId, managerId;
        using (var seed = env.System())
        {
            SpoUser Create(string name, string role, Guid roleCompany)
            {
                var user = users.CreateUser<SpoUser>(seed, name);
                users.AddExternalLogin(seed, user, "test", name);
                users.AllowCompany(seed, user, roleCompany);
                users.AssignRole(seed, user, role, roleCompany);
                return user;
            }
            // An account belongs to the whole tenant: the right in one company does not reach it.
            var actor = Create("actor", Manager, Guid.Empty);
            users.AllowCompany(seed, actor, company);
            var local = Create("local", Manager, company);
            var target = Create("target", Manager, otherCompany);
            users.AllowCompany(seed, target, company);
            users.Deactivate(seed, target);
            var admin = Create("administrator", Admin, otherCompany);
            users.AllowCompany(seed, admin, company);
            users.Deactivate(seed, admin);
            await CommitAsync(seed, async);
            (actorId, stamp, adminId, managerId) = (actor.Id, actor.SecurityStamp, admin.Id, target.Id);
            (localId, localStamp) = (local.Id, local.SecurityStamp);
        }
        var context = await env.Security.CreateContextAsync(env.Tenant, actorId, stamp, company);
        using var space = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        var administrator = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(adminId));
        var manager = Assert.IsType<SpoUser>(await space.GetObjectByKeyAsync<SpoUser>(managerId));
        async Task Activate(SpoUser user)
        {
            if (async)
                await users.ActivateAsync(space, user);
            else
                users.Activate(space, user);
        }
        async Task RemoveCompany(SpoUser user, Guid id)
        {
            if (async)
                await users.RemoveCompanyAsync(space, user, id);
            else
                users.RemoveCompany(space, user, id);
        }
        Assert.Equal(SpoSecurityException.AdministratorRequired, (await Assert.ThrowsAsync<SpoSecurityException>(() => Activate(administrator))).Code);
        Assert.Equal(SpoSecurityException.AdministratorRequired, (await Assert.ThrowsAsync<SpoSecurityException>(() => RemoveCompany(administrator, company))).Code);
        Assert.False(space.IsModified);
        var localContext = await env.Security.CreateContextAsync(env.Tenant, localId, localStamp, company);
        using (var localSpace = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = localContext }))
        {
            var account = Assert.IsType<SpoUser>(await localSpace.GetObjectByKeyAsync<SpoUser>(managerId));
            Assert.Equal(SpoSecurityException.SecurityDataDenied, (await Assert.ThrowsAsync<SpoSecurityException>(() => users.ActivateAsync(localSpace, account))).Code);
            Assert.Equal(SpoSecurityException.SecurityDataDenied, (await Assert.ThrowsAsync<SpoSecurityException>(() => users.RemoveCompanyAsync(localSpace, account, otherCompany))).Code);
            Assert.False(localSpace.IsModified);
        }
        await Activate(manager);
        await RemoveCompany(manager, company);
        await CommitAsync(space, async);
        using var check = env.System();
        Assert.True(Assert.IsType<SpoUser>(check.GetObjectByKey<SpoUser>(managerId)).IsActive);
        Assert.False(Assert.IsType<SpoUser>(check.GetObjectByKey<SpoUser>(adminId)).IsActive);
        Assert.Equal(otherCompany, Assert.Single(check.Query<SpoUserCompany>().Where(r => r.UserId == managerId)).Company);
    }

    private static async Task RefusedAsync(ISpoObjectSpace space, bool async, string code)
    {
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => CommitAsync(space, async));
        Assert.Contains(error.Rejections, r => r.Code == code);
    }
}
