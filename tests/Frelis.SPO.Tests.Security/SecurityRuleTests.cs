using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Rules as data (card P1.F14.4, D-89, D-149) on every provider, in both modes: access rules and their criteria, protected fields and member grants, named
/// operations, the roles' rules defined in code, who may change security data, and role names that differ only by case.
/// </summary>
public abstract class SecurityRuleTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid EmployeeId = RuleEmployee.SpoMetadata.Id.Value;
    private static readonly Guid AssetId = RuleAsset.SpoMetadata.Id.Value;
    private static readonly Guid VehicleId = RuleVehicle.SpoMetadata.Id.Value;

    private readonly RecordingTrace trace = new();

    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security, Guid? tenant) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        internal Guid? Tenant { get; } = tenant;

        internal SecurityService Service => (SecurityService)Security;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private ISpoObjectSpaceFactory Factory(SpoModelDefinition definition)
    {
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
    }

    /// <summary>A model with the three rule classes and the roles every test uses: an administrator, a manager (only <c>security.manage</c>) and a clerk (reads employees).</summary>
    private async Task<Env> MakeAsync(SecurityCase shape, bool tenantMode = false, bool companyMode = false, Action<SpoSecurityRolesBuilder>? roles = null,
        Action<SpoSecurityOptions>? options = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                r.Add("Test.Admin").Administrative();
                r.Add("Test.Manager").AllowOperation("security.manage");
                r.Add("Test.Clerk").Allow<RuleEmployee>(SpoOperations.Read);
                roles?.Invoke(r);
            });
            options?.Invoke(o);
        }).AddModule<RuleModelModule>().UseTrace(trace);
        if (tenantMode)
            builder.UseTenantMode();
        if (companyMode)
            builder.UseCompanyMode();
        var definition = builder.Define();
        var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var tenant = tenantMode ? TenantA : (Guid?)null;
        await security.SeedRolesAsync(tenant);
        return new Env(definition, factory, security, tenant);
    }

    private static ISpoObjectSpace SystemSpace(Env env) =>
        env.Tenant is { } t ? env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(t)) : env.Factory.CreateSystemObjectSpace("test");

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) =>
        env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private async Task<SpoSecurityContext> ActorAsync(Env env, params string[] roles)
    {
        if (env.Definition.Options.ContextAdmission is SecurityRealm { IsExternal: true })
            return env.Security.CreateContext(new SpoExternalIdentity { UserId = "u-" + string.Join('+', roles), TenantId = env.Tenant, Roles = roles });
        // Built-in: a user with one assignment per role, made by onboarding (a system ObjectSpace).
        using var space = SystemSpace(env);
        var user = space.CreateObject<SpoUser>();
        user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
        user.IsActive = true;
        foreach (var role in roles)
        {
            var assignment = space.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = space.Query<SpoRole>().Single(r => r.Name == role);
            assignment.Company = Guid.Empty;
        }
        await space.CommitChangesAsync();
        return await env.Security.CreateContextAsync(env.Tenant, user.Id, user.SecurityStamp);
    }

    private static SpoRole DataRole(ISpoObjectSpace space, string name)
    {
        var role = space.CreateObject<SpoRole>();
        role.Name = name;
        return role;
    }

    private static string[] Codes(SpoCommitRejectedException error) => [.. error.Rejections.Select(r => r.Code)];

    private static async Task<string[]> RejectedAsync(ISpoObjectSpace space)
    {
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        return Codes(error);
    }

    private static long Version(Env env)
    {
        using var space = SystemSpace(env);
        return space.Query<SpoSecurityVersion>().Single().Counter;
    }

    private static int FieldNumber(string name) => RuleEmployee.SpoMetadata.Properties.Single(p => p.ClrName == name).Number;

    // ---- who may change security data ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task OnlyAnAdministrativeRoleOrSecurityManageChangesARule(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, tenantMode: true,
            roles: r => r.Add("Test.RuleReader").Allow<SpoRole>(SpoOperations.All).Allow<SpoAccessRule>(SpoOperations.All));
        Guid role;
        using (var setup = SystemSpace(env))
        {
            role = DataRole(setup, "Data.Role").Id;
            await setup.CommitChangesAsync();
        }
        var before = Version(env);

        // A role with full rules on the rule tables but no security.manage is refused: the data check asks for the right to change security data, whatever
        // type grant the context holds (card P1.F14.6 lets it read the rows).
        using (var space = Open(env, await ActorAsync(env, "Test.RuleReader")))
        {
            var rule = space.CreateObject<SpoAccessRule>();
            rule.Role = space.Query<SpoRole>().Single(r => r.Id == role);
            rule.EntityId = EmployeeId;
            rule.Operations = (int)SpoOperations.Read;
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(space));
        }
        // A context that names no known role holds nothing: it cannot even read the roles (D-178 (1)), and a new role of its own is refused.
        using (var space = Open(env, shape == SecurityCase.External
            ? env.Security.CreateContext(new SpoExternalIdentity { UserId = "u", TenantId = TenantA, Roles = ["Nobody"] })
            : await ActorAsync(env)))
        {
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.Query<SpoRole>().ToListAsync());
            Assert.Equal(SpoAccessDeniedException.TypeNotGranted, denied.ReasonCode);
            DataRole(space, "Data.Sneaky");
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(space));
        }
        Assert.Equal(before, Version(env));

        foreach (var holder in new[] { "Test.Manager", "Test.Admin" })
        {
            using var space = Open(env, await ActorAsync(env, holder));
            var rule = space.CreateObject<SpoAccessRule>();
            rule.Role = space.Query<SpoRole>().Single(r => r.Id == role);
            rule.EntityId = EmployeeId;
            rule.Operations = (int)SpoOperations.Read;
            await space.CommitChangesAsync();
        }
        Assert.Equal(before + 2, Version(env));

        // Deleting is a change too.
        using (var space = Open(env, await ActorAsync(env, "Test.RuleReader")))
        {
            foreach (var rule in space.Query<SpoAccessRule>().Where(r => r.Role.Id == role).ToList())
                space.Delete(rule);
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(space));
        }
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            foreach (var rule in space.Query<SpoAccessRule>().Where(r => r.Role.Id == role).ToList())
                space.Delete(rule);
            await space.CommitChangesAsync();
        }
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ASecurityManagerCannotMakeAnAdministrativeRoleReachable(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using (var setup = SystemSpace(env))
        {
            var admin = setup.Query<SpoRole>().Single(r => r.Name == "Test.Admin");
            var wrapper = DataRole(setup, "Data.Wrapper");
            DataRole(setup, "Data.Plain");
            var edge = setup.CreateObject<SpoRoleImplies>();
            edge.Role = wrapper;
            edge.ImpliedRole = admin;
            await setup.CommitChangesAsync();
        }

        async Task<string[]> ManagerAttemptAsync(Action<ISpoObjectSpace> change)
        {
            using var space = Open(env, await ActorAsync(env, "Test.Manager"));
            change(space);
            return await RejectedAsync(space);
        }

        // An implied edge to the administrative role, or to a role that reaches it.
        Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space => Edge(space, "Data.Plain", "Test.Admin")));
        Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space => Edge(space, "Data.Plain", "Data.Wrapper")));
        // A role made administrative, and security.manage granted to a role.
        Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space =>
            space.Query<SpoRole>().Single(r => r.Name == "Data.Plain").IsAdministrative = true));
        Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space => Grant(space, "Data.Plain", "security.manage")));
        Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space =>
        {
            var plain = DataRole(space, "Data.Born.Administrative");
            plain.IsAdministrative = true;
        }));
        if (shape == SecurityCase.BuiltIn)
        {
            // Assigning the administrative role, or one that reaches it.
            Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space => Assign(space, "Test.Admin")));
            Assert.Contains(SpoSecurityException.AdministratorRequired, await ManagerAttemptAsync(space => Assign(space, "Data.Wrapper")));
        }

        // What does not reach the administrative role is the manager's to change.
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            Edge(space, "Data.Plain", "Test.Clerk");
            Grant(space, "Data.Plain", "invoices.post");
            if (shape == SecurityCase.BuiltIn)
                Assign(space, "Test.Clerk");
            await space.CommitChangesAsync();
        }

        // An administrator may do all of it.
        using (var space = Open(env, await ActorAsync(env, "Test.Admin")))
        {
            Edge(space, "Data.Plain", "Test.Admin");
            Grant(space, "Data.Plain", "security.manage");
            space.Query<SpoRole>().Single(r => r.Name == "Data.Plain").IsAdministrative = true;
            if (shape == SecurityCase.BuiltIn)
                Assign(space, "Data.Wrapper");
            await space.CommitChangesAsync();
        }

        static void Edge(ISpoObjectSpace space, string from, string to)
        {
            var edge = space.CreateObject<SpoRoleImplies>();
            edge.Role = space.Query<SpoRole>().Single(r => r.Name == from);
            edge.ImpliedRole = space.Query<SpoRole>().Single(r => r.Name == to);
        }

        static void Grant(ISpoObjectSpace space, string role, string name)
        {
            var grant = space.CreateObject<SpoOperationGrant>();
            grant.Role = space.Query<SpoRole>().Single(r => r.Name == role);
            grant.Operation = name;
        }

        static void Assign(ISpoObjectSpace space, string role)
        {
            var assignment = space.CreateObject<SpoUserRole>();
            assignment.User = space.CreateObject<SpoUser>();
            assignment.User.UserName = "x-" + Guid.CreateVersion7().ToString("N");
            assignment.User.IsActive = true;
            assignment.Role = space.Query<SpoRole>().Single(r => r.Name == role);
            assignment.Company = Guid.Empty;
        }
    }

    [ConformanceFact]
    public async Task AContextNamingOnlySecurityManageCannotMakeARoleImplyTheAdministrativeRoleButOneNamingItCan()
    {
        using var env = await MakeAsync(SecurityCase.External, tenantMode: true);
        using (var setup = SystemSpace(env))
        {
            DataRole(setup, "Data.X");
            await setup.CommitChangesAsync();
        }

        void Imply(ISpoObjectSpace space)
        {
            var edge = space.CreateObject<SpoRoleImplies>();
            edge.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.X");
            edge.ImpliedRole = space.Query<SpoRole>().Single(r => r.Name == "Test.Admin");
        }

        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            Imply(space);
            Assert.Contains(SpoSecurityException.AdministratorRequired, await RejectedAsync(space));
        }
        // The roles of the context are the application's word (documented): naming the administrative role holds it.
        using (var space = Open(env, await ActorAsync(env, "Test.Admin")))
        {
            Imply(space);
            await space.CommitChangesAsync();
        }
        // The roles of other tenants or unknown names grant nothing.
        using (var space = Open(env, await ActorAsync(env, "test.admin")))
        {
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(DataRoleSpace(space, "Data.Y")));
        }

        static ISpoObjectSpace DataRoleSpace(ISpoObjectSpace space, string name)
        {
            DataRole(space, name);
            return space;
        }
    }

    // ---- named operations ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task OperationNamesOutsideTheGrammarAreRefusedAndHostileOnesStayData(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        string[] refused =
        [
            "", " ", "Invoices.Post", "invoices post", "invoices/post", "invoices.post;", "x'; DROP TABLE spo_operation_grant;--", "a\nb", "ü", new string('a', 129),
            "security.manage ",
        ];
        foreach (var name in refused)
        {
            using var space = SystemSpace(env);
            var grant = space.CreateObject<SpoOperationGrant>();
            grant.Role = space.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
            grant.Operation = name;
            Assert.Contains(SpoSecurityException.OperationNameInvalid, await RejectedAsync(space));
        }

        string[] accepted = ["a", "invoices.post", "a-b_c.1", new string('a', 128), "x--sql"];
        using (var space = SystemSpace(env))
        {
            var role = DataRole(space, "x'; DROP TABLE spo_role;--");
            foreach (var name in accepted)
            {
                var grant = space.CreateObject<SpoOperationGrant>();
                grant.Role = role;
                grant.Operation = name;
            }
            await space.CommitChangesAsync();
        }
        using (var space = SystemSpace(env))
        {
            Assert.Equal(accepted.Order(StringComparer.Ordinal), space.Query<SpoOperationGrant>().Where(g => g.Role.Name == "x'; DROP TABLE spo_role;--").ToList()
                .Select(g => g.Operation).Order(StringComparer.Ordinal));
            Assert.NotEmpty(space.Query<SpoRole>().ToList());
        }
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task HasPermissionAnswersNamedOperationsThroughImpliedRolesAndAdministrativeRoles(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, roles: r =>
        {
            r.Add("Test.Poster").AllowOperation("invoices.post");
            r.Add("Test.Lead", implies: "Test.Poster");
        });
        var security = env.Security;
        Assert.True(await security.HasPermissionAsync(await ActorAsync(env, "Test.Poster"), "invoices.post"));
        Assert.True(await security.HasPermissionAsync(await ActorAsync(env, "Test.Lead"), "invoices.post"));
        Assert.False(await security.HasPermissionAsync(await ActorAsync(env, "Test.Clerk"), "invoices.post"));
        Assert.False(await security.HasPermissionAsync(await ActorAsync(env, "Test.Poster"), "invoices.void"));
        Assert.True(await security.HasPermissionAsync(await ActorAsync(env, "Test.Manager"), "security.manage"));
        // An administrative role holds every valid name, and no name outside the grammar.
        var admin = await ActorAsync(env, "Test.Admin");
        Assert.True(await security.HasPermissionAsync(admin, "invoices.post"));
        Assert.True(await security.HasPermissionAsync(admin, "anything.at-all_9"));
        Assert.False(await security.HasPermissionAsync(admin, "Invoices.Post"));
        Assert.False(await security.HasPermissionAsync(admin, ""));
        await Assert.ThrowsAsync<ArgumentNullException>(() => security.HasPermissionAsync(admin, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => security.HasPermissionAsync(null!, "invoices.post"));
        if (shape == SecurityCase.External)
        {
            // A role name that matches no role of the tenant, or only by case, grants nothing.
            Assert.False(await security.HasPermissionAsync(await ActorAsync(env, "test.poster"), "invoices.post"));
            Assert.False(await security.HasPermissionAsync(await ActorAsync(env, "Nobody"), "invoices.post"));
        }
    }

    // ---- rules that cannot be read ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ABrokenRuleAnOldRuleAndAnOversizedRuleGrantNothingAndAreListed(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, tenantMode: true);
        var good = SpoFilter.FromLambda<RuleEmployee>(e => e.Name == "Ana").ToJson();
        // A filter that names a field its class no longer has, as it would after a field was removed from the class.
        var removedField = good.Replace("\"Name\"", "\"Removed\"", StringComparison.Ordinal);
        Assert.NotEqual(good, removedField);
        var deep = string.Concat(Enumerable.Repeat("{\"logic\":\"not\",\"filters\":[", 40)) + "{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"a\"}" + string.Concat(Enumerable.Repeat("]}", 40));
        var wide = "{\"logic\":\"and\",\"filters\":[" + string.Join(',', Enumerable.Repeat("{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"a\"}", 300)) + "]}";
        string[] broken =
        [
            "not json at all", "{\"field\":\"Nope\",\"op\":\"eq\",\"value\":1}", removedField, "{\"field\":\"Name\",\"op\":\"eq\",\"context\":\"NoSuchContextValue\"}",
            "{\"field\":\"Name\",\"op\":\"drop\",\"value\":\"x\"}", deep, wide,
            // An empty list is readable as a saved filter but not as a rule: under "not" it would grant every row.
            "{\"logic\":\"not\",\"filters\":[{\"field\":\"Name\",\"op\":\"in\",\"value\":[]}]}",
        ];
        string hostile = "{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x' OR '1'='1'; DROP TABLE spo_access_rule;--\"}";

        Guid readerId;
        Guid brokenId;
        using (var space = SystemSpace(env))
        {
            var reader = DataRole(space, "Data.Reader");
            var brokenRole = DataRole(space, "Data.Broken");
            readerId = reader.Id;
            brokenId = brokenRole.Id;
            foreach (var criteria in new string?[] { null, good, hostile })
            {
                var rule = space.CreateObject<SpoAccessRule>();
                rule.Role = reader;
                rule.EntityId = EmployeeId;
                rule.Operations = (int)SpoOperations.Read;
                rule.Criteria = criteria;
            }
            foreach (var criteria in broken)
            {
                var rule = space.CreateObject<SpoAccessRule>();
                rule.Role = brokenRole;
                rule.EntityId = EmployeeId;
                rule.Operations = (int)SpoOperations.All;
                rule.Criteria = criteria;
            }
            // A class the model does not have.
            var unknownType = space.CreateObject<SpoAccessRule>();
            unknownType.Role = brokenRole;
            unknownType.EntityId = Guid.CreateVersion7();
            unknownType.Operations = (int)SpoOperations.Read;
            // A member grant and a protected field that name a field the class does not have.
            var grant = space.CreateObject<SpoMemberGrant>();
            grant.Role = brokenRole;
            grant.EntityId = EmployeeId;
            grant.FieldNumber = 9999;
            grant.Operations = (int)SpoOperations.Read;
            var protection = space.CreateObject<SpoProtectedField>();
            protection.EntityId = EmployeeId;
            protection.FieldNumber = 9998;
            await space.CommitChangesAsync();
        }

        trace.Clear();
        var problems = await env.Security.CheckRulesAsync(TenantA);
        var byKind = problems.GroupBy(p => p.Kind).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(broken.Length, byKind[SpoRuleProblemKind.CriteriaInvalid]);
        Assert.Equal(1, byKind[SpoRuleProblemKind.UnknownType]);
        Assert.Equal(2, byKind[SpoRuleProblemKind.UnknownField]);
        Assert.Equal(broken.Length + 3, problems.Count);
        // The good rules and the hostile-but-valid one are not listed; no entry names the reader role.
        Assert.DoesNotContain(problems, p => p.RoleName == "Data.Reader");
        Assert.Contains(problems, p => p is { Table: "spo_protected_field", RoleName: null });
        Assert.All(problems.Where(p => p.Table == "spo_access_rule"), p => Assert.Equal("Data.Broken", p.RoleName));
        // Every entry is traced, and no trace holds a value of a rule.
        var traced = trace.Entries.Where(e => e.Id == SpoTraceEvent.SecurityRuleBroken).ToList();
        Assert.Equal(problems.Count, traced.Count);
        Assert.DoesNotContain(trace.Entries, e => e.AllText.Contains("DROP TABLE", StringComparison.Ordinal) || e.AllText.Contains("NoSuchContextValue", StringComparison.Ordinal));

        // What cannot be read grants nothing; what can be read still does.
        var broken1 = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Data.Broken"));
        Assert.False(broken1.Allows(EmployeeId, SpoOperations.Read));
        Assert.False(broken1.Allows(EmployeeId, SpoOperations.Delete));
        Assert.Empty(broken1.CriteriaOf(EmployeeId, SpoOperations.Read));
        var reader1 = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Data.Reader"));
        Assert.True(reader1.Allows(EmployeeId, SpoOperations.Read));
        Assert.False(reader1.Allows(EmployeeId, SpoOperations.Write));
        // One rule for every row, two with criteria, in the stored form of a filter.
        Assert.Equal(3, reader1.CriteriaOf(EmployeeId, SpoOperations.Read).Count);
        Assert.Single(reader1.CriteriaOf(EmployeeId, SpoOperations.Read), c => c is null);
        // The hostile value is the filter's data: it is a parameter when rendered, and the table is still there.
        using (var space = SystemSpace(env))
            // Plus the one rule of the code role Test.Clerk.
            Assert.Equal(3 + broken.Length + 1 + 1, space.Query<SpoAccessRule>().Count());
        Assert.NotEqual(Guid.Empty, readerId);
        Assert.NotEqual(Guid.Empty, brokenId);
    }

    [ConformanceFact]
    public async Task OperationsOfARuleMustBeKnownAndNotEmpty()
    {
        using var env = await MakeAsync(SecurityCase.External);
        foreach (var operations in new[] { 0, 128, (int)SpoOperations.All + 1, -1 })
        {
            using var space = SystemSpace(env);
            var rule = space.CreateObject<SpoAccessRule>();
            rule.Role = space.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
            rule.EntityId = EmployeeId;
            rule.Operations = operations;
            Assert.Contains(SpoSecurityException.RuleOperationsInvalid, await RejectedAsync(space));
        }
        // A member grant is read, write or both, and nothing else.
        foreach (var operations in new[] { 0, (int)SpoOperations.Create, (int)(SpoOperations.Read | SpoOperations.Delete) })
        {
            using var space = SystemSpace(env);
            var grant = space.CreateObject<SpoMemberGrant>();
            grant.Role = space.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
            grant.EntityId = EmployeeId;
            grant.FieldNumber = FieldNumber("Salary");
            grant.Operations = operations;
            Assert.Contains(SpoSecurityException.RuleOperationsInvalid, await RejectedAsync(space));
        }
    }

    // ---- protected fields and member grants ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AProtectedFieldNeedsItsMemberGrant(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, roles: r =>
        {
            r.Add("Test.Reader").Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Write);
            r.Add("Test.Hr").Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Write).AllowField<RuleEmployee>(e => e.Salary, SpoOperations.Read);
        }, options: o => o.ProtectField<RuleEmployee>(e => e.Salary));
        var name = FieldNumber("Name");
        var salary = FieldNumber("Salary");

        // The code's protection is a row of the tenant.
        using (var space = SystemSpace(env))
            Assert.Equal([salary], space.Query<SpoProtectedField>().ToList().Select(f => f.FieldNumber));

        var reader = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Test.Reader"));
        Assert.True(reader.FieldAllowed(EmployeeId, name, SpoOperations.Read));
        Assert.True(reader.FieldAllowed(EmployeeId, name, SpoOperations.Write));
        Assert.False(reader.FieldAllowed(EmployeeId, salary, SpoOperations.Read));
        Assert.False(reader.FieldAllowed(EmployeeId, salary, SpoOperations.Write));

        var hr = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Test.Hr"));
        Assert.True(hr.FieldAllowed(EmployeeId, salary, SpoOperations.Read));
        Assert.False(hr.FieldAllowed(EmployeeId, salary, SpoOperations.Write));
        Assert.False(hr.FieldAllowed(EmployeeId, salary, SpoOperations.Read | SpoOperations.Write));

        // An administrative role holds protected fields too; a member grant stored as data adds write.
        Assert.True((await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Test.Admin"))).FieldAllowed(EmployeeId, salary, SpoOperations.Write));
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            var grant = space.CreateObject<SpoMemberGrant>();
            grant.Role = space.Query<SpoRole>().Single(r => r.Name == "Test.Hr");
            grant.EntityId = EmployeeId;
            grant.FieldNumber = salary;
            grant.Operations = (int)SpoOperations.Write;
            // Test.Hr is defined in code, so what it grants belongs to the code.
            Assert.Contains(SpoSecurityException.CodeRoleLocked, await RejectedAsync(space));
        }
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            var data = DataRole(space, "Data.Writer");
            var grant = space.CreateObject<SpoMemberGrant>();
            grant.Role = data;
            grant.EntityId = EmployeeId;
            grant.FieldNumber = salary;
            grant.Operations = (int)SpoOperations.Write;
            await space.CommitChangesAsync();
        }
        Assert.True((await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Data.Writer"))).FieldAllowed(EmployeeId, salary, SpoOperations.Write));
        Assert.Empty(await env.Security.CheckRulesAsync(null));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFieldGrantedJustBeforeAChangeSetIsAppliedCounts(bool async)
    {
        using var env = await MakeAsync(SecurityCase.External, options: o => o.ProtectField<RuleEmployee>(e => e.Salary));
        Guid employee;
        using (var space = SystemSpace(env))
        {
            var role = DataRole(space, "Data.Writer");
            var rule = space.CreateObject<SpoAccessRule>();
            (rule.Role, rule.EntityId, rule.Operations) = (role, EmployeeId, (int)(SpoOperations.Read | SpoOperations.Write));
            var created = space.CreateObject<RuleEmployee>();
            created.Name = "ann";
            employee = created.Id;
            await space.CommitChangesAsync();
        }
        using var server = (SpoObjectSpace)Open(env, await ActorAsync(env, "Data.Writer"));
        server.RunningSide = SpoHookSide.Server;
        Assert.Equal(1, server.Query<RuleEmployee>().Count()); // the ObjectSpace holds the rights of this moment
        using (var space = SystemSpace(env))
        {
            var grant = space.CreateObject<SpoMemberGrant>();
            grant.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.Writer");
            grant.EntityId = EmployeeId;
            grant.FieldNumber = FieldNumber("Salary");
            grant.Operations = (int)SpoOperations.Write;
            await space.CommitChangesAsync();
        }
        var set = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries =
            [
                new SpoChangeUpdate
                {
                    Entity = EmployeeId, Key = SpoWireValue.From(employee), Version = 1,
                    Fields = [new SpoWireField(FieldNumber("Salary"), SpoWireValue.From(100))],
                },
            ],
        };

        var answer = async ? await server.ApplyChangeSetAsync(true, set, null, default)
            : server.ApplyChangeSetAsync(false, set, null, default).GetAwaiter().GetResult();

        Assert.Equal(SpoRemoteEntryStatus.Saved, answer.Entries[0].Status);
    }

    [ConformanceFact]
    public async Task ARuleOnABaseTypeAppliesToADerivedTypeAndNotTheOtherWayRound()
    {
        using var env = await MakeAsync(SecurityCase.External, roles: r =>
        {
            r.Add("Test.Fleet").Allow<RuleAsset>(SpoOperations.Read | SpoOperations.Create);
            r.Add("Test.Cars").Allow<RuleVehicle>(SpoOperations.Read);
        });
        var fleet = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Test.Fleet"));
        Assert.True(fleet.Allows(AssetId, SpoOperations.Read | SpoOperations.Create));
        Assert.True(fleet.Allows(VehicleId, SpoOperations.Read | SpoOperations.Create));
        Assert.False(fleet.Allows(VehicleId, SpoOperations.Delete));
        Assert.False(fleet.Allows(EmployeeId, SpoOperations.Read));
        var cars = await env.Service.LoadRuleSetAsync(await ActorAsync(env, "Test.Cars"));
        Assert.True(cars.Allows(VehicleId, SpoOperations.Read));
        Assert.False(cars.Allows(AssetId, SpoOperations.Read));
        // The criteria of a rule on the base class are the derived class's too.
        Assert.Single(fleet.CriteriaOf(VehicleId, SpoOperations.Create));
    }

    [ConformanceFact]
    public async Task ReadQuestionsForDerivedRowsApplyEachBaseGrantAndItsCriteria()
    {
        using var env = await MakeAsync(SecurityCase.External, roles: r =>
        {
            r.Add("Test.DerivedOnly").Allow<RuleVehicle>(SpoOperations.Read);
            r.Add("Test.DerivedAndBase").Allow<RuleAsset>(SpoOperations.Read, a => a.Name == "allowed")
                .Allow<RuleVehicle>(SpoOperations.Read);
        });
        await using var setup = SystemSpace(env);
        var allowed = setup.CreateObject<RuleVehicle>();
        allowed.Name = "allowed";
        var refused = setup.CreateObject<RuleVehicle>();
        refused.Name = "refused";
        await setup.CommitChangesAsync();

        var derivedOnly = await ActorAsync(env, "Test.DerivedOnly");
        Assert.False(await env.Security.CanAsync(derivedOnly, SpoOperations.Read, typeof(RuleVehicle)));
        Assert.False(await env.Security.CanAsync(derivedOnly, SpoOperations.Read, allowed));

        var derivedAndBase = await ActorAsync(env, "Test.DerivedAndBase");
        Assert.True(await env.Security.CanAsync(derivedAndBase, SpoOperations.Read, typeof(RuleVehicle)));
        Assert.True(await env.Security.CanAsync(derivedAndBase, SpoOperations.Read, allowed));
        Assert.False(await env.Security.CanAsync(derivedAndBase, SpoOperations.Read, refused));
        await using var reading = Open(env, derivedAndBase);
        Assert.Equal(allowed.Id, Assert.Single(await reading.Query<RuleVehicle>().ToListAsync()).Id);
    }

    // ---- rules defined in code ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task TheRulesOfACodeRoleAreSeededLockedAndReplacedWhenTheCodeChanges(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, roles: r => r.Add("Test.Sales").Allow<RuleEmployee>(SpoOperations.Read, e => e.Name == "Ana").AllowOperation("sales.close"));
        var service = env.Service;
        var set = await service.LoadRuleSetAsync(await ActorAsync(env, "Test.Sales"));
        Assert.True(set.Allows(EmployeeId, SpoOperations.Read));
        Assert.True(set.HasOperation("sales.close"));
        var criteria = Assert.Single(set.CriteriaOf(EmployeeId, SpoOperations.Read));
        Assert.NotNull(criteria);

        // What a code role grants belongs to the code: a manager cannot change or delete it.
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            space.Delete(space.Query<SpoOperationGrant>().Single(g => g.Operation == "sales.close"));
            Assert.Contains(SpoSecurityException.CodeRoleLocked, await RejectedAsync(space));
        }
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            space.Query<SpoAccessRule>().ToList().First(r => r.Criteria is not null).Operations = (int)SpoOperations.All;
            Assert.Contains(SpoSecurityException.CodeRoleLocked, await RejectedAsync(space));
        }

        // The code asks for another set; seeding replaces the tenant's copy.
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                r.Add("Test.Admin").Administrative();
                r.Add("Test.Manager").AllowOperation("security.manage");
                r.Add("Test.Clerk").Allow<RuleEmployee>(SpoOperations.Read);
                r.Add("Test.Sales").Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Write).AllowOperation("sales.reopen");
            });
        }).AddModule<RuleModelModule>().Define();
        var second = SpoSecurity.Create(definition, env.Factory);
        await second.SeedRolesAsync(null);
        using (var space = SystemSpace(env))
        {
            var sales = space.Query<SpoRole>().Single(r => r.Name == "Test.Sales");
            Assert.Equal(["sales.reopen"], space.Query<SpoOperationGrant>().Where(g => g.Role.Id == sales.Id).ToList().Select(g => g.Operation));
            var rules = space.Query<SpoAccessRule>().Where(r => r.Role.Id == sales.Id).ToList();
            Assert.Single(rules);
            Assert.Null(rules[0].Criteria);
            Assert.Equal((int)(SpoOperations.Read | SpoOperations.Write), rules[0].Operations);
        }

        // Seeding again changes nothing and the code's rules are read without a problem.
        var version = Version(env);
        await second.SeedRolesAsync(null);
        Assert.Equal(version, Version(env));
        Assert.Empty(await second.CheckRulesAsync(null));
    }

    [ConformanceFact]
    public void ADefinitionThatNamesWhatTheModelDoesNotHaveIsRefusedWhenTheServiceIsMade()
    {
        var definition = new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().Roles(r => r.Add("A").Allow<SecPlainNote>(SpoOperations.Read))).AddModule<RuleModelModule>().Define();
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(definition)).Code);

        // Operations that are none or unknown, a field access beyond read and write and an operation name outside the grammar fail when UseSecurity returns.
        var wrong = new Action<SpoSecurityRolesBuilder>[]
        {
            r => r.Add("A").Allow<RuleEmployee>(SpoOperations.None),
            r => r.Add("A").Allow<RuleEmployee>((SpoOperations)1024),
            r => r.Add("A").AllowField<RuleEmployee>(e => e.Salary, SpoOperations.Create),
            r => r.Add("A").AllowOperation("Not.Valid"),
            r => r.Add("A").AllowOperation(""),
        };
        foreach (var roles in wrong)
            Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().Roles(roles))).Code);
        Assert.Throws<ArgumentException>(() => new SpoSecurityOptions().ProtectField<RuleEmployee>(e => e.Name.Length));
        var unknownField = new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().ProtectField<SecPlainNote>(n => n.Text)).AddModule<RuleModelModule>().Define();
        Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(unknownField)).Code);
    }

    // ---- role names ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ARoleNameThatDiffersFromAnotherOnlyByCaseIsRefusedOnEveryProvider(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, tenantMode: true);
        using (var space = SystemSpace(env))
        {
            DataRole(space, "Data.Admin");
            DataRole(space, "Data.Éclair");
            await space.CommitChangesAsync();
        }

        foreach (var name in new[] { "data.admin", "DATA.ADMIN", "Data.ADMIN", "data.éclair", "DATA.ÉCLAIR", "test.admin" })
        {
            using var space = SystemSpace(env);
            DataRole(space, name);
            Assert.Equal([SpoSecurityException.RoleNameCaseConflict], await RejectedAsync(space));
        }
        // The same by a rename, by two new roles of one commit, and by the manager's own context.
        using (var space = SystemSpace(env))
        {
            space.Query<SpoRole>().Single(r => r.Name == "Data.Éclair").Name = "TEST.CLERK";
            Assert.Equal([SpoSecurityException.RoleNameCaseConflict], await RejectedAsync(space));
        }
        using (var space = SystemSpace(env))
        {
            DataRole(space, "Data.Twin");
            DataRole(space, "DATA.TWIN");
            Assert.Contains(SpoSecurityException.RoleNameCaseConflict, await RejectedAsync(space));
        }
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            DataRole(space, "data.admin");
            Assert.Contains(SpoSecurityException.RoleNameCaseConflict, await RejectedAsync(space));
        }
        // Names that differ by more than case are other names, and the same name is still the unique index's: a typed violation.
        using (var space = SystemSpace(env))
        {
            DataRole(space, "Data.Admins");
            DataRole(space, "Data.Eclair");
            await space.CommitChangesAsync();
        }
        using (var space = SystemSpace(env))
        {
            DataRole(space, "Data.Admin");
            await Assert.ThrowsAsync<SpoUniqueViolationException>(() => space.CommitChangesAsync());
        }
        using (var space = SystemSpace(env))
            Assert.Equal(1, space.Query<SpoRole>().Count(r => r.Name == "Data.Admin"));
    }

    [ConformanceFact]
    public async Task ARoleNameInAnExternalContextStillMatchesOrdinally()
    {
        using var env = await MakeAsync(SecurityCase.External);
        var context = env.Security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["test.admin"] });
        var held = await env.Service.ResolveRolesAsync(context);
        Assert.Empty(held.Names);
        Assert.Equal(["test.admin"], held.UnknownNames);
        Assert.False(held.HoldsAdministrative);
    }

    // ---- bulk changes and company values ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ABulkChangeOfSecurityDataIsRefusedForAnObjectSpaceThatIsNotSystem(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using (var space = Open(env, await ActorAsync(env, "Test.Admin")))
        {
            // The classes have hooks, and a bulk statement cannot honor hooks (SPO1177): the data layer refuses it before the package's gate is asked.
            Assert.Equal("SPO1177", Assert.Throws<SpoObjectSpaceException>(() => space.Query<SpoRole>().ExecuteDelete()).Code);
            Assert.Equal("SPO1177", Assert.Throws<SpoObjectSpaceException>(() => space.Query<SpoAccessRule>().ExecuteUpdate(s => s.Set(r => r.Operations, 1))).Code);
            // The application's own classes are not the security gate's business.
            Assert.Equal(0, space.Query<RuleEmployee>().ExecuteDelete());
        }
        using (var space = SystemSpace(env))
            Assert.True(space.Query<SpoRole>().Any());
    }

    [ConformanceFact]
    public async Task ASystemObjectSpaceInCompanyModeWritesTheCompaniesOfAUserAndTheModelDecidesWhetherACompanyIsAllowed()
    {
        var company = Guid.CreateVersion7();
        using var withCompanies = await MakeAsync(SecurityCase.BuiltIn, tenantMode: true, companyMode: true);
        using (var space = SystemSpace(withCompanies))
        {
            var user = space.CreateObject<SpoUser>();
            user.UserName = "ana";
            user.IsActive = true;
            var companies = space.CreateObject<SpoUserCompany>();
            companies.User = user;
            companies.Company = company;
            var assignment = space.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = space.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
            assignment.Company = company;
            await space.CommitChangesAsync();
        }

        using var without = await MakeAsync(SecurityCase.BuiltIn, tenantMode: true);
        using (var space = SystemSpace(without))
        {
            var user = space.CreateObject<SpoUser>();
            user.UserName = "ana";
            user.IsActive = true;
            var companies = space.CreateObject<SpoUserCompany>();
            companies.User = user;
            companies.Company = company;
            Assert.Equal([SpoSecurityException.CompanyWithoutCompanyMode], await RejectedAsync(space));
        }
    }

    // ---- delegated management stays inside its company (card P1.F14.23, D-182) ----

    private static async Task CommitAsync(ISpoObjectSpace space, bool asyncCommit)
    {
        if (asyncCommit)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static async Task<string[]> RejectedAsync(ISpoObjectSpace space, bool asyncCommit)
    {
        var error = asyncCommit
            ? await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        return Codes(error);
    }

    private static async Task<SpoSecurityContext> BuiltInCompanyActorAsync(Env env, Guid[] allowedCompanies, Guid currentCompany, params (string Role, Guid Company)[] assignments)
    {
        Guid userId;
        Guid stamp;
        using (var space = SystemSpace(env))
        {
            var user = space.CreateObject<SpoUser>();
            user.UserName = "actor-" + Guid.CreateVersion7().ToString("N");
            user.IsActive = true;
            foreach (var c in allowedCompanies)
            {
                var link = space.CreateObject<SpoUserCompany>();
                link.User = user;
                link.Company = c;
            }
            foreach (var (role, company) in assignments)
            {
                var assign = space.CreateObject<SpoUserRole>();
                assign.User = user;
                assign.Role = space.Query<SpoRole>().Single(r => r.Name == role);
                assign.Company = company;
            }
            await space.CommitChangesAsync();
            userId = user.Id;
            stamp = user.SecurityStamp;
        }
        return await env.Security.CreateContextAsync(env.Tenant, userId, stamp, currentCompany);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DelegatedManagementStaysInsideItsCompanyBuiltIn(bool asyncCommit)
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        using var env = await MakeAsync(SecurityCase.BuiltIn, tenantMode: true, companyMode: true);

        Guid targetUserId;
        Guid roleAId;
        Guid roleBId;
        Guid roleEmptyId;
        Guid linkBId;
        Guid linkEmptyId;
        using (var setup = SystemSpace(env))
        {
            var target = setup.CreateObject<SpoUser>();
            target.UserName = "target-" + Guid.CreateVersion7().ToString("N");
            target.IsActive = true;
            var clerk = setup.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");

            var linkB = setup.CreateObject<SpoUserCompany>();
            linkB.User = target;
            linkB.Company = companyB;
            var linkEmpty = setup.CreateObject<SpoUserCompany>();
            linkEmpty.User = target;
            linkEmpty.Company = Guid.Empty;

            var rA = setup.CreateObject<SpoUserRole>();
            rA.User = target;
            rA.Role = clerk;
            rA.Company = companyA;
            var rB = setup.CreateObject<SpoUserRole>();
            rB.User = target;
            rB.Role = clerk;
            rB.Company = companyB;
            var rEmpty = setup.CreateObject<SpoUserRole>();
            rEmpty.User = target;
            rEmpty.Role = clerk;
            rEmpty.Company = Guid.Empty;

            await setup.CommitChangesAsync();
            targetUserId = target.Id;
            roleAId = rA.Id;
            roleBId = rB.Id;
            roleEmptyId = rEmpty.Id;
            linkBId = linkB.Id;
            linkEmptyId = linkEmpty.Id;
        }

        var managerA = await BuiltInCompanyActorAsync(env, [companyA, companyB], companyA, ("Test.Manager", companyA));
        var adminA = await BuiltInCompanyActorAsync(env, [companyA, companyB], companyA, ("Test.Admin", companyA));

        // Company-A manager can manage SpoUserCompany and non-admin SpoUserRole in companyA.
        using (var space = Open(env, managerA))
        {
            var link = space.CreateObject<SpoUserCompany>();
            link.User = space.Query<SpoUser>().Single(u => u.Id == targetUserId);
            link.Company = companyA;
            await CommitAsync(space, asyncCommit);
        }

        // Company-A manager cannot touch companyB or empty-company SpoUserRole/SpoUserCompany, nor move rows across companies, nor touch tenant-wide tables.
        async Task AssertDeniedAsync(SpoSecurityContext ctx, Action<ISpoObjectSpace> change, string expectedCode)
        {
            using var space = Open(env, ctx);
            change(space);
            Assert.Contains(expectedCode, await RejectedAsync(space, asyncCommit));
        }

        await AssertDeniedAsync(managerA, s =>
        {
            var r = s.CreateObject<SpoUserRole>();
            r.User = s.Query<SpoUser>().Single(u => u.Id == targetUserId);
            r.Role = s.Query<SpoRole>().Single(x => x.Name == "Test.Clerk");
            r.Company = companyB;
        }, SpoSecurityException.SecurityDataDenied);

        await AssertDeniedAsync(managerA, s =>
        {
            var r = s.CreateObject<SpoUserRole>();
            r.User = s.Query<SpoUser>().Single(u => u.Id == targetUserId);
            r.Role = s.Query<SpoRole>().Single(x => x.Name == "Test.Clerk");
            r.Company = Guid.Empty;
        }, SpoSecurityException.SecurityDataDenied);

        // Move companyA -> companyB, companyA -> empty, companyB -> companyA, empty -> companyA.
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserRole>().Single(r => r.Id == roleAId).Company = companyB, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserRole>().Single(r => r.Id == roleAId).Company = Guid.Empty, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserRole>().Single(r => r.Id == roleBId).Company = companyA, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserRole>().Single(r => r.Id == roleEmptyId).Company = companyA, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserCompany>().Single(c => c.Id == linkBId).Company = companyA, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUserCompany>().Single(c => c.Id == linkEmptyId).Company = companyA, SpoSecurityException.SecurityDataDenied);

        // Mutating companyB row to companyA in memory before Delete must still be refused.
        await AssertDeniedAsync(managerA, s =>
        {
            var row = s.Query<SpoUserRole>().Single(r => r.Id == roleBId);
            row.Company = companyA;
            s.Delete(row);
        }, SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Delete(s.Query<SpoUserRole>().Single(r => r.Id == roleEmptyId)), SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Delete(s.Query<SpoUserCompany>().Single(c => c.Id == linkBId)), SpoSecurityException.SecurityDataDenied);

        // Tenant-wide rows (SpoRole, SpoUser) are off limits to a company-scoped manager AND a company-scoped admin.
        await AssertDeniedAsync(managerA, s => DataRole(s, "Data.FromCompanyA"), SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(managerA, s => s.Query<SpoUser>().Single(u => u.Id == targetUserId).DisplayName = "x", SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(adminA, s => DataRole(s, "Data.FromAdminA"), SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(adminA, s => s.Query<SpoUser>().Single(u => u.Id == targetUserId).DisplayName = "x", SpoSecurityException.SecurityDataDenied);
        await AssertDeniedAsync(adminA, s => s.Query<SpoUserRole>().Single(r => r.Id == roleBId).Company = companyA, SpoSecurityException.SecurityDataDenied);

        // Company-A manager cannot assign admin in companyA (SPO1307); company-A admin CAN.
        await AssertDeniedAsync(managerA, s =>
        {
            var r = s.CreateObject<SpoUserRole>();
            r.User = s.Query<SpoUser>().Single(u => u.Id == targetUserId);
            r.Role = s.Query<SpoRole>().Single(x => x.Name == "Test.Admin");
            r.Company = companyA;
        }, SpoSecurityException.AdministratorRequired);

        using (var space = Open(env, adminA))
        {
            var r = space.CreateObject<SpoUserRole>();
            r.User = space.Query<SpoUser>().Single(u => u.Id == targetUserId);
            r.Role = space.Query<SpoRole>().Single(x => x.Name == "Test.Admin");
            r.Company = companyA;
            await CommitAsync(space, asyncCommit);
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompanyScopedExternalIdentityCannotChangeTenantWideSecurityData(bool asyncCommit)
    {
        var companyA = Guid.CreateVersion7();
        using var env = await MakeAsync(SecurityCase.External, tenantMode: true, companyMode: true);

        var scopedAdmin = env.Security.CreateContext(new SpoExternalIdentity
        {
            UserId = "ext-admin-a",
            TenantId = TenantA,
            AllowedCompanyIds = [companyA],
            CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>> { [companyA] = ["Test.Admin"] },
        }).WithCompany(companyA);

        using (var space = Open(env, scopedAdmin))
        {
            DataRole(space, "Data.FromScopedExternal");
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(space, asyncCommit));
        }
        using (var space = Open(env, scopedAdmin))
        {
            var p = space.CreateObject<SpoProtectedField>();
            p.EntityId = EmployeeId;
            p.FieldNumber = FieldNumber(nameof(RuleEmployee.Salary));
            Assert.Contains(SpoSecurityException.SecurityDataDenied, await RejectedAsync(space, asyncCommit));
        }

        // Tenant-wide external identity (Roles without CompanyRoles) holds the right for Guid.Empty and succeeds.
        var tenantAdmin = env.Security.CreateContext(new SpoExternalIdentity
        {
            UserId = "ext-admin-tenant",
            TenantId = TenantA,
            AllowedCompanyIds = [companyA],
            Roles = ["Test.Admin"],
        }).WithCompany(companyA);
        using (var space = Open(env, tenantAdmin))
        {
            DataRole(space, "Data.FromTenantExternal");
            await CommitAsync(space, asyncCommit);
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AManagerDeletingAUserRemovesItsSignInStateAndChallengesButCannotWriteThemDirectly(bool asyncCommit)
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn, tenantMode: true);
        Guid userId;
        using (var setup = SystemSpace(env))
        {
            var user = setup.CreateObject<SpoUser>();
            user.UserName = "u-signed-in";
            user.IsActive = true;
            var state = setup.CreateObject<SpoUserState>();
            state.User = user;
            state.FailedAttempts = 2;
            var challenge = setup.CreateObject<SpoSecurityChallenge>();
            challenge.User = user;
            challenge.SecurityStamp = Guid.CreateVersion7();
            challenge.Purpose = ChallengePurpose.SecondFactor;
            var expires = DateTime.UtcNow.AddMinutes(5);
            // PostgreSQL and SQL Server store microseconds; sub-microsecond ticks are refused on write.
            challenge.ExpiresUtc = new DateTime(expires.Ticks - (expires.Ticks % 10), DateTimeKind.Utc);
            challenge.TokenHash = new string('A', 64);
            await setup.CommitChangesAsync();
            userId = user.Id;
        }

        // Direct writes to the sign-in state stay denied for a manager. The target has no state row, so a uniqueness failure cannot stand in for the denial.
        Guid stateless;
        using (var setup = SystemSpace(env))
        {
            var other = setup.CreateObject<SpoUser>();
            other.UserName = "u-without-state";
            other.IsActive = true;
            await setup.CommitChangesAsync();
            stateless = other.Id;
        }
        using (var direct = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            var forged = direct.CreateObject<SpoUserState>();
            forged.User = direct.GetObjectByKey<SpoUser>(stateless)!;
            var denied = Assert.Throws<SpoAccessDeniedException>(() => direct.CommitChanges());
            Assert.Equal("spo.security.hook-bypassed", denied.ReasonCode);
        }

        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            space.Delete(space.Query<SpoUser>().Single(u => u.Id == userId));
            await CommitAsync(space, asyncCommit);
        }

        using var inspect = SystemSpace(env);
        Assert.Empty(inspect.Query<SpoUser>().Where(u => u.Id == userId).ToList());
        Assert.Empty(inspect.Query<SpoUserState>().ToList());
        Assert.Empty(inspect.Query<SpoSecurityChallenge>().Where(c => c.UserId == userId).ToList());
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External, true)]
    [InlineData(SecurityCase.External, false)]
    [InlineData(SecurityCase.BuiltIn, true)]
    [InlineData(SecurityCase.BuiltIn, false)]
    public async Task ManagerCannotBypassAdminChecksViaOriginalValuesAdminUsersOrProtectedFields(SecurityCase shape, bool asyncCommit)
    {
        using var env = await MakeAsync(shape, tenantMode: true);
        Guid adminEdgeId;
        Guid wrapperEdgeId;
        Guid protectedFieldId;
        Guid adminUserId = Guid.Empty;
        Guid wrappedAdminUserId = Guid.Empty;
        Guid plainUserId = Guid.Empty;
        Guid adminAssignmentId = Guid.Empty;

        using (var setup = SystemSpace(env))
        {
            var admin = setup.Query<SpoRole>().Single(r => r.Name == "Test.Admin");
            var clerk = setup.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
            var wrapper = DataRole(setup, "Data.Wrapper");
            var plain = DataRole(setup, "Data.Plain");
            DataRole(setup, "Data.Plain2");

            var adminEdge = setup.CreateObject<SpoRoleImplies>();
            adminEdge.Role = wrapper;
            adminEdge.ImpliedRole = admin;

            var wrapperEdge = setup.CreateObject<SpoRoleImplies>();
            wrapperEdge.Role = wrapper;
            wrapperEdge.ImpliedRole = plain;

            var pf = setup.CreateObject<SpoProtectedField>();
            pf.EntityId = EmployeeId;
            pf.FieldNumber = FieldNumber(nameof(RuleEmployee.Salary));

            if (shape == SecurityCase.BuiltIn)
            {
                var adminUser = setup.CreateObject<SpoUser>();
                adminUser.UserName = "u-admin";
                adminUser.IsActive = true;
                var a1 = setup.CreateObject<SpoUserRole>();
                a1.User = adminUser;
                a1.Role = admin;
                a1.Company = Guid.Empty;

                var wrappedUser = setup.CreateObject<SpoUser>();
                wrappedUser.UserName = "u-wrapped";
                wrappedUser.IsActive = true;
                var a2 = setup.CreateObject<SpoUserRole>();
                a2.User = wrappedUser;
                a2.Role = wrapper;
                a2.Company = Guid.Empty;

                var plainUser = setup.CreateObject<SpoUser>();
                plainUser.UserName = "u-plain";
                plainUser.IsActive = true;
                var a3 = setup.CreateObject<SpoUserRole>();
                a3.User = plainUser;
                a3.Role = clerk;
                a3.Company = Guid.Empty;

                await setup.CommitChangesAsync();
                adminUserId = adminUser.Id;
                wrappedAdminUserId = wrappedUser.Id;
                plainUserId = plainUser.Id;
                adminAssignmentId = a1.Id;
            }
            else
                await setup.CommitChangesAsync();

            adminEdgeId = adminEdge.Id;
            wrapperEdgeId = wrapperEdge.Id;
            protectedFieldId = pf.Id;
        }

        async Task AssertManagerDeniedAsync(Action<ISpoObjectSpace> change)
        {
            using var space = Open(env, await ActorAsync(env, "Test.Manager"));
            change(space);
            Assert.Contains(SpoSecurityException.AdministratorRequired, await RejectedAsync(space, asyncCommit));
        }

        // SpoRoleImplies: repointing original admin ImpliedRole -> Plain, repointing original Wrapper Role -> Plain2, deleting admin edge (even after mutating in memory).
        await AssertManagerDeniedAsync(s => s.Query<SpoRoleImplies>().Single(e => e.Id == adminEdgeId).ImpliedRole = s.Query<SpoRole>().Single(r => r.Name == "Data.Plain"));
        await AssertManagerDeniedAsync(s => s.Query<SpoRoleImplies>().Single(e => e.Id == wrapperEdgeId).Role = s.Query<SpoRole>().Single(r => r.Name == "Data.Plain2"));
        await AssertManagerDeniedAsync(s =>
        {
            var e = s.Query<SpoRoleImplies>().Single(x => x.Id == adminEdgeId);
            e.ImpliedRole = s.Query<SpoRole>().Single(r => r.Name == "Data.Plain");
            s.Delete(e);
        });
        await AssertManagerDeniedAsync(s => s.Delete(s.Query<SpoRoleImplies>().Single(x => x.Id == adminEdgeId)));

        // SpoRole reaching admin cannot be renamed or deleted by a manager.
        await AssertManagerDeniedAsync(s => s.Query<SpoRole>().Single(r => r.Name == "Data.Wrapper").Name = "Data.Hijacked");

        // SpoProtectedField: manager cannot update or delete an existing protection, but can add a new one.
        await AssertManagerDeniedAsync(s => s.Query<SpoProtectedField>().Single(p => p.Id == protectedFieldId).FieldNumber = FieldNumber(nameof(RuleEmployee.Name)));
        await AssertManagerDeniedAsync(s => s.Delete(s.Query<SpoProtectedField>().Single(p => p.Id == protectedFieldId)));
        using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
        {
            var added = space.CreateObject<SpoProtectedField>();
            added.EntityId = EmployeeId;
            added.FieldNumber = FieldNumber(nameof(RuleEmployee.Name));
            await CommitAsync(space, asyncCommit);
        }

        if (shape == SecurityCase.BuiltIn)
        {
            // SpoUserRole: repointing original admin Role -> Clerk, deleting admin assignment (including after in-memory mutation).
            await AssertManagerDeniedAsync(s => s.Query<SpoUserRole>().Single(a => a.Id == adminAssignmentId).Role = s.Query<SpoRole>().Single(r => r.Name == "Test.Clerk"));
            await AssertManagerDeniedAsync(s =>
            {
                var a = s.Query<SpoUserRole>().Single(x => x.Id == adminAssignmentId);
                a.Role = s.Query<SpoRole>().Single(r => r.Name == "Test.Clerk");
                s.Delete(a);
            });
            await AssertManagerDeniedAsync(s => s.Delete(s.Query<SpoUserRole>().Single(x => x.Id == adminAssignmentId)));

            // SpoUser reaching admin (directly or through implied role): manager cannot edit or delete.
            await AssertManagerDeniedAsync(s => s.Query<SpoUser>().Single(u => u.Id == adminUserId).IsActive = false);
            await AssertManagerDeniedAsync(s => s.Delete(s.Query<SpoUser>().Single(u => u.Id == adminUserId)));
            await AssertManagerDeniedAsync(s => s.Query<SpoUser>().Single(u => u.Id == wrappedAdminUserId).IsActive = false);
            await AssertManagerDeniedAsync(s => s.Delete(s.Query<SpoUser>().Single(u => u.Id == wrappedAdminUserId)));

            // Plain user can still be edited by a tenant-wide manager.
            using (var space = Open(env, await ActorAsync(env, "Test.Manager")))
            {
                space.Query<SpoUser>().Single(u => u.Id == plainUserId).DisplayName = "Updated";
                await CommitAsync(space, asyncCommit);
            }
        }

        // Administrator can delete the protected field.
        using (var space = Open(env, await ActorAsync(env, "Test.Admin")))
        {
            space.Delete(space.Query<SpoProtectedField>().Single(p => p.Id == protectedFieldId));
            await CommitAsync(space, asyncCommit);
        }
    }
}
