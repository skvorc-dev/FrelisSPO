using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The rules of a transaction block (D-86, card P1.F7.1b): the ObjectSpace belongs to the flow that runs the block, a cancellation
/// cancels the whole block, an isolation level can be asked for, and a block cannot start from a hook.
/// </summary>
public abstract class TransactionBlockRuleTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open(Action<SpoQuery>? onQuery = null) =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time)
            .Build(new CommitFaultProvider(NewProvider(), onQuery: onQuery)).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private long Committed() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), CultureInfo.InvariantCulture);

    private static string? Code(Exception? error) => (error as SpoObjectSpaceException)?.Code;

    // ---- the flow guard

    [ConformanceFact]
    public void ACallFromAnotherFlowWhileABlockRunsIsConcurrentUse()
    {
        using var space = Open();
        using var go = new ManualResetEventSlim();
        Exception? read = null, block = null;
        // The thread starts before the block does, so it has nothing of the block's flow.
        var other = new Thread(() =>
        {
            go.Wait(TimeSpan.FromSeconds(30));
            read = Record.Exception(() => space.GetObjectByKey<Person>(Guid.NewGuid()));
            block = Record.Exception(() => space.ExecuteInTransaction(_ => { }));
        });
        other.Start();

        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "mine");
            space.CommitChanges();
            go.Set();
            Assert.True(other.Join(TimeSpan.FromSeconds(30)));
            // The block's own calls go on.
            Assert.Equal(1, space.Query<Person>().Count());
        });

        Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Code(read));
        Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Code(block));
        Assert.Equal(1, Committed());

        // Once the block has ended, another thread may use the ObjectSpace again (one at a time, as always).
        Exception? later = new InvalidOperationException("not run");
        var after = new Thread(() => later = Record.Exception(() => space.GetObjectByKey<Person>(Guid.NewGuid())));
        after.Start();
        Assert.True(after.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(later);
    }

    [ConformanceFact]
    public async Task AnAsyncCallFromAnotherFlowWhileABlockRunsIsConcurrentUse()
    {
        await using var space = Open();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Started before the block: its continuation runs with the context captured here.
        var other = Task.Run(async () =>
        {
            await go.Task;
            return await Record.ExceptionAsync(() => space.GetObjectByKeyAsync<Person>(Guid.NewGuid()));
        });

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "mine");
            await space.CommitChangesAsync();
            go.SetResult();
            Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Code(await other));
        });

        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public async Task TheBlocksOwnCallsWorkAcrossAwaitsAndInWorkItStarts()
    {
        await using var space = Open();

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "first");
            await Task.Yield(); // the continuation may run on another thread; it is still the block's flow
            await space.CommitChangesAsync();
            await Task.Delay(1).ConfigureAwait(false);
            NewPerson(space, "second");
            await space.CommitChangesAsync();
            // Work the block starts inherits its flow; it must still take its turn.
            Assert.Equal(2, await Task.Run(() => space.Query<Person>().Count()));
        });

        Assert.Equal(2, Committed());
    }

    [ConformanceFact]
    public void ASecondCallWhileOneIsInFlightInsideABlockIsConcurrentUse()
    {
        // What Task.WhenAll(space.A(), space.B()) comes to: B starts while A is on the connection. Here B starts from inside A's query.
        ISpoObjectSpace? space = null;
        Exception? second = null;
        var probing = false;
        space = Open(onQuery: _ =>
        {
            if (probing)
                second ??= Record.Exception(() => space!.GetObjectByKey<Person>(Guid.NewGuid()));
        });

        using (space)
        {
            space.ExecuteInTransaction(_ =>
            {
                NewPerson(space, "mine");
                space.CommitChanges();
                probing = true;
                Assert.Single(space.Query<Person>().ToList());
                probing = false;
            });
        }

        Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Code(second));
        Assert.Equal(1, Committed());
    }

    // ---- cancellation

    [ConformanceFact]
    public void CancelCancelsTheWholeBlock()
    {
        using var space = Open();
        var pending = NewPerson(space, "pending");
        var reached = false;

        Assert.ThrowsAny<OperationCanceledException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            space.Cancel();
            // Every later call of the block is cancelled, not only the next one.
            Assert.ThrowsAny<OperationCanceledException>(() => space.Query<Person>().Count());
            space.Query<Person>().Count().ToString(CultureInfo.InvariantCulture); // throws again
            reached = true;
        }));

        Assert.False(reached);
        Assert.Equal(0, Committed());
        Assert.Equal(0, ((SpoObjectSpace)space).LiveCancellationSources);

        // The ObjectSpace is usable, and the cancellation did not stay behind for the next call.
        Assert.Equal(0, space.Query<Person>().Count());
        var later = NewPerson(space, "later");
        space.CommitChanges();
        Assert.Equal(1, Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"Person\" WHERE \"Name\" = 'later'"), CultureInfo.InvariantCulture));
        Assert.NotNull(pending);
        Assert.NotNull(later);
    }

    [ConformanceFact]
    public void ABlockThatSwallowsItsCancellationStillRollsBack()
    {
        using var space = Open();

        Assert.ThrowsAny<OperationCanceledException>(() => space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "written");
            space.CommitChanges();
            space.Cancel();
            try
            {
                space.Query<Person>().Count().ToString(CultureInfo.InvariantCulture);
            }
            catch (OperationCanceledException)
            {
            }
        }));

        Assert.Equal(0, Committed());
    }

    [ConformanceFact]
    public async Task TheCallersTokenCancelsTheBlockAndItsCalls()
    {
        await using var space = Open();
        using var caller = new CancellationTokenSource();

        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "written");
            await space.CommitChangesAsync(); // no token of its own: it runs with the block's
            await caller.CancelAsync();
            NewPerson(space, "never");
            await space.CommitChangesAsync();
        }, cancellationToken: caller.Token));

        Assert.True(cancelled.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, Committed());
        Assert.Equal(0, ((SpoObjectSpace)space).LiveCancellationSources);
        Assert.Equal(0, await space.Query<Person>().CountAsync());
    }

    [ConformanceFact]
    public async Task CancelFromAnotherThreadReachesABlockWithNoCallInFlight()
    {
        await using var space = Open();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "written");
            await space.CommitChangesAsync();
            await Task.Run(space.Cancel); // Cancel may come from any thread
        }));

        Assert.Equal(0, Committed());
    }

    [ConformanceFact]
    public async Task ANestedBlocksOwnTokenCancelsOnlyThatBlock()
    {
        await using var space = Open();
        using var inner = new CancellationTokenSource();

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "outer");
            await space.CommitChangesAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                NewPerson(space, "inner");
                await space.CommitChangesAsync();
                await inner.CancelAsync();
            }, cancellationToken: inner.Token));

            // The outer block is not cancelled: its calls run and it commits.
            Assert.Equal(1, await space.Query<Person>().CountAsync());
        });

        Assert.Equal(1, Committed());
        Assert.Equal(0, ((SpoObjectSpace)space).LiveCancellationSources);
    }

    // ---- isolation

    [ConformanceTheory]
    [InlineData(SpoIsolationLevel.ReadCommitted)]
    [InlineData(SpoIsolationLevel.RepeatableRead)]
    [InlineData(SpoIsolationLevel.Serializable)]
    public async Task ABlockRunsAtTheLevelItAsksFor(SpoIsolationLevel level)
    {
        await using var space = Open();
        var options = new SpoTransactionOptions { Isolation = level };
        SpoIsolationLevel? outer = null, nested = null, async = null;

        space.ExecuteInTransaction(scope =>
        {
            outer = scope.Isolation;
            NewPerson(space, "sync");
            space.CommitChanges();
            space.ExecuteInTransaction(inner => nested = inner.Isolation);
        }, options);
        await space.ExecuteInTransactionAsync(async scope =>
        {
            async = scope.Isolation;
            NewPerson(space, "async");
            await space.CommitChangesAsync();
        }, options);

        Assert.Equal(level, outer);
        Assert.Equal(level, nested);
        Assert.Equal(level, async);
        Assert.Equal(2, Committed());

        // The level was the block's: a plain commit behind it works as ever.
        NewPerson(space, "plain");
        await space.CommitChangesAsync();
        Assert.Equal(3, Committed());
    }

    [ConformanceFact]
    public void ABlockWithoutALevelReportsWhatTheProviderKnows()
    {
        using var space = Open();
        SpoIsolationLevel? seen = SpoIsolationLevel.RepeatableRead;

        space.ExecuteInTransaction(scope => seen = scope.Isolation);

        // SQLite has one writer at a time; SQL Server is asked for read committed; PostgreSQL runs at the server's default, which is not asked.
        SpoIsolationLevel? expected = NewProvider().Name switch
        {
            "SQLite" => SpoIsolationLevel.Serializable,
            "SQL Server" => SpoIsolationLevel.ReadCommitted,
            _ => null,
        };
        Assert.Equal(expected, seen);
    }

    [ConformanceFact]
    public void ALevelOnABlockInsideABlockIsRefusedAndTheOuterBlockGoesOn()
    {
        using var space = Open();
        var ran = false;

        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "outer");
            space.CommitChanges();

            var error = Assert.Throws<SpoObjectSpaceException>(() =>
                space.ExecuteInTransaction(_ => ran = true, new SpoTransactionOptions { Isolation = SpoIsolationLevel.Serializable }));
            Assert.Equal("SPO1111", error.Code);
            Assert.Equal(SpoObjectSpaceException.TransactionOptionRefused, error.Code);
            Assert.Contains("Isolation", error.Message, StringComparison.Ordinal);

            // A lock wait on an inner block is not refused: it only has no effect there.
            space.ExecuteInTransaction(_ => { }, new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(1) });
        });

        Assert.False(ran);
        Assert.Equal(1, Committed());
    }

    [ConformanceTheory]
    [InlineData("en", "cannot be set on this transaction block")]
    [InlineData("de", "kann für diesen Transaktionsblock nicht gesetzt werden")]
    [InlineData("es", "no se puede establecer en este bloque de transacción")]
    [InlineData("hr", "ne može se postaviti na ovom transakcijskom bloku")]
    public void TheRefusalOfAnOptionIsTranslated(string culture, string expected)
    {
        using var space = Open();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            SpoObjectSpaceException? error = null;
            space.ExecuteInTransaction(_ => error = Assert.Throws<SpoObjectSpaceException>(() =>
                space.ExecuteInTransaction(_ => { }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.ReadCommitted })));
            Assert.Contains(expected, error!.Message, StringComparison.Ordinal);
            Assert.Contains("'Isolation'", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- a block cannot start from a hook or an event handler (D-123)

    [ConformanceTheory]
    [InlineData("saving")]
    [InlineData("server")]
    [InlineData("committing")]
    public void ABlockFromAHookOfACommitIsRefused(string hook)
    {
        var script = DhScript.Now;
        var model = new SpoModelBuilder().AddModule<DhModule>().UseTimeProvider(_time).Build(new CommitFaultProvider(NewProvider()));
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "D-1";
        var ran = false;
        void Block(ISpoObjectSpace own) => own.ExecuteInTransaction(_ => ran = true);
        switch (hook)
        {
            case "saving": script.Saving = (_, save) => Block(save.Space); break;
            case "server": script.Server = (_, save) => Block(save.Space); break;
            default: space.Committing += (_, _) => Block(space); break;
        }

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1085", error.Code);
        Assert.Contains("ExecuteInTransaction", error.Message, StringComparison.Ordinal);
        Assert.False(ran);
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal(0, check.Query<DhDoc>().Count()); // the refusal ended the commit; nothing was written
    }

    [ConformanceFact]
    public async Task ABlockFromOnSavedIsRefusedAndTheCommitStands()
    {
        var script = ShScript.Now;
        var model = new SpoModelBuilder().AddModule<ShModule>().UseTimeProvider(_time).Build(new CommitFaultProvider(NewProvider()));
        await using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<ShDoc>();
        doc.Number = "D-1";
        Exception? refused = null;
        script.Saved = saved => refused = Record.Exception(() => space.ExecuteInTransactionAsync(scope => Task.CompletedTask).GetAwaiter().GetResult());

        await space.CommitChangesAsync();

        Assert.Equal(SpoObjectSpaceException.HookCallRefused, Code(refused));
        using var check = model.OpenObjectSpace(Db);
        Assert.Equal(1, check.Query<ShDoc>().Count());
    }

    [ConformanceFact]
    public void ABlockFromAHookOfACommitInsideABlockIsRefusedToo()
    {
        var script = DhScript.Now;
        var model = new SpoModelBuilder().AddModule<DhModule>().UseTimeProvider(_time).Build(new CommitFaultProvider(NewProvider()));
        using var space = model.OpenObjectSpace(Db);

        space.ExecuteInTransaction(_ =>
        {
            var doc = space.CreateObject<DhDoc>();
            doc.Number = "D-1";
            script.Saving = (_, save) => save.Space.ExecuteInTransaction(_ => { });
            Assert.Equal("SPO1085", Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
            script.Saving = null;
            space.CommitChanges(); // the block is still usable
        });

        using var check = model.OpenObjectSpace(Db);
        Assert.Equal(1, check.Query<DhDoc>().Count());
    }
}
