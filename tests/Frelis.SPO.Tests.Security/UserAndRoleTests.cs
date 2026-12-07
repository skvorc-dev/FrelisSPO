using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Resources;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Users, roles, implied roles, assignments and the seeding of roles defined in code (card P1.F14.3, D-89, D-149) on every provider, in both modes:
/// the normalized user name, the version of the tenant against the stamp of a user, code wins over data, no cycles, and how the names of a context
/// become roles.
/// </summary>
public abstract class UserAndRoleTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();
    private static readonly Guid CompanyA = Guid.CreateVersion7();
    private static readonly Guid CompanyB = Guid.CreateVersion7();

    private readonly RecordingTrace trace = new();

    private static SpoModelBuilder Builder(SecurityCase shape, bool tenantMode = false, bool companyMode = false, Action<SpoSecurityRolesBuilder>? roles = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            if (roles is not null)
                o.Roles(roles);
        });
        if (tenantMode)
            builder.UseTenantMode();
        if (companyMode)
            builder.UseCompanyMode();
        return builder;
    }

    private static void SalesRoles(SpoSecurityRolesBuilder r)
    {
        r.Add("Sales.User");
        r.Add("Sales.Manager", implies: "Sales.User");
        r.Add("Sales.Admin").Administrative().Implies("Sales.Manager");
    }

    private ISpoObjectSpaceFactory Factory(SpoModelDefinition definition)
    {
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, ISpoExecutionContext context) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static ISpoObjectSpace SystemSpace(ISpoObjectSpaceFactory factory, Guid? tenant = null) =>
        tenant is { } t ? factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(t)) : factory.CreateSystemObjectSpace("test");

    private static SpoRole NewRole(ISpoObjectSpace space, string name)
    {
        var role = space.CreateObject<SpoRole>();
        role.Name = name;
        return role;
    }

    private static async Task<Guid> CreateUserAsync(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, Guid? tenant, string name, Guid? company = null)
    {
        using var space = SystemSpace(factory, tenant);
        var user = space.CreateObject<SpoUser>();
        user.UserName = name;
        user.IsActive = true;
        await space.CommitChangesAsync();
        return user.Id;
    }

    private static Task<long> VersionAsync(ISpoObjectSpaceFactory factory, Guid? tenant)
    {
        using var space = SystemSpace(factory, tenant);
        return Task.FromResult(space.Query<SpoSecurityVersion>().Single().Counter);
    }

    private static string[] Codes(SpoCommitRejectedException error) => [.. error.Rejections.Select(r => r.Code)];

    // ---- users ----

    [ConformanceFact]
    public async Task AUserNameIsUniquePerTenantByItsNormalizedForm()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true).Define();
        using var factory = Factory(definition);

        await CreateUserAsync(definition, factory, TenantA, "Ana");
        // The same name in another tenant is another user.
        await CreateUserAsync(definition, factory, TenantB, "Ana");
        await Assert.ThrowsAsync<SpoUniqueViolationException>(() => CreateUserAsync(definition, factory, TenantA, "ANA"));
        await Assert.ThrowsAsync<SpoUniqueViolationException>(() => CreateUserAsync(definition, factory, TenantA, "ana"));

        // Unicode form C: one composed and one decomposed spelling of the same letters are the same name.
        await CreateUserAsync(definition, factory, TenantA, "Jérôme");
        await Assert.ThrowsAsync<SpoUniqueViolationException>(() => CreateUserAsync(definition, factory, TenantA, "Jérôme"));

        using var space = SystemSpace(factory, TenantA);
        Assert.Equal(["ANA", "JÉRÔME"], space.Query<SpoUser>().ToList().Select(u => u.NormalizedUserName).Order(StringComparer.Ordinal));
        Assert.Equal("Ana", space.Query<SpoUser>().Single(u => u.NormalizedUserName == "ANA").UserName);
    }

    [ConformanceFact]
    public async Task TheSaveKeepsTheNormalizedNameInStepAndRefusesABlankName()
    {
        var definition = Builder(SecurityCase.BuiltIn).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory);
        var user = space.CreateObject<SpoUser>();
        user.UserName = "Bob";
        // Whatever the code wrote, the stored comparison form is the one derived from the name.
        user.NormalizedUserName = "SOMETHING ELSE";
        user.IsActive = true;
        await space.CommitChangesAsync();
        Assert.Equal("BOB", user.NormalizedUserName);
        Assert.NotEqual(Guid.Empty, user.SecurityStamp);

        user.UserName = "Robert";
        await space.CommitChangesAsync();
        Assert.Equal("ROBERT", user.NormalizedUserName);

        var blank = space.CreateObject<SpoUser>();
        blank.UserName = "  ";
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.NameBlank], Codes(error));
    }

    [ConformanceFact]
    public async Task ANewUserNameCanDifferOnlyByAnUnrelatedUserType()
    {
        // The application's own user class keeps the same rules through the base class's hook.
        var definition = new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>()).AddModule<AppUserModule>().Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory);
        var user = space.CreateObject<AppUser>();
        user.UserName = "Dora";
        user.Department = "Sales";
        user.IsActive = true;
        await space.CommitChangesAsync();
        Assert.Equal("DORA", user.NormalizedUserName);
    }

    // ---- version and stamp ----

    [ConformanceFact]
    public async Task ARoleChangeRaisesTheVersionAndAnAssignmentChangeOnlyTheStampOfItsUser()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true, companyMode: true).Define();
        using var factory = Factory(definition);
        Guid role1;
        Guid role2;
        using (var space = SystemSpace(factory, TenantA))
        {
            role1 = NewRole(space, "R1").Id;
            await space.CommitChangesAsync();
            Assert.Equal(1, await VersionAsync(factory, TenantA));
            role2 = NewRole(space, "R2").Id;
            await space.CommitChangesAsync();
            Assert.Equal(2, await VersionAsync(factory, TenantA));
        }

        var userKey = await CreateUserAsync(definition, factory, TenantA, "ana", CompanyA);
        // Another tenant has its own version and none of these rows.
        using (var other = SystemSpace(factory, TenantB))
            Assert.Empty(other.Query<SpoSecurityVersion>().ToList());

        // A user, a company and an assignment: the tenant's version stays, the user's stamp moves.
        Guid stamp0;
        Guid assignmentId;
        using (var space = SystemSpace(factory, TenantA))
        {
            var user = space.GetObjectByKey<SpoUser>(userKey)!;
            stamp0 = user.SecurityStamp;
            var company = space.CreateObject<SpoUserCompany>();
            company.User = user;
            company.Company = CompanyA;
            await space.CommitChangesAsync();
            var stamp1 = user.SecurityStamp;
            Assert.NotEqual(stamp0, stamp1);

            var assignment = space.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = space.GetObjectByKey<SpoRole>(role1)!;
            assignment.Company = Guid.Empty;
            await space.CommitChangesAsync();
            assignmentId = assignment.Id;
            var stamp2 = user.SecurityStamp;
            Assert.NotEqual(stamp1, stamp2);
            Assert.Equal(2, await VersionAsync(factory, TenantA));

            // Changing the assignment, and removing it, move the stamp as well.
            assignment.Role = space.GetObjectByKey<SpoRole>(role2)!;
            await space.CommitChangesAsync();
            var stamp3 = user.SecurityStamp;
            Assert.NotEqual(stamp2, stamp3);
            space.Delete(assignment);
            await space.CommitChangesAsync();
            Assert.NotEqual(stamp3, user.SecurityStamp);
            Assert.Equal(2, await VersionAsync(factory, TenantA));
        }

        // The active flag is part of the user's access.
        using (var space = SystemSpace(factory, TenantA))
        {
            var user = space.GetObjectByKey<SpoUser>(userKey)!;
            var before = user.SecurityStamp;
            user.IsActive = false;
            await space.CommitChangesAsync();
            Assert.NotEqual(before, user.SecurityStamp);
            Assert.Equal(2, await VersionAsync(factory, TenantA));
        }

        // A change of a role is the tenant's: version up, no user's stamp touched.
        Guid userStamp;
        using (var space = SystemSpace(factory, TenantA))
        {
            userStamp = space.GetObjectByKey<SpoUser>(userKey)!.SecurityStamp;
            space.GetObjectByKey<SpoRole>(role1)!.Name = "R1b";
            await space.CommitChangesAsync();
        }

        Assert.Equal(3, await VersionAsync(factory, TenantA));
        using (var space = SystemSpace(factory, TenantA))
            Assert.Equal(userStamp, space.GetObjectByKey<SpoUser>(userKey)!.SecurityStamp);
        Assert.NotEqual(Guid.Empty, assignmentId);
    }

    [ConformanceFact]
    public async Task ARoleDeleteAndAnEdgeChangeRaiseTheVersionToo()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory, TenantA);
        var a = NewRole(space, "A");
        var b = NewRole(space, "B");
        await space.CommitChangesAsync();
        var afterRoles = await VersionAsync(factory, TenantA);

        var edge = space.CreateObject<SpoRoleImplies>();
        edge.Role = a;
        edge.ImpliedRole = b;
        await space.CommitChangesAsync();
        var afterEdge = await VersionAsync(factory, TenantA);
        Assert.True(afterEdge > afterRoles);

        space.Delete(edge);
        await space.CommitChangesAsync();
        var afterEdgeDelete = await VersionAsync(factory, TenantA);
        Assert.True(afterEdgeDelete > afterEdge);

        space.Delete(b);
        await space.CommitChangesAsync();
        Assert.True(await VersionAsync(factory, TenantA) > afterEdgeDelete);
    }

    [ConformanceFact]
    public async Task TheSettingsRowOfATenantCarriesThatTenantAndRaisesTheVersion()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory, TenantA);

        var foreign = space.CreateObject<SpoSecuritySettings>();
        foreign.Tenant = TenantB;
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.TenantMismatch], Codes(error));

        foreign.Tenant = Guid.Empty;
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.TenantMismatch], Codes(error));

        foreign.Tenant = TenantA;
        await space.CommitChangesAsync();
        Assert.Equal(1, await VersionAsync(factory, TenantA));

        foreign.Tenant = TenantB;
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.TenantMismatch], Codes(error));
    }

    [ConformanceFact]
    public async Task TheVersionRowOfATenantCannotBeMadeForAnotherTenant()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory, TenantA);
        var version = space.CreateObject<SpoSecurityVersion>();
        version.Tenant = TenantB;
        version.Counter = 1;
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.TenantMismatch], Codes(error));
    }

    [ConformanceFact]
    public async Task WithoutTenantModeTheSettingsAndVersionRowsCarryTheEmptyKey()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory);
        space.CreateObject<SpoSecuritySettings>().Tenant = Guid.Empty;
        NewRole(space, "A");
        await space.CommitChangesAsync();
        Assert.Equal(Guid.Empty, space.Query<SpoSecurityVersion>().Single().Tenant);
        Assert.Equal(1, await VersionAsync(factory, null));

        space.CreateObject<SpoSecuritySettings>().Tenant = TenantA;
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.TenantMismatch], Codes(error));
    }

    // ---- implied roles ----

    [ConformanceFact]
    public async Task AnImpliedRoleEdgeThatClosesACycleIsRefused()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory);
        var a = NewRole(space, "A");
        var b = NewRole(space, "B");
        var c = NewRole(space, "C");
        Edge(space, a, b);
        Edge(space, b, c);
        await space.CommitChangesAsync();

        var closing = Edge(space, c, a);
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.RoleCycle], Codes(error));
        space.Delete(closing);
        // A role cannot imply itself either.
        Edge(space, a, a);
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.RoleCycle], Codes(error));
    }

    [ConformanceFact]
    public async Task TwoEdgesOfOneCommitThatTogetherFormACycleAreRefused()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        using var space = SystemSpace(factory);
        var a = NewRole(space, "A");
        var b = NewRole(space, "B");
        await space.CommitChangesAsync();

        Edge(space, a, b);
        Edge(space, b, a);
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Contains(SpoSecurityException.RoleCycle, Codes(error));
    }

    [ConformanceFact]
    public async Task TwoConcurrentEdgesThatWouldFormACycleLeaveOneRefused()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true).Define();
        using var factory = Factory(definition);
        Guid a;
        Guid b;
        using (var setup = SystemSpace(factory, TenantA))
        {
            a = NewRole(setup, "A").Id;
            b = NewRole(setup, "B").Id;
            await setup.CommitChangesAsync();
        }

        using var first = SystemSpace(factory, TenantA);
        using var second = SystemSpace(factory, TenantA);
        Edge(first, first.GetObjectByKey<SpoRole>(a)!, first.GetObjectByKey<SpoRole>(b)!);
        Edge(second, second.GetObjectByKey<SpoRole>(b)!, second.GetObjectByKey<SpoRole>(a)!);

        var results = await Task.WhenAll(Attempt(first), Attempt(second));

        // Whichever lost: by the cycle check after the lock, or by the version row the winner raised. Never both written.
        Assert.Equal(1, results.Count(ok => ok));
        using var read = SystemSpace(factory, TenantA);
        Assert.Equal(1, read.Query<SpoRoleImplies>().Count());

        static async Task<bool> Attempt(ISpoObjectSpace space)
        {
            await Task.Yield();
            try
            {
                await space.CommitChangesAsync();
                return true;
            }
            catch (Exception ex) when (ex is SpoCommitRejectedException or SpoConcurrencyException or SpoTransientLockException)
            {
                return false;
            }
        }
    }

    private static SpoRoleImplies Edge(ISpoObjectSpace space, SpoRole from, SpoRole to)
    {
        var edge = space.CreateObject<SpoRoleImplies>();
        edge.Role = from;
        edge.ImpliedRole = to;
        return edge;
    }

    // ---- code-defined roles ----

    private async Task<(SpoModelDefinition Definition, ISpoObjectSpaceFactory Factory, ISpoSecurity Security)> SeededAsync(SecurityCase shape,
        bool tenantMode = true, Action<SpoSecurityRolesBuilder>? roles = null)
    {
        var definition = Builder(shape, tenantMode, roles: roles ?? SalesRoles).UseTrace(trace).Define();
        var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(tenantMode ? TenantA : null);
        return (definition, factory, security);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task SeedingMakesTheRolesTheirEdgesAndTheVersionRowOfATenant(SecurityCase shape)
    {
        var (_, factory, security) = await SeededAsync(shape);
        using var _1 = factory;

        using (var space = SystemSpace(factory, TenantA))
        {
            var roles = space.Query<SpoRole>().ToList();
            Assert.Equal(["Sales.Admin", "Sales.Manager", "Sales.User"], roles.Select(r => r.Name).Order(StringComparer.Ordinal));
            Assert.All(roles, r => Assert.True(r.IsCodeDefined));
            Assert.All(roles, r => Assert.Equal(64, r.CodeHash!.Length));
            Assert.Equal(3, roles.Select(r => r.CodeHash).Distinct().Count());
            Assert.Equal(["Sales.Admin"], roles.Where(r => r.IsAdministrative).Select(r => r.Name));
            var edges = space.Query<SpoRoleImplies>().ToList().Select(e => (e.Role.Name, e.ImpliedRole.Name)).Order().ToArray();
            Assert.Equal([("Sales.Admin", "Sales.Manager"), ("Sales.Manager", "Sales.User")], edges);
            Assert.Single(space.Query<SpoSecurityVersion>().ToList());
        }

        // Another tenant has nothing until it is seeded; seeding is per tenant.
        using (var other = SystemSpace(factory, TenantB))
            Assert.Empty(other.Query<SpoRole>().ToList());
        await security.SeedRolesAsync(TenantB);
        using (var other = SystemSpace(factory, TenantB))
            Assert.Equal(3, other.Query<SpoRole>().Count());
    }

    [ConformanceFact]
    public async Task SeedingAnUpToDateTenantWritesNothing()
    {
        var (_, factory, security) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        var before = await VersionAsync(factory, TenantA);
        Assert.True(before >= 1);

        await security.SeedRolesAsync(TenantA);
        await security.SeedRolesAsync(TenantA);

        Assert.Equal(before, await VersionAsync(factory, TenantA));
        using var space = SystemSpace(factory, TenantA);
        Assert.Equal(3, space.Query<SpoRole>().Count());
        Assert.Equal(2, space.Query<SpoRoleImplies>().Count());
    }

    [ConformanceFact]
    public async Task SeedingWithoutRolesInCodeStillMakesTheVersionRow()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        Assert.Equal(1, await VersionAsync(factory, null));
        await security.SeedRolesAsync(null);
        Assert.Equal(1, await VersionAsync(factory, null));
    }

    [ConformanceFact]
    public async Task SeedingNeedsTheFactoryAndAValidTenant()
    {
        var tenantDefinition = Builder(SecurityCase.External, tenantMode: true, roles: SalesRoles).Define();
        var noFactory = SpoSecurity.Create(tenantDefinition);
        var error = await Assert.ThrowsAsync<SpoSecurityException>(() => noFactory.SeedRolesAsync(TenantA));
        Assert.Equal(SpoSecurityException.ServiceMisuse, error.Code);

        using var factory = Factory(tenantDefinition);
        var security = SpoSecurity.Create(tenantDefinition, factory);
        error = await Assert.ThrowsAsync<SpoSecurityException>(() => security.SeedRolesAsync(null));
        Assert.Equal(SpoSecurityException.IdentityInvalid, error.Code);
        error = await Assert.ThrowsAsync<SpoSecurityException>(() => security.SeedRolesAsync(Guid.Empty));
        Assert.Equal(SpoSecurityException.IdentityInvalid, error.Code);
    }

    [ConformanceFact]
    public async Task ChangedCodeReplacesTheStoredRolesAndTheirEdges()
    {
        var (_, factory1, _) = await SeededAsync(SecurityCase.External);
        using var _1 = factory1;
        string[] oldHashes;
        using (var space = SystemSpace(factory1, TenantA))
            oldHashes = [.. space.Query<SpoRole>().OrderBy(r => r.Name).ToList().Select(r => r.CodeHash!)];

        // The next release: Sales.User is administrative now, Sales.Manager no longer implies it, Sales.Auditor is new, Sales.Admin is gone.
        var next = Builder(SecurityCase.External, tenantMode: true, roles: r =>
        {
            r.Add("Sales.User").Administrative();
            r.Add("Sales.Manager");
            r.Add("Sales.Auditor", implies: "Sales.User");
        }).Define();
        using var factory2 = Factory(next);
        await SpoSecurity.Create(next, factory2).SeedRolesAsync(TenantA);

        using var read = SystemSpace(factory2, TenantA);
        var roles = read.Query<SpoRole>().ToList().ToDictionary(r => r.Name);
        Assert.Equal(["Sales.Admin", "Sales.Auditor", "Sales.Manager", "Sales.User"], roles.Keys.Order(StringComparer.Ordinal));
        Assert.True(roles["Sales.User"].IsAdministrative);
        Assert.True(roles["Sales.User"].IsCodeDefined);
        Assert.NotEqual(oldHashes[2], roles["Sales.User"].CodeHash);
        // A role the code no longer defines stays, as data.
        Assert.False(roles["Sales.Admin"].IsCodeDefined);
        Assert.Null(roles["Sales.Admin"].CodeHash);
        var edges = read.Query<SpoRoleImplies>().ToList().Select(e => (e.Role.Name, e.ImpliedRole.Name)).ToArray();
        // Sales.Manager -> Sales.User was the code's and is gone; Sales.Admin -> Sales.Manager is now an edge of a data role and stays.
        Assert.Equal([("Sales.Admin", "Sales.Manager"), ("Sales.Auditor", "Sales.User")], edges.Order().ToArray());

        // The demoted role is an ordinary data role now.
        roles["Sales.Admin"].Name = "Sales.Admin.Old";
        await read.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task ADataRoleWithTheNameOfACodeRoleBecomesTheCodeRole()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        using (var space = SystemSpace(factory, TenantA))
        {
            NewRole(space, "Sales.User").IsAdministrative = true;
            NewRole(space, "Mine");
            await space.CommitChangesAsync();
        }

        await SpoSecurity.Create(definition, factory).SeedRolesAsync(TenantA);

        using var read = SystemSpace(factory, TenantA);
        var roles = read.Query<SpoRole>().ToList().ToDictionary(r => r.Name);
        Assert.Equal(4, roles.Count);
        Assert.True(roles["Sales.User"].IsCodeDefined);
        Assert.False(roles["Sales.User"].IsAdministrative);
        Assert.False(roles["Mine"].IsCodeDefined);
    }

    [ConformanceFact]
    public async Task ACodeDefinedRoleCannotBeChangedThroughDataButADataRoleCan()
    {
        var (definition, factory, _) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        using var space = SystemSpace(factory, TenantA);
        var user = space.Query<SpoRole>().Single(r => r.Name == "Sales.User");
        var mine = NewRole(space, "Mine");
        await space.CommitChangesAsync();

        user.IsAdministrative = true;
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        user.IsAdministrative = false;
        user.Name = "Renamed";
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        space.Rollback();

        space.Delete(space.Query<SpoRole>().Single(r => r.Name == "Sales.User"));
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        space.Rollback();

        // A data role cannot say it is code-defined, nor carry a code hash.
        var fake = NewRole(space, "Fake");
        fake.IsCodeDefined = true;
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        space.Rollback();

        // The edges that start at a code role are the code's; a data role may imply a code role.
        var codeRole = space.Query<SpoRole>().Single(r => r.Name == "Sales.User");
        var dataRole = space.Query<SpoRole>().Single(r => r.Name == "Mine");
        Edge(space, codeRole, dataRole);
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        space.Rollback();
        var codeEdge = space.Query<SpoRoleImplies>().ToList().First(e => e.Role.Name == "Sales.Manager");
        space.Delete(codeEdge);
        error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal([SpoSecurityException.CodeRoleLocked], Codes(error));
        space.Rollback();

        Edge(space, space.Query<SpoRole>().Single(r => r.Name == "Mine"), space.Query<SpoRole>().Single(r => r.Name == "Sales.User"));
        space.Query<SpoRole>().Single(r => r.Name == "Mine").IsAdministrative = true;
        await space.CommitChangesAsync();
        Assert.NotNull(mine);
    }

    // ---- role definitions in code ----

    [ConformanceFact]
    public void RolesInCodeAreCheckedWhenTheModelIsBuilt()
    {
        static SpoSecurityException Build(Action<SpoSecurityRolesBuilder> roles) =>
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().Roles(roles)));

        Assert.All(
            new[]
            {
                Build(r => r.Add(" ")),
                Build(r => r.Add(new string('a', 251))),
                Build(r => { r.Add("A"); r.Add("A"); }),
                Build(r => { r.Add("A"); r.Add("a"); }),
                Build(r => r.Add("A", implies: "Missing")),
                Build(r => r.Add("A", implies: "A")),
                Build(r => { r.Add("A", implies: "B"); r.Add("B", implies: "C"); r.Add("C", implies: "A"); }),
            },
            e => Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, e.Code));
        // Several calls add up, and an implied role may come from an earlier call.
        _ = new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().Roles(r => r.Add("A")).Roles(r => r.Add("B", implies: "A")));
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid,
            Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.Roles(r => r.Add("A")).Roles(r => r.Add("A")))).Code);
    }

    // ---- resolving the roles of a context ----

    private SecurityService Service(SpoModelDefinition definition, ISpoObjectSpaceFactory factory) => (SecurityService)SpoSecurity.Create(definition, factory);

    [ConformanceFact]
    public async Task AnExternalIdentityGetsItsNamedRolesAndTheRolesTheyImply()
    {
        var (definition, factory, security) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        using (var space = SystemSpace(factory, TenantA))
        {
            NewRole(space, "Data.Role");
            await space.CommitChangesAsync();
        }

        var service = Service(definition, factory);
        var manager = security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Sales.Manager"] });
        var resolved = await service.ResolveRolesAsync(manager);
        Assert.Equal(["Sales.Manager", "Sales.User"], resolved.Names.Order(StringComparer.Ordinal));
        Assert.False(resolved.HoldsAdministrative);
        Assert.Empty(resolved.UnknownNames);

        var admin = security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Sales.Admin", "Data.Role"] });
        resolved = await service.ResolveRolesAsync(admin);
        Assert.Equal(["Data.Role", "Sales.Admin", "Sales.Manager", "Sales.User"], resolved.Names.Order(StringComparer.Ordinal));
        Assert.True(resolved.HoldsAdministrative);
        Assert.Equal(4, resolved.RoleIds.Count);
    }

    [ConformanceFact]
    public async Task AnUnknownNameAndANameThatDiffersOnlyByCaseGrantNothingAndAreTracedByName()
    {
        var (definition, factory, security) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        var service = Service(definition, factory);
        trace.Clear();

        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["sales.user", "SALES.MANAGER", "Nope", "Sales.User"] });
        var resolved = await service.ResolveRolesAsync(context);

        Assert.Equal(["Sales.User"], resolved.Names);
        Assert.Equal(["Nope", "SALES.MANAGER", "sales.user"], resolved.UnknownNames.Order(StringComparer.Ordinal));
        var traced = trace.Entries.Where(e => e.Id == SpoTraceEvent.SecurityRoleUnknown).Select(e => e.Message!).ToList();
        Assert.Equal(3, traced.Count);
        Assert.Contains(traced, m => m.Contains("'Nope'", StringComparison.Ordinal));
        Assert.Contains(traced, m => m.Contains("'sales.user'", StringComparison.Ordinal));
        // Only the unknown names are in the trace, not the roles that matched.
        Assert.DoesNotContain(traced, m => m.Contains("'Sales.User'", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task AContextWithOnlyUnknownNamesHoldsNoRoleAndIsNotAnError()
    {
        var (definition, factory, security) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        var service = Service(definition, factory);

        var resolved = await service.ResolveRolesAsync(security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Ghost"] }));
        Assert.Empty(resolved.RoleIds);
        Assert.Empty(resolved.Names);
        Assert.False(resolved.HoldsAdministrative);

        resolved = await service.ResolveRolesAsync(security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA }));
        Assert.Empty(resolved.RoleIds);
        // A tenant that was never seeded has no roles: every name is unknown there.
        resolved = await service.ResolveRolesAsync(security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantB, Roles = ["Sales.User"] }));
        Assert.Empty(resolved.RoleIds);
        Assert.Equal(["Sales.User"], resolved.UnknownNames);
    }

    [ConformanceFact]
    public async Task TheRolesOfAnExternalIdentityApplyToEveryAllowedCompany()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true, companyMode: true, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(TenantA);
        var service = Service(definition, factory);
        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Sales.Manager"], AllowedCompanyIds = [CompanyA, CompanyB] })
            .WithCompany(CompanyA);

        var forA = await service.ResolveRolesAsync(context, CompanyA);
        var forB = await service.ResolveRolesAsync(context, CompanyB);
        var none = await service.ResolveRolesAsync(context);

        Assert.Equal(["Sales.Manager", "Sales.User"], forA.Names.Order(StringComparer.Ordinal));
        Assert.Equal(forA.RoleIds, forB.RoleIds);
        Assert.Equal(forA.RoleIds, none.RoleIds);
    }

    [ConformanceFact]
    public async Task AResolutionRefusesAContextOfAnotherService()
    {
        var (definition, factory, _) = await SeededAsync(SecurityCase.External);
        using var _1 = factory;
        var other = SpoSecurity.Create(Builder(SecurityCase.External, tenantMode: true).Define());
        var foreign = other.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Sales.User"] });
        var error = await Assert.ThrowsAsync<SpoSecurityException>(() => Service(definition, factory).ResolveRolesAsync(foreign));
        Assert.Equal(SpoSecurityException.ContextRefused, error.Code);
    }

    [ConformanceFact]
    public async Task ABuiltInUserHoldsTheRolesAssignedForTheCompanyAndThoseForEveryCompany()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true, companyMode: true, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(TenantA);
        var userKey = await CreateUserAsync(definition, factory, TenantA, "ana", CompanyA);
        using (var space = SystemSpace(factory, TenantA))
        {
            var user = space.GetObjectByKey<SpoUser>(userKey)!;
            foreach (var company in new[] { CompanyA, CompanyB })
            {
                var row = space.CreateObject<SpoUserCompany>();
                row.User = user;
                row.Company = company;
            }

            // Sales.Manager for company A only; Sales.User for every company.
            Assign(space, user, "Sales.Manager", CompanyA);
            Assign(space, user, "Sales.User", Guid.Empty);
            await space.CommitChangesAsync();
        }

        Guid stamp;
        using (var space = SystemSpace(factory, TenantA))
            stamp = space.GetObjectByKey<SpoUser>(userKey)!.SecurityStamp;
        var context = await security.CreateContextAsync(TenantA, userKey, stamp, CompanyA);
        var service = Service(definition, factory);

        var forA = await service.ResolveRolesAsync(context, CompanyA);
        var forB = await service.ResolveRolesAsync(context, CompanyB);
        var current = await service.ResolveRolesAsync(context);
        var withoutCompany = await service.ResolveRolesAsync(await security.CreateContextAsync(TenantA, userKey, stamp, null));

        Assert.Equal(["Sales.Manager", "Sales.User"], forA.Names.Order(StringComparer.Ordinal));
        Assert.Equal(["Sales.User"], forB.Names);
        // The current company of the context is the default.
        Assert.Equal(forA.RoleIds, current.RoleIds);
        Assert.Equal(["Sales.User"], withoutCompany.Names);
        Assert.Empty(forA.UnknownNames);
    }

    private static void Assign(ISpoObjectSpace space, SpoUser user, string role, Guid company)
    {
        var row = space.CreateObject<SpoUserRole>();
        row.User = user;
        row.Role = space.Query<SpoRole>().Single(r => r.Name == role);
        row.Company = company;
    }

    [ConformanceFact]
    public async Task AUserWithoutAssignmentsHoldsNoRole()
    {
        var definition = Builder(SecurityCase.BuiltIn, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        var key = await CreateUserAsync(definition, factory, null, "ana");
        Guid stamp;
        using (var space = SystemSpace(factory))
            stamp = space.GetObjectByKey<SpoUser>(key)!.SecurityStamp;
        var resolved = await Service(definition, factory).ResolveRolesAsync(await security.CreateContextAsync(null, key, stamp));
        Assert.Empty(resolved.RoleIds);
    }

    // ---- messages ----

    [ConformanceFact]
    public void TheNewMessagesComeInFourLanguages()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var texts = new List<string>();
            foreach (var name in new[] { "en", "de", "es", "hr" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                texts.Add(Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.Roles(r => r.Add("A", implies: "B")))).Message);
                texts.Add(SecurityMessages.CodeRoleLocked);
                texts.Add(SecurityMessages.RoleCycle);
                texts.Add(SecurityMessages.TenantMismatch);
                texts.Add(SecurityMessages.NameBlank);
                texts.Add(SecurityMessages.SeedNeedsFactory);
                texts.Add(SecurityMessages.TraceRoleUnknown("x"));
            }

            Assert.Equal(28, texts.Distinct().Count());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    // ---- code roles stay code (card P1.F14.18) ----

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepointingASavedImpliedRoleEdgeIsRefused(bool asyncCommit)
    {
        var definition = Builder(SecurityCase.External, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        Guid dataEdgeId;
        Guid codeEdgeId;
        using (var setup = SystemSpace(factory))
        {
            var a = NewRole(setup, "Data.A");
            var b = NewRole(setup, "Data.B");
            NewRole(setup, "Data.C");
            var dataEdge = Edge(setup, a, b);
            await setup.CommitChangesAsync();
            dataEdgeId = dataEdge.Id;
            codeEdgeId = setup.Query<SpoRoleImplies>().ToList().Single(e => e.Role.Name == "Sales.Manager").Id;
        }

        async Task<string[]> RejectAsync(ISpoObjectSpace space)
        {
            var err = asyncCommit
                ? await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync())
                : Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
            return Codes(err);
        }

        // Repointing Role on a code role's saved edge to a data role is refused with SPO1303.
        using (var space = SystemSpace(factory))
        {
            var edge = space.Query<SpoRoleImplies>().Single(e => e.Id == codeEdgeId);
            edge.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.A");
            Assert.Contains(SpoSecurityException.RoleDefinitionInvalid, await RejectAsync(space));
        }

        // Repointing Role or ImpliedRole on a data role's saved edge is refused with SPO1303.
        using (var space = SystemSpace(factory))
        {
            var edge = space.Query<SpoRoleImplies>().Single(e => e.Id == dataEdgeId);
            edge.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.C");
            Assert.Contains(SpoSecurityException.RoleDefinitionInvalid, await RejectAsync(space));
        }
        using (var space = SystemSpace(factory))
        {
            var edge = space.Query<SpoRoleImplies>().Single(e => e.Id == dataEdgeId);
            edge.ImpliedRole = space.Query<SpoRole>().Single(r => r.Name == "Data.C");
            Assert.Contains(SpoSecurityException.RoleDefinitionInvalid, await RejectAsync(space));
        }

        // Mutating a code role's edge in memory to a data role before Delete still refuses with SPO1301.
        using (var space = SystemSpace(factory))
        {
            var edge = space.Query<SpoRoleImplies>().Single(e => e.Id == codeEdgeId);
            edge.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.A");
            space.Delete(edge);
            Assert.Contains(SpoSecurityException.CodeRoleLocked, await RejectAsync(space));
        }
    }

    [ConformanceFact]
    public async Task SeederRepairsTamperedCodeRoleEdgesEvenWhenCodeHashMatches()
    {
        var definition = Builder(SecurityCase.External, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        Guid extraRoleId;
        Guid userRoleId;
        using (var space = SystemSpace(factory))
        {
            var extra = NewRole(space, "Data.Extra");
            await space.CommitChangesAsync();
            extraRoleId = extra.Id;
            userRoleId = space.Query<SpoRole>().Single(r => r.Name == "Sales.User").Id;
        }

        // Delete a code-role edge bypassing hooks via a seeded space, leaving spo_role.CodeHash untouched.
        using (var space = SystemSpace(factory))
        {
            SeedMarker.Mark(space);
            var edge = space.Query<SpoRoleImplies>().ToList().Single(e => e.Role.Name == "Sales.Manager");
            space.Delete(edge);
            var rogue = Edge(space, space.GetObjectByKey<SpoRole>(userRoleId)!, space.GetObjectByKey<SpoRole>(extraRoleId)!);
            await space.CommitChangesAsync();
            Assert.NotEqual(Guid.Empty, rogue.Id);
        }

        // SeedRolesAsync's IsCurrentAsync compares stored edges with code's Implies and repairs them.
        await security.SeedRolesAsync(null);

        using (var verify = SystemSpace(factory))
        {
            var edges = verify.Query<SpoRoleImplies>().ToList().Select(e => (e.Role.Name, e.ImpliedRole.Name)).Order().ToArray();
            Assert.Equal([("Sales.Admin", "Sales.Manager"), ("Sales.Manager", "Sales.User")], edges);
        }
    }

    [ConformanceFact]
    public async Task SeederTakesOverADataRoleWhoseNameDiffersOnlyByCase()
    {
        var firstDef = Builder(SecurityCase.BuiltIn).Define();
        Guid dataRoleId;
        Guid userId;
        using (var factory1 = Factory(firstDef))
        {
            using var setup = SystemSpace(factory1);
            var dataRole = NewRole(setup, "sales.user");
            var user = setup.CreateObject<SpoUser>();
            user.UserName = "ana";
            user.IsActive = true;
            var assign = setup.CreateObject<SpoUserRole>();
            assign.User = user;
            assign.Role = dataRole;
            assign.Company = Guid.Empty;
            await setup.CommitChangesAsync();
            dataRoleId = dataRole.Id;
            userId = user.Id;
        }

        var secondDef = Builder(SecurityCase.BuiltIn, roles: SalesRoles).Define();
        using var factory2 = Factory(secondDef);
        var security = SpoSecurity.Create(secondDef, factory2);
        await security.SeedRolesAsync(null);

        using (var verify = SystemSpace(factory2))
        {
            var role = verify.GetObjectByKey<SpoRole>(dataRoleId)!;
            Assert.Equal("Sales.User", role.Name);
            Assert.True(role.IsCodeDefined);
            Assert.NotNull(role.CodeHash);
            Assert.Single(verify.Query<SpoRole>().ToList(), r => string.Equals(r.Name, "Sales.User", StringComparison.OrdinalIgnoreCase));
            var assignment = verify.Query<SpoUserRole>().Single(a => a.User.Id == userId);
            Assert.Equal(dataRoleId, assignment.RoleId);
        }
    }

    [ConformanceFact]
    public void CodeRoleNamesDifferingOnlyByCaseAreRefusedAtBuild()
    {
        var caseErr = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(o => o.Roles(r =>
            {
                r.Add("Sales.User");
                r.Add("sales.user");
            })));
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, caseErr.Code);

        var unicodeErr = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(o => o.Roles(r =>
            {
                r.Add("Jérôme");
                r.Add("Je\u0301ro\u0302me");
            })));
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, unicodeErr.Code);
    }

    // ---- revocation invariants (card P1.F14.19) ----

    private static async Task CommitAsync(ISpoObjectSpace space, bool asyncCommit)
    {
        if (asyncCommit)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static async Task<string[]> RejectAsync(ISpoObjectSpace space, bool asyncCommit)
    {
        var err = asyncCommit
            ? await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        return Codes(err);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserRoleAndUserCompanyUserCannotChangeAfterInsert(bool asyncCommit)
    {
        var definition = Builder(SecurityCase.BuiltIn, companyMode: true, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        Guid aliceId;
        Guid bobId;
        Guid assignId;
        Guid companyLinkId;
        using (var setup = SystemSpace(factory))
        {
            var alice = setup.CreateObject<SpoUser>();
            alice.UserName = "alice";
            alice.IsActive = true;
            var bob = setup.CreateObject<SpoUser>();
            bob.UserName = "bob";
            bob.IsActive = true;

            var link = setup.CreateObject<SpoUserCompany>();
            link.User = alice;
            link.Company = CompanyA;

            var assign = setup.CreateObject<SpoUserRole>();
            assign.User = alice;
            assign.Role = setup.Query<SpoRole>().Single(r => r.Name == "Sales.User");
            assign.Company = CompanyA;

            await setup.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            assignId = assign.Id;
            companyLinkId = link.Id;
        }

        using (var space = SystemSpace(factory))
        {
            var assign = space.GetObjectByKey<SpoUserRole>(assignId)!;
            assign.User = space.GetObjectByKey<SpoUser>(bobId)!;
            Assert.Contains(SpoSecurityException.AssignmentUserImmutable, await RejectAsync(space, asyncCommit));
        }

        using (var space = SystemSpace(factory))
        {
            var link = space.GetObjectByKey<SpoUserCompany>(companyLinkId)!;
            link.User = space.GetObjectByKey<SpoUser>(bobId)!;
            Assert.Contains(SpoSecurityException.AssignmentUserImmutable, await RejectAsync(space, asyncCommit));
        }

        Assert.NotEqual(Guid.Empty, aliceId);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerSetSecurityStampNeverSuppressesRotation(bool asyncCommit)
    {
        var definition = Builder(SecurityCase.BuiltIn, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        Guid aliceId;
        Guid assignId;
        using (var setup = SystemSpace(factory))
        {
            var alice = setup.CreateObject<SpoUser>();
            alice.UserName = "alice";
            alice.IsActive = true;
            var assign = setup.CreateObject<SpoUserRole>();
            assign.User = alice;
            assign.Role = setup.Query<SpoRole>().Single(r => r.Name == "Sales.User");
            assign.Company = Guid.Empty;
            await setup.CommitChangesAsync();
            aliceId = alice.Id;
            assignId = assign.Id;
        }

        // Caller sets SecurityStamp explicitly while deactivating: rotation must still overwrite it.
        var callerStamp1 = Guid.CreateVersion7();
        Guid afterDeactivate;
        using (var space = SystemSpace(factory))
        {
            var alice = space.GetObjectByKey<SpoUser>(aliceId)!;
            var before = alice.SecurityStamp;
            alice.SecurityStamp = callerStamp1;
            alice.IsActive = false;
            await CommitAsync(space, asyncCommit);
            afterDeactivate = alice.SecurityStamp;
            Assert.NotEqual(before, afterDeactivate);
            Assert.NotEqual(callerStamp1, afterDeactivate);
        }

        // Caller clears SecurityStamp to Guid.Empty while reactivating: fresh non-empty stamp.
        using (var space = SystemSpace(factory))
        {
            var alice = space.GetObjectByKey<SpoUser>(aliceId)!;
            alice.SecurityStamp = Guid.Empty;
            alice.IsActive = true;
            await CommitAsync(space, asyncCommit);
            Assert.NotEqual(Guid.Empty, alice.SecurityStamp);
            Assert.NotEqual(afterDeactivate, alice.SecurityStamp);
        }

        // Caller sets SecurityStamp explicitly while deleting a role assignment: rotation must still overwrite it.
        var callerStamp2 = Guid.CreateVersion7();
        using (var space = SystemSpace(factory))
        {
            var alice = space.GetObjectByKey<SpoUser>(aliceId)!;
            var before = alice.SecurityStamp;
            alice.SecurityStamp = callerStamp2;
            space.Delete(space.GetObjectByKey<SpoUserRole>(assignId)!);
            await CommitAsync(space, asyncCommit);
            Assert.NotEqual(before, alice.SecurityStamp);
            Assert.NotEqual(callerStamp2, alice.SecurityStamp);
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecurityVersionCounterOnlyGrowsAndRowCannotBeDeleted(bool asyncCommit)
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);

        // Counter < 1 on insert is refused (SPO1347).
        foreach (var bad in new long[] { 0, -5 })
        {
            using var space = SystemSpace(factory);
            var v = space.CreateObject<SpoSecurityVersion>();
            v.Tenant = Guid.Empty;
            v.Counter = bad;
            Assert.Contains(SpoSecurityException.SecurityVersionInvalid, await RejectAsync(space, asyncCommit));
        }

        // Valid insert with Counter = 5 succeeds.
        Guid versionId;
        using (var space = SystemSpace(factory))
        {
            var v = space.CreateObject<SpoSecurityVersion>();
            v.Tenant = Guid.Empty;
            v.Counter = 5;
            await CommitAsync(space, asyncCommit);
            versionId = v.Id;
        }

        // Decreasing Counter is refused (SPO1347).
        using (var space = SystemSpace(factory))
        {
            var v = space.GetObjectByKey<SpoSecurityVersion>(versionId)!;
            v.Counter = 4;
            Assert.Contains(SpoSecurityException.SecurityVersionInvalid, await RejectAsync(space, asyncCommit));
        }

        // Increasing Counter succeeds.
        using (var space = SystemSpace(factory))
        {
            var v = space.GetObjectByKey<SpoSecurityVersion>(versionId)!;
            v.Counter = 6;
            await CommitAsync(space, asyncCommit);
        }

        // Deleting the version row is always refused (SPO1347).
        using (var space = SystemSpace(factory))
        {
            space.Delete(space.GetObjectByKey<SpoSecurityVersion>(versionId)!);
            Assert.Contains(SpoSecurityException.SecurityVersionInvalid, await RejectAsync(space, asyncCommit));
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteHooksOfUserRoleAndUserCompanyTouchStoredOriginalUser(bool asyncCommit)
    {
        var definition = Builder(SecurityCase.BuiltIn, companyMode: true, roles: SalesRoles).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        Guid aliceId;
        Guid bobId;
        Guid assignId;
        Guid linkId;
        Guid aliceStamp0;
        Guid bobStamp0;
        using (var setup = SystemSpace(factory))
        {
            var alice = setup.CreateObject<SpoUser>();
            alice.UserName = "alice";
            alice.IsActive = true;
            var bob = setup.CreateObject<SpoUser>();
            bob.UserName = "bob";
            bob.IsActive = true;
            var link = setup.CreateObject<SpoUserCompany>();
            link.User = alice;
            link.Company = CompanyA;
            var assign = setup.CreateObject<SpoUserRole>();
            assign.User = alice;
            assign.Role = setup.Query<SpoRole>().Single(r => r.Name == "Sales.User");
            assign.Company = CompanyA;
            await setup.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            assignId = assign.Id;
            linkId = link.Id;
            aliceStamp0 = alice.SecurityStamp;
            bobStamp0 = bob.SecurityStamp;
        }

        // Mutate assignment.User = bob in memory before Delete: alice (stored original user) must be rotated, not bob.
        Guid aliceStamp1;
        using (var space = SystemSpace(factory))
        {
            var assign = space.GetObjectByKey<SpoUserRole>(assignId)!;
            assign.User = space.GetObjectByKey<SpoUser>(bobId)!;
            space.Delete(assign);
            await CommitAsync(space, asyncCommit);
        }
        using (var check = SystemSpace(factory))
        {
            aliceStamp1 = check.GetObjectByKey<SpoUser>(aliceId)!.SecurityStamp;
            Assert.NotEqual(aliceStamp0, aliceStamp1);
            Assert.Equal(bobStamp0, check.GetObjectByKey<SpoUser>(bobId)!.SecurityStamp);
        }

        // Same for SpoUserCompany: mutate link.User = bob in memory before Delete.
        using (var space = SystemSpace(factory))
        {
            var link = space.GetObjectByKey<SpoUserCompany>(linkId)!;
            link.User = space.GetObjectByKey<SpoUser>(bobId)!;
            space.Delete(link);
            await CommitAsync(space, asyncCommit);
        }
        using (var check = SystemSpace(factory))
        {
            Assert.NotEqual(aliceStamp1, check.GetObjectByKey<SpoUser>(aliceId)!.SecurityStamp);
            Assert.Equal(bobStamp0, check.GetObjectByKey<SpoUser>(bobId)!.SecurityStamp);
        }
    }
}
