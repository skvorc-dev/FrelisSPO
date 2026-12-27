using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>A row the direct writes change.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4e11")]
public sealed partial class DwItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

public sealed class DirectWriteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DwItem.SpoMetadata];
}

/// <summary>
/// The writes that do not go through a commit (a set statement, a raw statement) check the context against the stored user and rules inside their own
/// transaction, as a commit does (card P1.F14.5): an ObjectSpace opened before the change writes nothing on the older rules.
/// </summary>
public abstract class DirectWriteRecheckTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string DataRole = "Dw.Data";

    private sealed record Env(ISpoObjectSpaceFactory Factory, ISpoSecurity Security) : IDisposable
    {
        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private async Task<Env> MakeAsync()
    {
        var definition = new SpoModelBuilder().UseSecurity(o => o.Roles(r =>
        {
            r.Add("Dw.Full").Allow<DwItem>(SpoOperations.All);
            r.Add("Dw.Reader").Allow<DwItem>(SpoOperations.Read);
            r.Add("Dw.Small").Allow<DwItem>(SpoOperations.Read).Allow<DwItem>(SpoOperations.Write | SpoOperations.Delete, i => i.Amount < 100);
        })).AddModule<DirectWriteModule>().Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        using var space = factory.CreateSystemObjectSpace("test");
        // A role kept in the database, whose rule the tests change; a role defined in code keeps its rules.
        var role = space.CreateObject<SpoRole>();
        role.Name = DataRole;
        var rule = space.CreateObject<SpoAccessRule>();
        (rule.Role, rule.EntityId, rule.Operations) = (role, DwItem.SpoMetadata.Id.Value, (int)(SpoOperations.Read | SpoOperations.Write));
        foreach (var (title, amount) in new[] { ("small", 10), ("big", 500) })
        {
            var item = space.CreateObject<DwItem>();
            (item.Title, item.Amount) = (title, amount);
        }
        await space.CommitChangesAsync();
        return new Env(factory, security);
    }

    private static void Assign(ISpoObjectSpace space, SpoUser user, string role)
    {
        var assignment = space.CreateObject<SpoUserRole>();
        assignment.User = user;
        assignment.Role = space.Query<SpoRole>().Single(r => r.Name == role);
        assignment.Company = Guid.Empty;
    }

    // An ObjectSpace of a user with every right, already open: it has read once and holds the rules of that moment.
    private static async Task<(ISpoObjectSpace Space, Guid User)> OpenedAsync(Env env, params string[] roles)
    {
        SpoUser user;
        using (var setup = env.Factory.CreateSystemObjectSpace("test"))
        {
            user = setup.CreateObject<SpoUser>();
            user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
            user.IsActive = true;
            foreach (var role in roles)
                Assign(setup, user, role);
            await setup.CommitChangesAsync();
        }
        var context = await env.Security.CreateContextAsync(null, user.Id, user.SecurityStamp);
        var space = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        Assert.Equal(2, space.Query<DwItem>().Count());
        return (space, user.Id);
    }

    private static async Task DeactivateAsync(Env env, Guid user)
    {
        using var admin = env.Factory.CreateSystemObjectSpace("test");
        admin.GetObjectByKey<SpoUser>(user)!.IsActive = false;
        await admin.CommitChangesAsync();
    }

    // The rule of the role changes, not the user: the user's stamp stays, the version of the security data moves.
    private static async Task ChangeRuleAsync(Env env, SpoOperations operations)
    {
        using var admin = env.Factory.CreateSystemObjectSpace("test");
        admin.Query<SpoAccessRule>().Single(r => r.Role.Name == DataRole).Operations = (int)operations;
        await admin.CommitChangesAsync();
    }

    private static string[] Titles(Env env)
    {
        using var check = env.Factory.CreateSystemObjectSpace("test");
        return [.. check.Query<DwItem>().OrderBy(i => i.Amount).Select(i => i.Title)];
    }

    private static async Task<int> UpdateAsync(ISpoObjectSpace space, bool async) => async
        ? await space.Query<DwItem>().WithoutHooks().ExecuteUpdateAsync(s => s.Set(i => i.Title, "changed"))
        : space.Query<DwItem>().WithoutHooks().ExecuteUpdate(s => s.Set(i => i.Title, "changed"));

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeactivatedUsersOpenObjectSpaceRunsNoSetStatement(bool async)
    {
        using var env = await MakeAsync();
        var (space, user) = await OpenedAsync(env, "Dw.Full");
        using var opened = space;
        await DeactivateAsync(env, user);

        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => UpdateAsync(space, async));
        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(async () =>
            _ = async ? await space.Query<DwItem>().WithoutHooks().ExecuteDeleteAsync() : space.Query<DwItem>().WithoutHooks().ExecuteDelete());
        Assert.Equal(["small", "big"], Titles(env));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeactivatedUsersOpenObjectSpaceRunsNoRawWrite(bool async)
    {
        using var env = await MakeAsync();
        var (space, user) = await OpenedAsync(env, "Dw.Full");
        using var opened = space;
        var options = new SpoSqlWriteOptions { AcceptUnfiltered = true, Reason = "test", Tables = [typeof(DwItem)] };
        Assert.Equal(2, space.ExecuteSql($"UPDATE {SpoSql.Table<DwItem>()} SET {SpoSql.Identifier("Amount")} = {1}", options)); // allowed while the user is active
        await DeactivateAsync(env, user);

        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(async () => _ = async
            ? await space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<DwItem>()} SET {SpoSql.Identifier("Amount")} = {2}", options)
            : space.ExecuteSql($"UPDATE {SpoSql.Table<DwItem>()} SET {SpoSql.Identifier("Amount")} = {2}", options));
        using var check = env.Factory.CreateSystemObjectSpace("test");
        Assert.Equal(2, check.Query<DwItem>().Count(i => i.Amount == 1));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASetStatementWithoutTheRightIsRefusedNotAnsweredWithNoRows(bool async)
    {
        using var env = await MakeAsync();
        var (space, _) = await OpenedAsync(env, "Dw.Reader");
        using var opened = space;

        var update = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => UpdateAsync(space, async));
        var delete = await Assert.ThrowsAsync<SpoAccessDeniedException>(async () =>
            _ = async ? await space.Query<DwItem>().WithoutHooks().ExecuteDeleteAsync() : space.Query<DwItem>().WithoutHooks().ExecuteDelete());

        Assert.Equal(("SPO1168", SpoWriteOperation.Update, DenialExplanation.TypeNotGranted), (update.Code, update.Operation, update.ReasonCode));
        Assert.Equal(("SPO1168", SpoWriteOperation.Delete, DenialExplanation.TypeNotGranted), (delete.Code, delete.Operation, delete.ReasonCode));
        Assert.Equal(["small", "big"], Titles(env));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightGivenAfterTheObjectSpaceOpenedCountsForASetStatement(bool async)
    {
        using var env = await MakeAsync();
        await ChangeRuleAsync(env, SpoOperations.Read);
        var (space, _) = await OpenedAsync(env, DataRole);
        using var opened = space;
        await ChangeRuleAsync(env, SpoOperations.Read | SpoOperations.Write);

        Assert.Equal(2, await UpdateAsync(space, async));
    }

    // A set statement runs no hook, and the hooks are what tells other processes and open ObjectSpaces of a changed right.
    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASystemSetStatementChangesNoRight(bool async)
    {
        using var env = await MakeAsync();
        var (opened, user) = await OpenedAsync(env, "Dw.Reader", DataRole);
        opened.Dispose();
        using var system = env.Factory.CreateSystemObjectSpace("test");

        async Task Refused<T>(IQueryable<T> query, Func<SpoSetBuilder<T>, SpoSetBuilder<T>>? set = null) where T : SPOLiteObject
        {
            var rows = query.WithoutHooks();
            var error = await Assert.ThrowsAsync<SpoAccessDeniedException>(async () => _ = (set, async) switch
            {
                (null, true) => await rows.ExecuteDeleteAsync(),
                (null, false) => rows.ExecuteDelete(),
                (_, true) => await rows.ExecuteUpdateAsync(set),
                _ => rows.ExecuteUpdate(set),
            });
            Assert.Equal(DenialExplanation.HookBypassed, error.ReasonCode);
        }

        await Refused(system.Query<SpoUserRole>());
        await Refused(system.Query<SpoAccessRule>());
        await Refused(system.Query<SpoAccessRule>(), s => s.Set(r => r.Operations, (int)SpoOperations.All));
        await Refused(system.Query<SpoMemberGrant>());
        await Refused(system.Query<SpoOperationGrant>());
        await Refused(system.Query<SpoProtectedField>());
        await Refused(system.Query<SpoRoleImplies>());
        await Refused(system.Query<SpoRole>());
        await Refused(system.Query<SpoUserCompany>());
        await Refused(system.Query<SpoSecuritySettings>());
        await Refused(system.Query<SpoSecurityVersion>(), s => s.Set(v => v.Counter, 0L));
        await Refused(system.Query<SpoUser>());
        await Refused(system.Query<SpoUser>(), s => s.Set(u => u.IsActive, false));
        await Refused(system.Query<SpoUser>(), s => s.Set(u => u.UserName, "other"));

        Assert.Equal(1, async
            ? await system.Query<SpoUser>().Where(u => u.Id == user).WithoutHooks().ExecuteUpdateAsync(s => s.Set(u => u.DisplayName, "Shown"))
            : system.Query<SpoUser>().Where(u => u.Id == user).WithoutHooks().ExecuteUpdate(s => s.Set(u => u.DisplayName, "Shown")));
        using var check = env.Factory.CreateSystemObjectSpace("test");
        var stored = check.GetObjectByKey<SpoUser>(user)!;
        Assert.Equal(("Shown", true), (stored.DisplayName, stored.IsActive));
        Assert.Equal(2, check.Query<SpoUserRole>().Count(r => r.User.Id == user));
    }

    // The supported way: the objects are deleted by a commit, and an ObjectSpace that was already open writes nothing more on the old right.
    [ConformanceFact]
    public async Task ARoleTakenByACommitEndsTheRightOfAnOpenObjectSpace()
    {
        using var env = await MakeAsync();
        var (space, user) = await OpenedAsync(env, DataRole);
        using var opened = space;
        using (var admin = env.Factory.CreateSystemObjectSpace("test"))
        {
            foreach (var assignment in admin.Query<SpoUserRole>().Where(r => r.User.Id == user).ToList())
                admin.Delete(assignment);
            await admin.CommitChangesAsync();
        }

        await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => UpdateAsync(space, true));
        Assert.Equal(["small", "big"], Titles(env));
    }

    [ConformanceFact]
    public async Task ARightGrantedElsewhereIsSeenByTheNextSetStatement()
    {
        using var env = await MakeAsync();
        await ChangeRuleAsync(env, SpoOperations.Read);
        var (space, _) = await OpenedAsync(env, "Dw.Small", DataRole);
        using var opened = space;
        Assert.Equal(1, await UpdateAsync(space, true)); // the small one only
        await ChangeRuleAsync(env, SpoOperations.Read | SpoOperations.Write);

        Assert.Equal(2, await UpdateAsync(space, true));
        Assert.Equal(["changed", "changed"], Titles(env));
    }

    [ConformanceTheory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ARuleNarrowedElsewhereNarrowsTheNextSetStatement(bool async, bool inBlock)
    {
        using var env = await MakeAsync();
        var (space, _) = await OpenedAsync(env, "Dw.Small", DataRole);
        using var opened = space;
        await ChangeRuleAsync(env, SpoOperations.Read);

        var changed = 0;
        if (inBlock)
            await space.ExecuteInTransactionAsync(async _ => changed = await UpdateAsync(space, async));
        else
            changed = await UpdateAsync(space, async);
        Assert.Equal(1, changed);
        Assert.Equal(["changed", "big"], Titles(env));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightTakenElsewhereRefusesTheNextSetStatement(bool inBlock)
    {
        using var env = await MakeAsync();
        var (space, _) = await OpenedAsync(env, DataRole);
        using var opened = space;
        await ChangeRuleAsync(env, SpoOperations.Read);

        async Task RefusedAsync() => Assert.Equal(DenialExplanation.TypeNotGranted,
            (await Assert.ThrowsAsync<SpoAccessDeniedException>(() => UpdateAsync(space, true))).ReasonCode);
        if (inBlock)
            await space.ExecuteInTransactionAsync(async _ => await RefusedAsync());
        else
            await RefusedAsync();
        Assert.Equal(["small", "big"], Titles(env));
    }
}
