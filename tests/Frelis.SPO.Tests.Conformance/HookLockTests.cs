using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of one test do, and one list of what happened in order: locks taken and server hooks run.</summary>
public sealed class HlHooks
{
    public List<string> Trace { get; } = [];

    public Action<SPOLiteObject, SpoSavingContext>? Server { get; set; }
}

public static class HlScript
{
    private static readonly AsyncLocal<HlHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static HlHooks Now => Current.Value ??= new HlHooks();

    public static void Server(SPOLiteObject entity, string name, SpoSavingContext save)
    {
        Now.Trace.Add("server " + name);
        Now.Server?.Invoke(entity, save);
    }
}

// The commit locks the row exclusively before the server hook runs.
[SpoEntity("a4d7a2ff-6a62-4275-8141-a79ac70a8354")]
public partial class HlAccount : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Balance { get => field; set => SetPropertyValue(nameof(Balance), ref field, value); }

    [SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)]
    protected override void OnSavingServer(SpoSavingContext save) => HlScript.Server(this, Name, save);
}

// No version: a shared lock, and a row that is gone is "row missing".
[SpoEntity("12beb2b1-6ab3-457b-8798-7d9330506116")]
public partial class HlCounter : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }

    [SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Shared)]
    protected override void OnSavingServer(SpoSavingContext save) => HlScript.Server(this, Name, save);
}

// A server hook without a lock.
[SpoEntity("34aeaa35-f8cf-4bc3-8494-f38f67a2a649")]
public partial class HlPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    protected override void OnSavingServer(SpoSavingContext save) => HlScript.Server(this, Name, save);
}

public sealed class HookLockModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HlAccount.SpoMetadata, HlCounter.SpoMetadata, HlPlain.SpoMetadata];
}

/// <summary>
/// <c>[SpoHook(SpoHookSide.Server, Lock = …)]</c> (D-86, card P1.F7.4): the commit locks the existing rows of the objects it saves
/// whose class asks for it, in a fixed order, before any server hook runs. What the lock does to another transaction is in
/// <see cref="RowLockTests"/>.
/// </summary>
/// <remarks>The trace has "lock &lt;mode&gt; &lt;table&gt;" for every locked read and "server &lt;name&gt;" for every server hook, in the order they happened.</remarks>
public abstract class HookLockTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 15, 15, 0, 0, TimeSpan.Zero));
    private readonly List<SpoKeyValue> _lockedKeys = [];
    private SpoModel? _model;

    private static List<string> Trace => HlScript.Now.Trace;

    private SpoModel Model
    {
        get
        {
            var script = HlScript.Now; // created here, in the test's own flow: a commit runs as an async method even when it is called sync
            return _model ??= new SpoModelBuilder().AddModule<HookLockModule>().UseTimeProvider(_time).Build(new CommitFaultProvider(NewProvider(),
                onWrite: entry =>
                {
                    if (entry.StartsWith("lock ", StringComparison.Ordinal))
                        script.Trace.Add(entry);
                },
                onLock: _lockedKeys.Add));
        }
    }

    private ISpoObjectSpace Open() => Model.OpenObjectSpace(Db);

    private static HlAccount NewAccount(ISpoObjectSpace space, string name)
    {
        var account = space.CreateObject<HlAccount>();
        (account.Name, account.Balance) = (name, 100);
        return account;
    }

    private long Rows(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void TheRowsAreLockedInTableAndKeyOrderBeforeAnyServerHookRuns()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        using var space = Open();
        var accounts = new[] { NewAccount(space, "a"), NewAccount(space, "b"), NewAccount(space, "c") };
        var counter = space.CreateObject<HlCounter>(7);
        (counter.Name, counter.Value) = ("counter", 1);
        var plain = space.CreateObject<HlPlain>();
        plain.Name = "plain";
        space.CommitChanges();
        // New rows are not locked: there is no row yet. The hooks ran all the same.
        Assert.DoesNotContain(Trace, entry => entry.StartsWith("lock ", StringComparison.Ordinal));
        Assert.Equal(5, Trace.Count);
        Trace.Clear();

        // Changed in an order that is neither the table order nor the key order.
        plain.Name = "plain-2";
        counter.Value = 2;
        foreach (var account in accounts.OrderByDescending(a => a.Id))
            account.Balance++;
        var fresh = NewAccount(space, "fresh");
        space.CommitChanges();

        // Every lock first, then every hook; the class without a lock asks for none.
        Assert.Equal(["lock Exclusive HlAccount", "lock Exclusive HlAccount", "lock Exclusive HlAccount", "lock Shared HlCounter"], Trace.Take(4));
        Assert.Equal(6, Trace.Skip(4).Count(entry => entry.StartsWith("server ", StringComparison.Ordinal))); // the new object's hook too
        Assert.Equal(10, Trace.Count);
        // By table name, then by key: two commits that save the same objects ask for the same locks in the same order.
        Assert.Equal([.. accounts.Select(a => a.Id).Order().Select(id => new SpoKeyValue(id)), new SpoKeyValue(7)], _lockedKeys);
        Assert.False(space.IsModified);
        Assert.NotNull(fresh);
    }

    [ConformanceFact]
    public async Task ARowChangedByAnotherConnectionFailsTheCommitBeforeAnyServerHookRuns()
    {
        await using var space = Open();
        var account = NewAccount(space, "a");
        var other = NewAccount(space, "other");
        await space.CommitChangesAsync();
        Trace.Clear();
        Db.Execute("UPDATE \"HlAccount\" SET \"Version\" = 9 WHERE \"Name\" = 'a'"); // another connection saved the row meanwhile
        account.Balance = 1;
        other.Balance = 2;
        NewAccount(space, "new");

        var conflict = await Assert.ThrowsAsync<SpoConcurrencyException>(() => space.CommitChangesAsync());

        Assert.Same(account, conflict.Object);
        Assert.DoesNotContain(Trace, entry => entry.StartsWith("server ", StringComparison.Ordinal)); // no server hook ran
        Assert.True(space.IsModified); // nothing was written: all three changes are still pending
        Assert.Equal(2, Rows("HlAccount"));
        using var check = Open();
        Assert.All(check.Query<HlAccount>().ToList(), stored => Assert.Equal(100, stored.Balance));
    }

    [ConformanceFact]
    public void ARowThatIsGoneFailsTheCommitBeforeAnyServerHookRuns()
    {
        using var space = Open();
        var counter = space.CreateObject<HlCounter>(1);
        counter.Name = "counter";
        var account = NewAccount(space, "a");
        space.CommitChanges();
        Trace.Clear();
        Db.Execute("DELETE FROM \"HlCounter\"");
        counter.Value = 5;

        // A class without a version: the missing row is reported as such.
        var missing = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
        Assert.Equal(SpoObjectSpaceException.RowMissing, missing.Code);
        Assert.DoesNotContain(Trace, entry => entry.StartsWith("server ", StringComparison.Ordinal));

        space.Rollback();
        Trace.Clear();
        Db.Execute("DELETE FROM \"HlAccount\"");
        account.Balance = 5;
        // A class with a version: the usual concurrency error.
        Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
        Assert.DoesNotContain(Trace, entry => entry.StartsWith("server ", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void InsideABlockEveryCommitLocksAndAnObjectTheBlockWroteIsNoConflict()
    {
        using var space = Open();
        var account = NewAccount(space, "a");
        space.CommitChanges();
        Trace.Clear();

        space.ExecuteInTransaction(_ =>
        {
            account.Balance = 1;
            space.CommitChanges();
            account.Balance = 2; // the row now has the block's own version
            space.CommitChanges();
        });

        Assert.Equal(["lock Exclusive HlAccount", "server a", "lock Exclusive HlAccount", "server a"], Trace);
        using var check = Open();
        Assert.Equal((2, 3L), (check.Query<HlAccount>().Single().Balance, check.Query<HlAccount>().Single().Version));
    }

    [ConformanceFact]
    public void TheHookRunsWithItsRowLockedAndMayReadIt()
    {
        var script = HlScript.Now;
        using var space = Open();
        var account = NewAccount(space, "a");
        space.CommitChanges();
        Trace.Clear();
        HlAccount? seen = null;
        // GetForUpdate in the hook finds the object: it has changes and the locked row still has its version.
        script.Server = (entity, save) => seen = save.Space.GetForUpdate<HlAccount>(entity is HlAccount own ? own.Id : Guid.Empty, SpoLockMode.Exclusive);
        account.Balance = 7;

        space.CommitChanges();

        Assert.Same(account, seen);
        Assert.Equal(["lock Exclusive HlAccount", "server a", "lock Exclusive HlAccount"], Trace);
        using var check = Open();
        Assert.Equal(7, check.Query<HlAccount>().Single().Balance);
    }

    [ConformanceFact]
    public void ADeletedObjectIsNotLockedBecauseItGetsNoServerHook()
    {
        using var space = Open();
        var account = NewAccount(space, "a");
        space.CommitChanges();
        Trace.Clear();

        space.Delete(account);
        space.CommitChanges();

        Assert.Empty(Trace); // D-123: an object pending delete gets no OnSavingServer, so nothing asks for its lock
    }
}
