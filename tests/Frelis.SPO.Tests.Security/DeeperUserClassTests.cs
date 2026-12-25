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

[SpoEntity("7a1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d01"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class DuUser : SpoUser
{
    [SpoField(1000), SpoMaxLength(40)] public string? Department { get => field; set => SetPropertyValue(nameof(Department), ref field, value); }
}

[SpoEntity("7a1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class DuStaff : DuUser
{
    [SpoField(1100)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

public sealed class DuModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DuUser.SpoMetadata, DuStaff.SpoMetadata];
}

/// <summary>What the package keeps for its user class holds for every application class below it, at any depth, and for rules that were rolled back.</summary>
public abstract class DeeperUserClassTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Password = "sample-domain-password-42";

    private sealed record Env(ISpoObjectSpaceFactory Factory, ISpoSecurity Security, ISpoUserService Users) : IDisposable
    {
        public void Dispose() => ((IDisposable)Factory).Dispose();

        internal ISpoObjectSpace System() => Factory.CreateSystemObjectSpace("test");

        internal ISpoObjectSpace Open(SpoSecurityContext context) => Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
    }

    private async Task<Env> MakeAsync()
    {
        var definition = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, o => o
            .PasswordHashing(maxConcurrentPasswordHashes: 2)
            .Roles(r =>
            {
                r.Add("Admin").Administrative();
                r.Add("Manager").AllowOperation("security.manage").Allow<RuleAsset>(SpoOperations.All).Allow<SpoUser>(SpoOperations.Read);
                r.Add("Hr").Allow<DuUser>(SpoOperations.All).Allow<DuStaff>(SpoOperations.All).Allow<SpoUser>(SpoOperations.Read);
            })).AddModule<RuleModelModule>().AddModule<DuModule>().Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        return new Env(factory, security, SpoSecurity.CreateUserService(definition));
    }

    private static async Task<Guid> UserAsync<T>(Env env, string name, string? role)
        where T : SpoUser
    {
        using var space = env.System();
        var user = await env.Users.CreateUserAsync<T>(space, name, Password);
        if (role is not null)
            await env.Users.AssignRoleAsync(space, user, role, Guid.Empty);
        await space.CommitChangesAsync();
        return user.Id;
    }

    private static async Task<SpoSecurityContext> ContextAsync(Env env, Guid user)
    {
        Guid stamp;
        using (var space = env.System())
            stamp = (await space.Query<SpoUser>().Where(u => u.Id == user).Select(u => u.SecurityStamp).ToListAsync())[0];
        return await env.Security.CreateContextAsync(null, user, stamp);
    }

    [ConformanceFact]
    public async Task ASetStatementOnAUserClassAtAnyDepthIsRefused()
    {
        using var env = await MakeAsync();
        var hr = await UserAsync<SpoUser>(env, "hr", "Hr");
        var admin = await UserAsync<DuStaff>(env, "admin", "Admin");
        string before;
        using (var system = env.System())
            before = system.GetObjectByKey<SpoUser>(admin)!.PasswordHash!;

        using var space = env.Open(await ContextAsync(env, hr));
        var staff = space.Query<DuStaff>().Where(u => u.Id == admin).WithoutHooks();
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => staff.ExecuteUpdateAsync(s => s.Set(u => u.PasswordHash, "another")));
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => staff.ExecuteUpdateAsync(s => s.Set(u => u.IsActive, false)));
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => staff.ExecuteUpdateAsync(s => s.Set(u => u.Level, 1)));
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => staff.ExecuteDeleteAsync());

        using var check = env.System();
        var stored = check.GetObjectByKey<DuStaff>(admin)!;
        Assert.Equal((before, true, 0), (stored.PasswordHash, stored.IsActive, stored.Level));
    }

    [ConformanceFact]
    public async Task ARuleTheApplicationRolledBackGrantsNothing()
    {
        using var env = await MakeAsync();
        var user = await UserAsync<SpoUser>(env, "manager", "Manager");
        using (var space = env.System())
        {
            var role = space.CreateObject<SpoRole>();
            role.Name = "Own";
            var assignment = space.CreateObject<SpoUserRole>();
            (assignment.User, assignment.Role, assignment.Company) = (space.GetObjectByKey<SpoUser>(user)!, role, Guid.Empty);
            await space.CommitChangesAsync();
        }
        var manager = await ContextAsync(env, user);
        async Task ReadAsync()
        {
            using var space = env.Open(manager);
            await space.Query<RuleEmployee>().CountAsync();
        }
        await Assert.ThrowsAsync<SpoAccessDeniedException>(ReadAsync);

        SpoModel model;
        using (var space = env.System())
            model = ((SpoObjectSpace)space).Model;
        using (var app = Db.OpenApplicationConnection())
        {
            app.Begin();
            using (var space = app.OpenObjectSpace(model, true, manager))
            {
                SpoRole role;
                using (PackageReads.Elevate(space))
                    role = space.Query<SpoRole>().Single(r => r.Name == "Own");
                var rule = space.CreateObject<SpoAccessRule>();
                (rule.Role, rule.EntityId, rule.Operations) = (role, RuleEmployee.SpoMetadata.Id.Value, (int)SpoOperations.Read);
                await space.CommitChangesAsync();
                space.CreateObject<RuleAsset>().Name = "second commit";
                await space.CommitChangesAsync();
            }
            app.Rollback();
        }

        await Assert.ThrowsAsync<SpoAccessDeniedException>(ReadAsync);
    }
}
