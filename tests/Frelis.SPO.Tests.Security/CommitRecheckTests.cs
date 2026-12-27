#pragma warning disable SPO0090 // one test commits once per pass on purpose: each pass is the commit whose re-check it counts
using System.Collections.Concurrent;
using System.Diagnostics;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The re-check inside the commit (card P1.F14.5, D-89, D-149) on every provider, in both modes: a commit's write gates see the permission set of the stored
/// version, a commit and a rule change on two connections are serialized, a deactivated user cannot commit, and nothing is read or compiled twice.
/// </summary>
/// <remarks>
/// A test write gate stands for the type grants of later cards: it asks the security runtime what the committing ObjectSpace holds, the way they will. The
/// rule change adds <c>Write</c> on <see cref="RuleEmployee"/> to a data role the actor holds, so "old set" and "new set" are told apart by one answer.
/// </remarks>
public abstract class CommitRecheckTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid EmployeeId = RuleEmployee.SpoMetadata.Id.Value;
    private const string NamedLayer = "named";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    /// <summary>What the gate saw for one watched ObjectSpace, and the barrier it waits on.</summary>
    private sealed class Watch(ISpoObjectSpace space)
    {
        internal ISpoObjectSpace Space { get; } = space;

        internal bool? SawWrite { get; set; }

        internal ManualResetEventSlim Reached { get; } = new();

        internal ManualResetEventSlim? Release { get; init; }
    }

    private sealed class ProbeGate : ISpoWriteGate
    {
        private readonly ConcurrentDictionary<ISpoExecutionContext, Watch> watches = new(ReferenceEqualityComparer.Instance);

        internal SecurityRuntime? Runtime { get; set; }

        internal Watch Watch(ISpoObjectSpace space, bool hold = false)
        {
            var watch = new Watch(space) { Release = hold ? new ManualResetEventSlim() : null };
            watches[space.Context] = watch;
            return watch;
        }

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
        {
            if (watches.TryGetValue(context, out var watch))
            {
                // Only the runtime's table is read: a gate must not call the ObjectSpace.
                watch.SawWrite = Runtime!.PermissionsOf(watch.Space, null)?.Allows(EmployeeId, SpoOperations.Write);
                watch.Reached.Set();
                if (watch.Release is { } release && !release.Wait(Long))
                    throw new TimeoutException("the test did not release the gate");
            }
            return SpoGateResult.Allow;
        }
    }

    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security, ProbeGate gate) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        internal ProbeGate Gate { get; } = gate;

        internal SecurityRuntime Runtime => Gate.Runtime!;

        internal bool External => ((SecurityRealm)Definition.Options.ContextAdmission!).IsExternal;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    private bool HoldsSharedRowLocks => NewProvider().Name is "PostgreSQL";

    protected virtual bool? HasWaitingCommit(ISpoObjectSpace lockHolder) => null;

    protected virtual ISpoProvider CreateCommitProvider() => NewProvider();

    protected virtual (Task Commit, Task Started) StartCommit(ISpoObjectSpace space) =>
        (Task.Run(() => space.CommitChangesAsync()), Task.CompletedTask);

    private async Task AssertCommitWaitsAsync(ISpoObjectSpace lockHolder, Task contender, Task started, string failure)
    {
        Assert.Same(started, await Task.WhenAny(started, contender).WaitAsync(Long));
        var elapsed = Stopwatch.StartNew();
        var waiting = HasWaitingCommit(lockHolder);
        if (waiting is null)
        {
            // SQLite has no waiting-session list. After its connection starts BEGIN IMMEDIATE, observe that
            // the contender cannot finish while the writer still holds its lock.
            await Task.WhenAny(contender, Task.Delay(500));
            Assert.False(contender.IsCompleted, failure);
            return;
        }

        while (waiting == false && elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            Assert.False(contender.IsCompleted, failure);
            await Task.WhenAny(contender, Task.Delay(10));
            waiting = HasWaitingCommit(lockHolder);
        }
        Assert.True(waiting, "the database did not report a session waiting on the held lock");
    }

    private async Task<Env> MakeAsync(SecurityCase shape)
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(r =>
            {
                // Card P1.F14.6 + P1.F14.7: the roles read and insert the employees the tests commit; Write stays off so GrantWrite toggles it.
                r.Add("Test.Manager").AllowOperation("security.manage").Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Create);
                r.Add("Test.Clerk").Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Create);
            });
        }).AddModule<RuleModelModule>().UseTenantMode().Define();
        var gate = new ProbeGate();
        var provider = CreateCommitProvider();
        var connection = provider.HasConnectionSource ? null : Db.ConnectionString;
        void Configure(SpoDataLayerOptions o)
        {
            o.AllowSystemObjectSpace = true;
            o.LockWait = Long;
            o.UseWriteGate(gate);
        }
        // The named layer shares the database of the default one: the security tables are in the default layer, the commit of the named layer reads them there.
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connection, Configure).Add(NamedLayer, definition, provider, connection, Configure));
        var security = SpoSecurity.Create(definition, factory);
        gate.Runtime = ((SecurityRealm)definition.Options.ContextAdmission!).Runtime;
        await security.SeedRolesAsync(TenantA);
        using (var setup = SystemSpace(factory))
        {
            setup.CreateObject<SpoRole>().Name = "Data.Writer";
            await setup.CommitChangesAsync();
        }
        return new Env(definition, factory, security, gate);
    }

    private static ISpoObjectSpace SystemSpace(ISpoObjectSpaceFactory factory) => factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA));

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) => env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    // An actor holding the clerk role and the data role the rule change extends; built-in users are made by onboarding (a system ObjectSpace).
    private static async Task<(SpoSecurityContext Context, Guid? UserKey)> ActorAsync(Env env, params string[] roles)
    {
        if (env.External)
            return (env.Security.CreateContext(new SpoExternalIdentity { UserId = "u-" + Guid.CreateVersion7().ToString("N"), TenantId = TenantA, Roles = roles }), null);
        using var space = SystemSpace(env.Factory);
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
        return (await env.Security.CreateContextAsync(TenantA, user.Id, user.SecurityStamp), user.Id);
    }

    private static Task<(SpoSecurityContext Context, Guid? UserKey)> WriterAsync(Env env) => ActorAsync(env, "Test.Clerk", "Data.Writer");

    // The rule change: Write on employees for the data role.
    private static void GrantWrite(ISpoObjectSpace space)
    {
        var rule = space.CreateObject<SpoAccessRule>();
        rule.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.Writer");
        rule.EntityId = EmployeeId;
        rule.Operations = (int)(SpoOperations.Read | SpoOperations.Write);
    }

    private static long Version(Env env)
    {
        using var space = SystemSpace(env.Factory);
        return space.Query<SpoSecurityVersion>().Single().Counter;
    }

    private static int Employees(Env env)
    {
        using var space = SystemSpace(env.Factory);
        return space.Query<RuleEmployee>().Count();
    }

    private static void AddEmployee(ISpoObjectSpace space, string name) => space.CreateObject<RuleEmployee>().Name = name;

    private static Task CommitAsync(ISpoObjectSpace space, bool async)
    {
        if (async)
            return space.CommitChangesAsync();
        space.CommitChanges();
        return Task.CompletedTask;
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External, true)]
    [InlineData(SecurityCase.External, false)]
    [InlineData(SecurityCase.BuiltIn, true)]
    [InlineData(SecurityCase.BuiltIn, false)]
    public async Task ACommitAfterARuleChangeElsewhereSeesTheNewSetBeforeTheWriteGates(SecurityCase shape, bool async)
    {
        using var env = await MakeAsync(shape);
        var (actor, _) = await WriterAsync(env);
        using var space = Open(env, actor);
        Assert.Equal(0, space.Query<RuleEmployee>().Count()); // the first call: the refresh
        Assert.False(env.Runtime.PermissionsOf(space, null)!.Allows(EmployeeId, SpoOperations.Write));
        var known = env.Runtime.KnowledgeOf(space)!.Version;

        using (var elsewhere = SystemSpace(env.Factory))
        {
            GrantWrite(elsewhere);
            await CommitAsync(elsewhere, async);
        }
        var watch = env.Gate.Watch(space);
        AddEmployee(space, "after");
        await CommitAsync(space, async);

        Assert.True(watch.SawWrite);
        Assert.Equal(known + 1, env.Runtime.KnowledgeOf(space)!.Version);
        Assert.Equal(Version(env), env.Runtime.KnowledgeOf(space)!.Version);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ACommitPastTheRecheckIsSerializedBeforeARuleChange(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (actor, _) = await WriterAsync(env);
        using var space = Open(env, actor);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());
        var before = Version(env);
        var watch = env.Gate.Watch(space, hold: true);
        AddEmployee(space, "first");
        var commit = Task.Run(() => space.CommitChangesAsync());
        Assert.True(watch.Reached.Wait(Long), "the commit did not reach its write gate");

        // The commit now holds the shared lock of the version row (SQLite: the write lock). The rule change on another connection must wait for it.
        using var change = SystemSpace(env.Factory);
        GrantWrite(change);
        var (rule, started) = StartCommit(change);
        try
        {
            await AssertCommitWaitsAsync(space, rule, started, "the rule change committed while a commit past its re-check was running");
        }
        finally
        {
            watch.Release!.Set();
            await Task.WhenAll(commit, rule).WaitAsync(Long);
        }
        Assert.False(watch.SawWrite); // serialized before the change: the old set, and the change was not visible yet
        Assert.Equal(before + 1, Version(env));
        Assert.Equal(1, Employees(env));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ARuleChangeInFlightIsSeenByACommitThatWaitsForIt(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (manager, _) = await ActorAsync(env, "Test.Manager");
        var (actor, _) = await WriterAsync(env);
        using var space = Open(env, actor);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());
        var before = Version(env);

        // The rule change, by a security manager, stops in its own write gate: it holds the version row exclusively from its server-hook lock.
        using var change = Open(env, manager);
        Assert.Equal(0, change.Query<RuleEmployee>().Count());
        var held = env.Gate.Watch(change, hold: true);
        GrantWrite(change);
        var rule = Task.Run(() => change.CommitChangesAsync());
        Assert.True(held.Reached.Wait(Long), "the rule change did not reach its write gate");
        Assert.False(held.SawWrite); // its own pending rule grants it nothing

        var watch = env.Gate.Watch(space);
        AddEmployee(space, "second");
        var (commit, started) = StartCommit(space);
        var waitForRule = HoldsSharedRowLocks || NewProvider().Name == "SQLite";
        try
        {
            if (waitForRule)
            {
                // PostgreSQL: FOR SHARE waits for FOR NO KEY UPDATE. SQLite: the second writer waits for the write lock.
                await AssertCommitWaitsAsync(change, commit, started, "a commit passed its re-check while a rule change held the version row");
            }
            else
            {
                // SQL Server can share the held update lock and reads the old version. The rule change is still held in its gate.
                await commit.WaitAsync(Long);
                Assert.False(rule.IsCompleted, "the rule change committed before the commit that read the old version");
                Assert.False(watch.SawWrite);
            }
        }
        finally
        {
            held.Release!.Set();
            await Task.WhenAll(rule, commit).WaitAsync(Long);
        }
        if (waitForRule)
            Assert.True(watch.SawWrite); // it read the version after the change committed
        Assert.Equal(before + 1, Version(env));
        Assert.Equal(1, Employees(env));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ASecurityDataCommitPassesTheRecheckWithItsOwnRowLock(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (manager, _) = await ActorAsync(env, "Test.Manager", "Data.Writer");
        using var space = Open(env, manager);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());
        var before = Version(env);
        var watch = env.Gate.Watch(space);

        // A rule and ordinary data in one commit: the version row is locked exclusively and raised by this commit; the re-check reads the stored counter.
        GrantWrite(space);
        AddEmployee(space, "with the rule");
        await space.CommitChangesAsync();
        Assert.False(watch.SawWrite); // a commit does not take rights from its own pending rules
        Assert.Equal(before, env.Runtime.KnowledgeOf(space)!.Version);
        Assert.Equal(before + 1, Version(env));

        AddEmployee(space, "next");
        space.CommitChanges();
        Assert.True(watch.SawWrite);
        Assert.Equal(before + 1, env.Runtime.KnowledgeOf(space)!.Version);
        Assert.Equal(2, Employees(env));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ARuleChangeAfterPlainCommitsAndAChangeElsewhereRaisesTheCurrentVersion(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (manager, _) = await ActorAsync(env, "Test.Manager", "Data.Writer");
        using var space = Open(env, manager);
        var before = Version(env);
        // A plain commit: the re-check reads (and locks) the version row through this ObjectSpace.
        AddEmployee(space, "plain");
        await space.CommitChangesAsync();

        using (var elsewhere = SystemSpace(env.Factory))
        {
            GrantWrite(elsewhere);
            await elsewhere.CommitChangesAsync();
        }
        // The version row this ObjectSpace read is older than the stored one now: the raise must start from the stored counter.
        var rule = space.CreateObject<SpoAccessRule>();
        rule.Role = space.Query<SpoRole>().Single(r => r.Name == "Data.Writer");
        rule.EntityId = RuleAsset.SpoMetadata.Id.Value;
        rule.Operations = (int)SpoOperations.Read;
        await space.CommitChangesAsync();

        Assert.Equal(before + 2, Version(env));
        Assert.Equal(before + 1, env.Runtime.KnowledgeOf(space)!.Version);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ACommitOnANamedLayerSeesARuleChangeMadeInTheDefaultLayer(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (actor, _) = await WriterAsync(env);
        using var space = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = actor }, NamedLayer);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());
        var before = Version(env);

        // The rule change is committed through the default layer, after this ObjectSpace read its set.
        using (var elsewhere = SystemSpace(env.Factory))
        {
            GrantWrite(elsewhere);
            await elsewhere.CommitChangesAsync();
        }
        var watch = env.Gate.Watch(space);
        AddEmployee(space, "named");
        await space.CommitChangesAsync();

        // The re-check read the stored version on a connection of its own (no lock) and recompiled before the write gates asked.
        Assert.True(watch.SawWrite);
        Assert.Equal(before + 1, env.Runtime.KnowledgeOf(space)!.Version);
        Assert.Equal(1, Employees(env));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeactivatedUsersCommitIsRefusedAndWritesNothing(bool async)
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var (actor, userKey) = await WriterAsync(env);
        using var space = Open(env, actor);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());

        using (var admin = SystemSpace(env.Factory))
        {
            admin.Query<SpoUser>().Single(u => u.Id == userKey).IsActive = false;
            await admin.CommitChangesAsync();
        }
        AddEmployee(space, "too late");
        if (async)
            await Assert.ThrowsAsync<SpoSecurityContextExpiredException>(() => space.CommitChangesAsync());
        else
            Assert.Throws<SpoSecurityContextExpiredException>(() => space.CommitChanges());
        Assert.Equal(0, Employees(env));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ManyCommitsReadTheVersionOncePerCommitAndCompileNothing(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        var (actor, _) = await WriterAsync(env);
        var refreshes = env.Runtime.VersionReads;
        using var space = Open(env, actor);
        Assert.Equal(0, space.Query<RuleEmployee>().Count());
        Assert.InRange(env.Runtime.VersionReads - refreshes, 0, 1);
        var (reads, compiles, afterOpen) = (env.Runtime.RecheckReads, env.Runtime.Compiles, env.Runtime.VersionReads);

        const int Commits = 5;
        for (var i = 0; i < Commits; i++)
        {
            AddEmployee(space, "e" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await space.CommitChangesAsync();
        }

        Assert.Equal(Commits, env.Runtime.RecheckReads - reads);
        Assert.Equal(compiles, env.Runtime.Compiles);
        Assert.Equal(afterOpen, env.Runtime.VersionReads);
        Assert.Equal(Commits, Employees(env));
    }

    // Card P1.F14.6b: the seams keep their answers for the ObjectSpace's life; the re-check that installs a newer version makes them ask again.
    [ConformanceTheory]
    [InlineData(SecurityCase.External, true)]
    [InlineData(SecurityCase.External, false)]
    [InlineData(SecurityCase.BuiltIn, true)]
    [InlineData(SecurityCase.BuiltIn, false)]
    public async Task ALongLivedObjectSpaceCommitsUnderTheRuleAsItIsNowNotAsItWasWhenItLoadedTheClass(SecurityCase shape, bool async)
    {
        using var env = await MakeAsync(shape);
        using (var setup = SystemSpace(env.Factory))
        {
            GrantWrite(setup);
            AddEmployee(setup, "e1");
            await setup.CommitChangesAsync();
        }
        var (actor, _) = await WriterAsync(env);
        using var space = Open(env, actor);
        var employee = space.Query<RuleEmployee>().Single();
        employee.Name = "first";
        await CommitAsync(space, async); // the update filter and the gate's evaluators of this ObjectSpace are asked and kept

        using (var elsewhere = SystemSpace(env.Factory))
        {
            elsewhere.Query<SpoAccessRule>().Single(r => r.Role.Name == "Data.Writer").Operations = (int)SpoOperations.Read;
            await elsewhere.CommitChangesAsync();
        }
        employee.Name = "second";
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => CommitAsync(space, async));

        using var read = SystemSpace(env.Factory);
        Assert.Equal("first", read.Query<RuleEmployee>().Single().Name);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ALongLivedObjectSpaceIsRefusedAClassWhoseReadGrantWasTakenAwayAfterItsFirstRead(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using (var setup = SystemSpace(env.Factory))
        {
            GrantWrite(setup);
            AddEmployee(setup, "e1");
            await setup.CommitChangesAsync();
        }
        var (actor, _) = await ActorAsync(env, "Data.Writer");
        using var space = Open(env, actor);
        var employee = space.Query<RuleEmployee>().Single(); // the read grant is asked and kept

        using (var elsewhere = SystemSpace(env.Factory))
        {
            elsewhere.Delete(elsewhere.Query<SpoAccessRule>().Single(r => r.Role.Name == "Data.Writer"));
            await elsewhere.CommitChangesAsync();
        }
        employee.Name = "second"; // a commit with work: its re-check installs the version without the rule
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoAccessDeniedException.TypeNotGranted, Assert.Throws<SpoAccessDeniedException>(() => space.Query<RuleEmployee>().ToList()).ReasonCode);
    }
}
