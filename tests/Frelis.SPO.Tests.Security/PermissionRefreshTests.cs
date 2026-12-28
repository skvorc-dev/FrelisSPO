using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Refresh at the first database call, the cache key and the bound (card P1.F14.5, D-89, D-149, D-178 (2)) on every provider: an injected clock tells the
/// interval, a second instance (its own realm over the same database) stands for another process, external identities with other role sets get other sets.
/// </summary>
public abstract class PermissionRefreshTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid EmployeeId = RuleEmployee.SpoMetadata.Id.Value;

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2027, 1, 5, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        internal void Advance(TimeSpan by) => now += by;
    }

    private sealed class Env(ISpoObjectSpaceFactory factory, ISpoSecurity security, SecurityRuntime runtime, bool external) : IDisposable
    {
        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        internal SecurityRuntime Runtime { get; } = runtime;

        internal bool External { get; } = external;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private Env Make(SecurityCase shape, Clock clock, bool companyMode = false, int? cache = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            if (cache is { } size)
                o.PermissionCacheSize(size);
            o.Roles(r => r.Add("Test.Clerk").Allow<RuleEmployee>(SpoOperations.Read));
        }).AddModule<RuleModelModule>().UseTenantMode().UseTimeProvider(clock);
        if (companyMode)
            builder.UseCompanyMode();
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        return new Env(factory, security, ((SecurityRealm)definition.Options.ContextAdmission!).Runtime!, shape == SecurityCase.External);
    }

    private static ISpoObjectSpace SystemSpace(Env env) => env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA));

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) => env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static async Task<SpoSecurityContext> ActorAsync(Env env, params string[] roles)
    {
        if (env.External)
            return env.Security.CreateContext(new SpoExternalIdentity { UserId = "u-" + Guid.CreateVersion7().ToString("N"), TenantId = TenantA, Roles = roles });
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
        return await env.Security.CreateContextAsync(TenantA, user.Id, user.SecurityStamp);
    }

    private static async Task GrantWriteAsync(Env env, string role)
    {
        using var space = SystemSpace(env);
        var rule = space.CreateObject<SpoAccessRule>();
        rule.Role = space.Query<SpoRole>().Single(r => r.Name == role);
        rule.EntityId = EmployeeId;
        rule.Operations = (int)(SpoOperations.Read | SpoOperations.Write);
        await space.CommitChangesAsync();
    }

    private static async Task<SpoRole> NewRoleAsync(Env env, string name)
    {
        using var space = SystemSpace(env);
        var role = space.CreateObject<SpoRole>();
        role.Name = name;
        await space.CommitChangesAsync();
        return role;
    }

    private static async Task<bool> WritesAsync(Env env, SpoSecurityContext actor)
    {
        using var space = Open(env, actor);
        await space.Query<RuleEmployee>().CountAsync(); // the first call: the refresh
        return env.Runtime.PermissionsOf(space, null)!.Allows(EmployeeId, SpoOperations.Write);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ARuleChangeInAnotherInstanceReachesReadsWithinTheInterval(SecurityCase shape)
    {
        var clock = new Clock();
        using var mine = Make(shape, clock);
        await mine.Security.SeedRolesAsync(TenantA);
        await NewRoleAsync(mine, "Data.Writer");
        var actor = await ActorAsync(mine, "Test.Clerk", "Data.Writer");
        Assert.False(await WritesAsync(mine, actor));
        var reads = mine.Runtime.VersionReads;

        using (var other = Make(shape, clock))
            await GrantWriteAsync(other, "Data.Writer"); // a change this instance's sink never hears of

        Assert.False(await WritesAsync(mine, actor)); // within the interval nothing is read
        Assert.Equal(reads, mine.Runtime.VersionReads);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True(await WritesAsync(mine, actor));
        Assert.Equal(reads + 1, mine.Runtime.VersionReads);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AChangeInThisInstanceIsSeenAtOnce(SecurityCase shape)
    {
        using var env = Make(shape, new Clock());
        await env.Security.SeedRolesAsync(TenantA);
        await NewRoleAsync(env, "Data.Writer");
        var actor = await ActorAsync(env, "Test.Clerk", "Data.Writer");
        Assert.False(await WritesAsync(env, actor));
        await GrantWriteAsync(env, "Data.Writer");
        Assert.True(await WritesAsync(env, actor));
    }

    [ConformanceFact]
    public async Task ACursorIsRefusedAfterTheSecurityVersionChanged()
    {
        using var env = Make(SecurityCase.BuiltIn, new Clock());
        await env.Security.SeedRolesAsync(TenantA);
        await NewRoleAsync(env, "Data.Writer");
        var actor = await ActorAsync(env, "Test.Clerk", "Data.Writer");
        using (var system = SystemSpace(env))
        {
            foreach (var name in new[] { "ann", "bob" })
                system.CreateObject<RuleEmployee>().Name = name;
            await system.CommitChangesAsync();
        }

        static IQueryable<RuleEmployee> ByName(ISpoObjectSpace space) => space.Query<RuleEmployee>().OrderBy(e => e.Name);
        string cursor;
        using (var space = Open(env, actor))
        {
            cursor = (await ByName(space).ToPageAfterAsync(null, 1)).NextCursor!;
            Assert.Single((await ByName(space).ToPageAfterAsync(cursor, 1)).Items);
        }

        await GrantWriteAsync(env, "Data.Writer"); // the same rows, another security version
        using var after = Open(env, actor);
        var refused = await Assert.ThrowsAsync<SpoCursorException>(() => ByName(after).ToPageAfterAsync(cursor, 1));
        Assert.Equal("SPO1284", refused.Code);
    }

    [ConformanceFact]
    public async Task ADeactivatedUsersNextFirstCallIsTheExpiredErrorAndTheObjectSpaceStaysUnopened()
    {
        using var env = Make(SecurityCase.BuiltIn, new Clock());
        await env.Security.SeedRolesAsync(TenantA);
        var actor = await ActorAsync(env, "Test.Clerk");
        using (var space = Open(env, actor))
            Assert.Equal(0, await space.Query<RuleEmployee>().CountAsync());

        using (var system = SystemSpace(env))
        {
            system.Query<SpoUser>().Single(u => u.Id == actor.UserKey!.Value).IsActive = false;
            await system.CommitChangesAsync();
        }
        using var refused = Open(env, actor);
        var error = await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => refused.Query<RuleEmployee>().CountAsync());
        Assert.Equal(SpoSecurityContextExpiredException.ErrorCode, error.Code);
        // The next call asks again and is refused again: the failed first call left nothing half open.
        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => refused.Query<RuleEmployee>().CountAsync());
    }

    [ConformanceFact]
    public async Task AnExternalIdentityWithAnotherRoleSetGetsAnotherSetAndNeverTheOldEntry()
    {
        using var env = Make(SecurityCase.External, new Clock());
        await env.Security.SeedRolesAsync(TenantA);
        await NewRoleAsync(env, "Data.Writer");
        await GrantWriteAsync(env, "Data.Writer");

        SpoSecurityContext Identity(string user, params string[] roles) => env.Security.CreateContext(new SpoExternalIdentity { UserId = user, TenantId = TenantA, Roles = roles });

        Task<EffectivePermissions> SetOf(SpoSecurityContext actor) => env.Runtime.KnowAsync(actor, true, default).AsTask().ContinueWith(t => t.Result.For(null)!);

        var clerk = await SetOf(Identity("same", "Test.Clerk"));
        var writer = await SetOf(Identity("same", "Test.Clerk", "Data.Writer"));
        Assert.NotSame(clerk, writer);
        Assert.False(clerk.Allows(EmployeeId, SpoOperations.Write));
        Assert.True(writer.Allows(EmployeeId, SpoOperations.Write));
        // The same set again is the cached instance; an unknown name is part of the key and grants nothing.
        Assert.Same(writer, await SetOf(Identity("same", "Data.Writer", "Test.Clerk")));
        var unknown = await SetOf(Identity("same", "Test.Clerk", "No.Such.Role"));
        Assert.NotSame(clerk, unknown);
        Assert.False(unknown.Allows(EmployeeId, SpoOperations.Write));
        Assert.Equal(["No.Such.Role"], unknown.UnknownNames);
    }

    [ConformanceFact]
    public async Task RolesPerCompanyGiveEachCompanyExactlyItsEntry()
    {
        using var env = Make(SecurityCase.External, new Clock(), companyMode: true);
        await env.Security.SeedRolesAsync(TenantA);
        await NewRoleAsync(env, "Data.Writer");
        await GrantWriteAsync(env, "Data.Writer");
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        var context = env.Security.CreateContext(new SpoExternalIdentity
        {
            UserId = "u", TenantId = TenantA, AllowedCompanyIds = [a, b, c],
            CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>> { [a] = ["Test.Clerk", "Data.Writer"], [b] = ["Test.Clerk"] },
        }).WithCompany(a).WithActiveCompanies([b, c]);
        Assert.Equal(["Data.Writer", "Test.Clerk"], context.Roles.Order(StringComparer.Ordinal).ToArray());

        var knowledge = await env.Runtime.KnowAsync(context, true, default);
        Assert.True(knowledge.For(a)!.Allows(EmployeeId, SpoOperations.Write));
        Assert.False(knowledge.For(b)!.Allows(EmployeeId, SpoOperations.Write));
        Assert.True(knowledge.For(b)!.Allows(EmployeeId, SpoOperations.Read));
        Assert.False(knowledge.For(c)!.Allows(EmployeeId, SpoOperations.Read)); // no entry: no roles

        Assert.Throws<SpoSecurityException>(() => env.Security.CreateContext(new SpoExternalIdentity
        {
            UserId = "u", TenantId = TenantA, AllowedCompanyIds = [a], CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>> { [b] = ["Test.Clerk"] },
        }));
    }

    [ConformanceFact]
    public async Task AUserObservationIsRefreshedAfterEvictionAndAnAccessChange()
    {
        using var env = Make(SecurityCase.BuiltIn, new Clock(), cache: 2);
        await env.Security.SeedRolesAsync(TenantA);
        var first = await ActorAsync(env, "Test.Clerk");
        var second = await ActorAsync(env, "Test.Clerk");
        var third = await ActorAsync(env, "Test.Clerk");
        await ReadAsync(first);
        await ReadAsync(second);
        await ReadAsync(third);

        var before = env.Runtime.VersionReads;
        await ReadAsync(first);
        Assert.Equal(before + 1, env.Runtime.VersionReads);

        await using (var setup = SystemSpace(env))
        {
            var user = Assert.IsType<SpoUser>(await setup.GetObjectByKeyAsync<SpoUser>(first.UserKey!.Value));
            user.IsActive = false;
            await setup.CommitChangesAsync();
        }
        await ReadAsync(second);
        await ReadAsync(third);
        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => ReadAsync(first));

        async Task ReadAsync(SpoSecurityContext actor)
        {
            await using var space = Open(env, actor);
            Assert.Equal(0, await space.Query<RuleEmployee>().CountAsync());
        }
    }

    [ConformanceFact]
    public async Task ContextsWithManyRandomRoleSetsKeepTheCacheWithinItsBound()
    {
        using var env = Make(SecurityCase.External, new Clock(), cache: 8);
        await env.Security.SeedRolesAsync(TenantA);
        var random = new Random(7);
        for (var i = 0; i < 60; i++)
        {
            var roles = Enumerable.Range(0, random.Next(1, 4)).Select(_ => "Role." + random.Next(0, 500)).Distinct().Append("Test.Clerk").ToArray();
            var actor = env.Security.CreateContext(new SpoExternalIdentity { UserId = "u" + i, TenantId = TenantA, Roles = roles });
            using var space = Open(env, actor);
            await space.Query<RuleEmployee>().CountAsync();
            Assert.True(env.Runtime.Cache.Count <= 8);
        }
        Assert.Equal(8, env.Runtime.Cache.Capacity);
    }
}
