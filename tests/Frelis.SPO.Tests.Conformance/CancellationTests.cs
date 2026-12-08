using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of <see cref="CnItem"/> do, per test.</summary>
public sealed class CnHooks
{
    public Action<SpoSavingContext>? Saving { get; set; }

    public Func<SpoSavingContext, ValueTask>? SavingAsync { get; set; }

    public Action<SpoSavingContext>? Server { get; set; }

    public Action? Saved { get; set; }

    public List<string> Trace { get; } = [];
}

public static class CnScript
{
    private static readonly AsyncLocal<CnHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static CnHooks Now => Current.Value ??= new CnHooks();
}

[SpoEntity("ea902202-7961-4200-8c0e-49ee0a43431b")]
public partial class CnItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    protected override void OnSaving(SpoSavingContext save)
    {
        CnScript.Now.Trace.Add("saving " + Name);
        CnScript.Now.Saving?.Invoke(save);
    }

    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        CnScript.Now.Trace.Add("saving " + Name);
        CnScript.Now.Saving?.Invoke(save);
        if (CnScript.Now.SavingAsync is { } wait)
            await wait(save);
    }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        CnScript.Now.Trace.Add("server " + Name);
        CnScript.Now.Server?.Invoke(save);
    }

    protected override void OnSaved()
    {
        CnScript.Now.Trace.Add("saved " + Name);
        CnScript.Now.Saved?.Invoke();
    }
}

public sealed class CancellationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CnItem.SpoMetadata];
}

/// <summary>
/// Cancellation per call (card P1.F5.3, D-81, D-29): the linked token of a call, <c>Cancel()</c>, the per-call timeout, the
/// request-aborted token, the commit point, and the browser rule for sync calls.
/// </summary>
public abstract class CancellationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _log = [];
    private Action<string>? _onWrite;
    private Action? _beforeCommit;

    // Logs "begin", every write statement and "commit"; a test can act on a write or fail the COMMIT.
    private SpoModel Model() => new SpoModelBuilder().AddModule<CancellationModule>().Build(CommitFaultProvider.Wrap(NewProvider(),
        onBegin: () => _log.Add("begin"),
        beforeCommit: () =>
        {
            _log.Add("commit");
            _beforeCommit?.Invoke();
        },
        onWrite: statement =>
        {
            _log.Add(statement);
            _onWrite?.Invoke(statement);
        }));

    private static CnHooks Script => CnScript.Now;

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"CnItem\""), System.Globalization.CultureInfo.InvariantCulture);

    private static CnItem Item(ISpoObjectSpace space, string name, int rank = 0)
    {
        var item = space.CreateObject<CnItem>();
        item.Name = name;
        item.Rank = rank;
        return item;
    }

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static SpoObjectSpace Core(ISpoObjectSpace space) => (SpoObjectSpace)space;

    // ---- Cancel() from a hook, in each phase: not by timing ----

    [ConformanceTheory]
    [InlineData("saving", false)]
    [InlineData("saving", true)]
    [InlineData("server", false)]
    [InlineData("server", true)]
    public async Task CancelFromAHookRollsBackKeepsTheChangesAndTheNextCommitSaves(string hook, bool async)
    {
        var model = Model();
        Guid id;
        using (var seed = Open(model))
        {
            id = Item(seed, "stored", 1).Id;
            seed.CommitChanges();
        }

        _ = Script;
        await using var space = Open(model);
        var loaded = space.GetObjectByKey<CnItem>(id)!;
        loaded.Rank = 2;
        var created = Item(space, "new");
        _log.Clear();
        Script.Trace.Clear();
        if (hook == "saving")
            Script.Saving = save => save.Space.Cancel();
        else
            Script.Server = save => save.Space.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Commit(space, async));

        // The saving pass has no transaction; the server hook runs in one, which is rolled back. Nothing was written either way.
        Assert.Equal(hook == "saving" ? [] : ["begin"], _log);
        Assert.Equal(1, Count());
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT \"Rank\" FROM \"CnItem\""), System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(Core(space).LastCommitWasCancelled);
        // Values, change bits and old values stay.
        Assert.Equal(2, loaded.Rank);
        Assert.True(loaded.SpoHasChanges);
        Assert.Equal(1, loaded.SpoOldValue(loaded.SpoSlotOf(nameof(CnItem.Rank))));
        Assert.Same(space, created.SpoOwner);
        Assert.Equal(default, space.CancellationToken);

        // The same ObjectSpace commits again, without a new Cancel.
        Script.Saving = null;
        Script.Server = null;
        await Commit(space, async);
        Assert.Equal(2, Count());
        Assert.False(loaded.SpoHasChanges);
        Assert.False(Core(space).LastCommitWasCancelled);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelBetweenTwoStatementsRollsBackTheFirst(bool async)
    {
        var model = Model();
        await using var space = Open(model);
        Item(space, "one");
        Item(space, "two");
        // The first statement cancels; the boundary in front of the second observes it.
        _onWrite = _ => space.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Commit(space, async));

        Assert.Equal(["begin", "insert CnItem"], _log);
        Assert.Equal(0, Count());
        Assert.True(Core(space).LastCommitWasCancelled);

        _onWrite = null;
        _log.Clear();
        await Commit(space, async);
        Assert.Equal(["begin", "insert CnItem", "insert CnItem", "commit"], _log);
        Assert.Equal(2, Count());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelAfterTheLastStatementAndBeforeCommitRollsBack(bool async)
    {
        var model = Model();
        await using var space = Open(model);
        var item = Item(space, "only");
        _onWrite = _ => space.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Commit(space, async));

        // The statement ran, the COMMIT never started.
        Assert.Equal(["begin", "insert CnItem"], _log);
        Assert.Equal(0, Count());
        Assert.Same(space, item.SpoOwner);
        Assert.DoesNotContain("saved only", Script.Trace);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnceTheCommitHasStartedACancelNoLongerStopsItAndTheHooksBehindItRun(bool async)
    {
        var model = Model();
        _ = Script;
        await using var space = Open(model);
        Item(space, "kept");
        _beforeCommit = space.Cancel; // COMMIT is starting: too late
        Script.Saved = space.Cancel; // and from a hook behind the commit

        await Commit(space, async);

        Assert.Equal(1, Count());
        Assert.Contains("saved kept", Script.Trace);
        // Neither Cancel leaks into the next call.
        _beforeCommit = null;
        Script.Saved = null;
        Assert.Single(space.Query<CnItem>().ToList());
    }

    // ---- Cancel() from another thread, the next call, the getter ----

    [ConformanceFact]
    public async Task CancelFromAnotherThreadDuringAnAsyncCommitCancelsItWithoutSpo1010()
    {
        var model = Model();
        _ = Script;
        await using var space = Open(model);
        Item(space, "blocked");
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenInHook = default(CancellationToken);
        Script.SavingAsync = async save =>
        {
            tokenInHook = save.CancellationToken;
            inside.SetResult();
            // Waits for the cancellation itself: no timing.
            await Task.Delay(Timeout.InfiniteTimeSpan, save.CancellationToken);
        };
        using var caller = new CancellationTokenSource();

        var commit = space.CommitChangesAsync(caller.Token);
        await inside.Task;
        var inFlight = space.CancellationToken; // read from this thread while the commit runs: no SPO1010
        await Task.Run(space.Cancel);

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit);
        Assert.Equal(tokenInHook, cancelled.CancellationToken);
        Assert.Equal(tokenInHook, inFlight);
        Assert.True(tokenInHook.CanBeCanceled);
        Assert.False(caller.IsCancellationRequested); // the caller's own token was not touched
        Assert.True(Core(space).LastCommitWasCancelled);
        Assert.Equal(0, Count());
        Assert.Equal(default, space.CancellationToken);
        Assert.Equal(0, Core(space).LiveCancellationSources);

        Script.SavingAsync = null;
        await space.CommitChangesAsync(caller.Token);
        Assert.Equal(1, Count());
    }

    [ConformanceFact]
    public async Task CancelWithNoCallInFlightCancelsTheNextDatabaseCallOnly()
    {
        var model = Model();
        await using var space = Open(model);
        var item = Item(space, "a");
        space.CommitChanges();

        Assert.Equal(default, space.CancellationToken); // idle
        space.Cancel();
        space.Cancel(); // one shot, however often it is asked
        // A call that touches no database does not use it up.
        Item(space, "b");
        Assert.Throws<OperationCanceledException>(() => space.GetObjectByKey<CnItem>(Guid.NewGuid()));
        Assert.Null(space.GetObjectByKey<CnItem>(Guid.NewGuid()));

        space.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync());
        Assert.Equal(1, Count());
        await space.CommitChangesAsync();
        Assert.Equal(2, Count());

        space.Cancel();
        Assert.Throws<OperationCanceledException>(() => space.Query<CnItem>().ToList());
        Assert.Equal(2, space.Query<CnItem>().Count());
        space.Cancel();
        Assert.Throws<OperationCanceledException>(() => space.FindObject<CnItem>(i => i.Rank == 0));
        Assert.Same(item, space.FindObject<CnItem>(i => i.Name == "a"));
    }

    [ConformanceFact]
    public async Task ACallThatNothingCanCancelHasNoSourceAndCancelStillReachesIt()
    {
        var model = Model();
        _ = Script;
        await using var space = Open(model);
        Item(space, "plain");
        var (sources, token) = (-1, new CancellationToken(true));
        Script.Saving = save =>
        {
            sources = Core(space).LiveCancellationSources;
            token = save.CancellationToken;
        };

        await space.CommitChangesAsync();

        Assert.Equal(0, sources);
        Assert.False(token.CanBeCanceled);
        Assert.Equal(1, Count());
    }

    // ---- timeout and the request-aborted token ----

    private sealed class DeadlineClock : TimeProvider
    {
        private long ticks;
        private DeadlineTimer? latestTimer;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new DeadlineTimer(callback, state, Interlocked.Read(ref ticks) + dueTime.Ticks);
            Volatile.Write(ref latestTimer, timer);
            return timer;
        }

        public void Advance(TimeSpan span)
        {
            var now = Interlocked.Add(ref ticks, span.Ticks);
            Volatile.Read(ref latestTimer)?.Fire(now);
        }

        private sealed class DeadlineTimer(TimerCallback callback, object? state, long due) : ITimer
        {
            private int finished;

            internal void Fire(long now)
            {
                if (now >= due && Interlocked.Exchange(ref finished, 1) == 0)
                    callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => Interlocked.Exchange(ref finished, 1);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [ConformanceFact]
    public async Task ACallThatOutlivesThePerCallTimeoutIsCancelledAndALongLivedSpaceStillRunsAShortCall()
    {
        var model = Model();
        _ = Script;
        var timeout = TimeSpan.FromSeconds(3);
        var clock = new DeadlineClock();
        await using var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Timeout = timeout });
        Core(space).CallTimeoutClock = clock;
        Item(space, "slow");
        var savingEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Script.SavingAsync = async save =>
        {
            savingEntered.TrySetResult(save.CancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, save.CancellationToken);
        };

        var saving = space.CommitChangesAsync();
        try
        {
            Assert.Same(savingEntered.Task, await Task.WhenAny(savingEntered.Task, saving).WaitAsync(TimeSpan.FromSeconds(30)));
            var token = await savingEntered.Task;
            clock.Advance(timeout - TimeSpan.FromTicks(1));
            Assert.False(token.IsCancellationRequested);
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.True(token.IsCancellationRequested);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            if (!saving.IsCompleted)
            {
                space.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving.WaitAsync(TimeSpan.FromSeconds(30)));
            }
        }

        Assert.True(Core(space).LastCommitWasCancelled);
        Assert.Equal(0, Count());
        Assert.Equal(0, Core(space).LiveCancellationSources);

        // The ObjectSpace has now lived longer than its timeout; the limit is per call.
        Script.SavingAsync = null;
        clock.Advance(timeout);
        await space.CommitChangesAsync();
        Assert.Equal(1, Count());
        Assert.Single(await space.Query<CnItem>().ToListAsync());
        space.CommitChanges();
        Assert.Equal(0, Core(space).LiveCancellationSources);
    }

    [ConformanceFact]
    public async Task TheRequestAbortedTokenCancelsAQueryAndACommitAndIsLinkedIntoTheHooksToken()
    {
        var model = Model();
        _ = Script;
        using var request = new CancellationTokenSource();
        await using var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { RequestAborted = request.Token });
        Item(space, "a");
        await space.CommitChangesAsync();
        Item(space, "b");
        var (hookToken, spaceToken) = (default(CancellationToken), default(CancellationToken));
        Script.Saving = save =>
        {
            hookToken = save.CancellationToken;
            spaceToken = save.Space.CancellationToken;
            request.Cancel(); // the request is aborted while the commit runs
            Assert.True(save.CancellationToken.IsCancellationRequested);
        };

        var cancelled = Assert.Throws<OperationCanceledException>(space.CommitChanges);

        Assert.Equal(hookToken, spaceToken); // the hook's token is the linked one
        Assert.Equal(hookToken, cancelled.CancellationToken);
        Assert.NotEqual(request.Token, hookToken);
        Assert.True(Core(space).LastCommitWasCancelled);
        Assert.Equal(1, Count());
        // The request stays aborted: every further call of this ObjectSpace is cancelled before its first statement.
        _log.Clear();
        Assert.Throws<OperationCanceledException>(() => space.Query<CnItem>().ToList());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.Query<CnItem>().ToListAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync());
        Assert.Empty(_log);
        Assert.Equal(0, Core(space).LiveCancellationSources);
    }

    [ConformanceFact]
    public async Task ACallersTokenCancelsOnlyItsOwnCall()
    {
        var model = Model();
        await using var space = Open(model);
        Item(space, "a");
        using var caller = new CancellationTokenSource();
        _onWrite = _ => caller.Cancel();

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(caller.Token));

        Assert.NotEqual(caller.Token, cancelled.CancellationToken); // the linked token of the call
        Assert.Equal(0, Count());
        _onWrite = null;
        await space.CommitChangesAsync(); // another call, another token
        Assert.Equal(1, Count());
    }

    // ---- failures are not cancellations ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOperationCanceledExceptionWithoutTheCallsTokenIsAFailure(bool withForeignToken)
    {
        var model = Model();
        _ = Script;
        using var foreign = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        await using var space = Open(model);
        Item(space, "a");
        await foreign.CancelAsync();
        Script.Saving = _ => throw (withForeignToken ? new OperationCanceledException(foreign.Token) : new OperationCanceledException());

        // With a call token of its own (the caller's) and without one: neither makes the hook's exception a cancellation.
        await Assert.ThrowsAsync<OperationCanceledException>(() => space.CommitChangesAsync(caller.Token));
        Assert.False(Core(space).LastCommitWasCancelled);
        Assert.Throws<OperationCanceledException>(space.CommitChanges);
        Assert.False(Core(space).LastCommitWasCancelled);

        Assert.Equal(0, Count());
        Script.Saving = null;
        space.CommitChanges();
        Assert.Equal(1, Count());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommitFailureIsTheUncertainCommitAndTheObjectSpaceIsDiscarded(bool async)
    {
        var model = Model();
        using var caller = new CancellationTokenSource();
        var space = Open(model);
        Item(space, "a");
        _beforeCommit = () => throw new InvalidOperationException("the connection dropped");

        var uncertain = async
            ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync(caller.Token))
            : Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Equal("SPO1014", uncertain.Code);
        Assert.False(Core(space).LastCommitWasCancelled);
        Assert.Equal("SPO1015", Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
        Assert.Equal(0, Core(space).LiveCancellationSources);
        await space.DisposeAsync();
        Assert.Equal(0, Core(space).LiveCancellationSources);
    }

    // ---- nothing is left behind ----

    [ConformanceFact]
    public async Task NoSourceTimerOrRegistrationIsLeftAfterTheCallsAndAfterDispose()
    {
        var model = Model();
        _ = Script;
        using var request = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { RequestAborted = request.Token, Timeout = TimeSpan.FromMinutes(5) });
        var during = -1;
        Script.Saving = _ => during = Core(space).LiveCancellationSources;

        Item(space, "a");
        await space.CommitChangesAsync(caller.Token);
        Assert.Equal(1, during); // one source while the call runs
        Assert.Equal(0, Core(space).LiveCancellationSources);
        _ = await space.Query<CnItem>().ToListAsync(caller.Token);
        _ = space.GetObjectByKey<CnItem>(Guid.NewGuid());
        _ = await space.FindObjectAsync<CnItem>(i => i.Rank == 1);
        Assert.Equal(0, Core(space).LiveCancellationSources);

        // A cancelled and a failed call clean up too.
        Item(space, "b");
        Script.Saving = save => save.Space.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(caller.Token));
        Script.Saving = _ => throw new InvalidOperationException("no");
        Assert.Throws<InvalidOperationException>(space.CommitChanges);
        Assert.Equal(0, Core(space).LiveCancellationSources);

        space.Cancel(); // pending for a call that never comes
        await space.DisposeAsync();
        Assert.Equal(0, Core(space).LiveCancellationSources);
        space.Cancel(); // after dispose: nothing happens
        Assert.Equal(default, space.CancellationToken);
        // The request token can still be cancelled: nothing of the ObjectSpace is registered on it any more.
        await request.CancelAsync();
    }

    // ---- options ----

    [ConformanceFact]
    public void TheOptionsAreValidatedAndCarryTheExecutionContext()
    {
        var model = Model();
        var context = SpoExecutionContext.Create(b => b.UserId = "u-1");

        using (var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = context }))
            Assert.Same(context, space.Context);
        using (var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions()))
            Assert.Same(SpoExecutionContext.Empty, space.Context);

        Assert.Throws<ArgumentNullException>(() => Db.OpenObjectSpace(model, (SpoObjectSpaceOptions)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Timeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Timeout = TimeSpan.FromSeconds(-1) }));
    }

    // ---- the browser rule ----

    [ConformanceFact]
    public async Task InABrowserHostEverySyncDatabaseCallIsRefusedAndNamesItsAsyncForm()
    {
        var model = Model();
        await using var space = Open(model);
        var item = Item(space, "a");
        await space.CommitChangesAsync();
        Core(space).IsBrowserHost = true;
        item.Rank = 5;
        _log.Clear();

        void Refused(Action call, string asyncForm)
        {
            var error = Assert.Throws<SpoObjectSpaceException>(call);
            Assert.Equal("SPO1091", error.Code);
            Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, error.Code);
            Assert.Contains(asyncForm, error.Message, StringComparison.Ordinal);
        }

        Refused(() => space.CommitChanges(), "CommitChangesAsync");
        Refused(() => space.GetObjectByKey<CnItem>(Guid.NewGuid()), "GetObjectByKeyAsync");
        Refused(() => space.FindObject<CnItem>(i => i.Rank == 5), "FindObjectAsync");
        // Also when the identity map would answer: a sync database member is refused as a whole, so the behavior does not depend on what is tracked.
        Refused(() => space.GetObject(item), "GetObjectAsync");
        Refused(() => space.GetObjectByKey<CnItem>(item.Id), "GetObjectByKeyAsync");
        Refused(() => space.Query<CnItem>().ToList(), "ToListAsync");
        Refused(() => space.Query<CnItem>().First(), "FirstAsync");
        Refused(() => space.Query<CnItem>().Count(i => i.Rank > 0), "CountAsync");
        Refused(() => space.Query<CnItem>().Sum(i => i.Rank), "SumAsync");
        Assert.Empty(_log); // nothing was written

        // The async forms run, and so does everything that touches no database.
        Assert.Same(item, await space.GetObjectAsync(item));
        Item(space, "b");
        Assert.Equal(1, await space.Query<CnItem>().CountAsync());
        Assert.Same(item, await space.GetObjectByKeyAsync<CnItem>(item.Id));
        Assert.Same(item, await space.FindObjectAsync<CnItem>(i => i.Name == "a"));
        await space.CommitChangesAsync();
        Assert.Equal(2, Count());
        Assert.Equal(5L, Convert.ToInt64(Db.Scalar("SELECT max(\"Rank\") FROM \"CnItem\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceTheory]
    [InlineData("en", "A synchronous database call cannot run in a browser. Use CommitChangesAsync and await it.")]
    [InlineData("de", "Ein synchroner Datenbankaufruf kann im Browser nicht ausgeführt werden. Verwenden Sie CommitChangesAsync mit await.")]
    [InlineData("es", "Una llamada sincrónica a la base de datos no puede ejecutarse en un navegador. Use CommitChangesAsync con await.")]
    [InlineData("hr", "Sinkroni poziv baze podataka ne može se izvršiti u pregledniku. Upotrijebite CommitChangesAsync uz await.")]
    public void TheBrowserMessageIsLocalized(string culture, string expected)
    {
        using var space = Open(Model());
        Core(space).IsBrowserHost = true;
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Equal(expected, Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
