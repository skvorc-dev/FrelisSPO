using System.Diagnostics;
using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// What a row lock does to another transaction (D-86, card P1.F7.3), on the providers that lock rows: PostgreSQL and SQL Server.
/// SQLite has no row locks (a block holds the database write lock), so its project does not register this class.
/// </summary>
/// <remarks>
/// Every lock is held by a second real connection or a second ObjectSpace; a test asserts the error or the wait, never a guess at
/// timing beyond "about the configured wait". A provider's test class says what its lock error looks like and how the lock wait of
/// a session is read.
/// </remarks>
public abstract class RowLockTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel? _model;

    /// <summary>Whether the exception is the provider's own "lock not available" error (a wait ran out, or no wait was allowed).</summary>
    protected abstract bool IsProviderLockError(Exception exception);

    /// <summary>
    /// A lock that could not be had: from a call of the ObjectSpace the typed <see cref="SpoLockTimeoutException"/> with the
    /// provider's error inside (card P1.F7.5); from a raw second connection the provider's own error.
    /// </summary>
    private bool IsLockError(Exception exception) =>
        exception is SpoLockTimeoutException { Code: "SPO1113", InnerException: { } inner } ? IsProviderLockError(inner) : IsProviderLockError(exception);

    /// <summary>A query that returns the lock wait in force on the connection that runs it, in milliseconds.</summary>
    protected abstract string LockWaitQuery { get; }

    /// <summary>A statement that sets the lock wait of the connection that runs it, for the whole session.</summary>
    protected abstract string SetSessionLockWait(int milliseconds);

    /// <summary>The lock wait in force on the ObjectSpace's own connection, in its open transaction when it has one.</summary>
    protected abstract long LockWaitOf(ISpoObjectSpace space);

    /// <summary>
    /// Whether a request for an exclusive lock waits while another transaction holds a shared one. PostgreSQL: yes. SQL Server: no,
    /// its update lock and a shared lock get along; the change itself then waits for the shared lock.
    /// </summary>
    protected virtual bool ExclusiveWaitsForShared => true;

    private SpoModel Model => _model ??= new SpoModelBuilder().AddModule<GetForUpdateModule>().Build(NewProvider());

    private ISpoObjectSpace Open() => Model.OpenObjectSpace(Db);

    private Guid Seed(string name)
    {
        using var space = Open();
        var created = space.CreateObject<Person>();
        (created.Name, created.Balance, created.Level, created.Joined) = (name, 1m, Tier.Basic, DateTimeOffset.UnixEpoch);
        space.CommitChanges();
        return created.Id;
    }

    private string Row(Guid id) => "\"Id\" = " + Db.GuidLiteral(id);

    private long Rows(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void ARowLockedByAnotherTransactionFailsTheCallAfterItsWaitAndAtOnceWithNoWait()
    {
        var id = Seed("ann");
        using var space = Open();
        using var other = Db.OpenApplicationConnection();
        other.Begin();
        other.Execute("UPDATE \"Person\" SET \"Name\" = 'held' WHERE " + Row(id)); // holds the row until its commit

        space.ExecuteInTransaction(_ =>
        {
            var blockWait = LockWaitOf(space);
            Assert.Equal(10_000, blockWait); // the model's default, set for the block

            var watch = Stopwatch.StartNew();
            var timedOut = Assert.ThrowsAny<Exception>(() => space.GetForUpdate<Person>(id, SpoLockMode.Exclusive, TimeSpan.FromSeconds(1)));
            watch.Stop();
            Assert.IsType<SpoLockTimeoutException>(timedOut);
            Assert.True(IsLockError(timedOut), timedOut.ToString());
            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));

            watch.Restart();
            var refused = Assert.ThrowsAny<Exception>(() => space.GetForUpdate<Person>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait));
            watch.Stop();
            Assert.IsType<SpoLockTimeoutException>(refused);
            Assert.True(IsLockError(refused), refused.ToString());
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(0.9));

            // A shared lock cannot be had either while the row is being changed.
            Assert.True(IsLockError(Assert.ThrowsAny<Exception>(() => space.GetForUpdate<Person>(id, SpoLockMode.Shared, SpoLockWait.NoWait))));

            // The call's own wait is gone again: the next statement waits what the block waits.
            Assert.Equal(blockWait, LockWaitOf(space));

            // The other transaction commits: the call gets the lock and the row as it is now.
            other.Commit();
            var fresh = space.GetForUpdate<Person>(id, SpoLockMode.Exclusive);
            Assert.Equal("held", fresh!.Name);
        });
    }

    [ConformanceFact]
    public void ALockTimeoutIsAuditedUnderTheSameKeyTextAsTheOtherEntriesOfTheRow()
    {
        var model = new SpoModelBuilder().AddModule<AuditSecurityModule>().UseAudit(SpoAuditLevel.Basic, a => a.NoSeals()).Build(NewProvider());
        Guid id;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var created = seed.CreateObject<AuditSecureRecord>();
            created.Label = "ann";
            seed.CommitChanges();
            id = created.Id;
        }
        using var other = Db.OpenApplicationConnection();
        other.Begin();
        other.Execute("UPDATE \"AuditSecureRecord\" SET \"Label\" = 'held' WHERE " + Row(id)); // holds the row until its commit

        using (var space = model.OpenObjectSpace(Db))
            Assert.Throws<SpoLockTimeoutException>(() => space.ExecuteInTransaction(_ => space.GetForUpdate<AuditSecureRecord>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait)));
        other.Commit();

        object? KeyOf(SpoAuditKind kind) => Db.Scalar($"SELECT MIN(\"entity_key\") FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)kind}");
        Assert.Equal(id.ToString("D"), KeyOf(SpoAuditKind.Create));
        Assert.Equal(id.ToString("D"), KeyOf(SpoAuditKind.LockTimeout));
    }

    [ConformanceFact]
    public void OnALiteHierarchyTheLockAlsoHoldsTheOwnTableRow()
    {
        // Card P1.F2b.10: a class without a version can change its own table's row alone, so the lock takes that row as well.
        var model = new SpoModelBuilder().AddModule<HierarchySaveModule>().Build(NewProvider());
        Guid id;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var review = seed.CreateObject<HsReview>();
            (review.Title, review.Score) = ("draft", 1);
            seed.CommitChanges();
            id = review.Id;
        }
        using var space = model.OpenObjectSpace(Db);
        using var other = Db.OpenApplicationConnection();
        other.Begin();
        other.Execute("UPDATE \"HsReview\" SET \"Score\" = 2 WHERE " + Row(id)); // holds only the own-table row

        space.ExecuteInTransaction(_ =>
            Assert.True(IsLockError(Assert.ThrowsAny<Exception>(() => space.GetForUpdate<HsReview>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait)))));

        other.Commit();
        space.ExecuteInTransaction(_ => Assert.Equal(2, space.GetForUpdate<HsReview>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait)!.Score));
    }

    [ConformanceFact]
    public async Task ALockThatCannotBeHadLeavesTheBlockUsableAndItCommits()
    {
        var id = Seed("ann");
        await using var space = Open();
        using var other = Db.OpenApplicationConnection();
        other.Begin();
        other.Execute("UPDATE \"Person\" SET \"Name\" = 'held' WHERE " + Row(id));

        await space.ExecuteInTransactionAsync(async _ =>
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => space.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait));
            Assert.True(IsLockError(refused), refused.ToString());

            // The transaction is not aborted: a read and a commit inside it succeed, and the block commits.
            Assert.Equal(1, space.Query<Person>().Count());
            var created = space.CreateObject<Person>();
            (created.Name, created.Joined) = ("written after the lock error", DateTimeOffset.UnixEpoch);
            await space.CommitChangesAsync();
        });

        other.Rollback();
        Assert.Equal(2, Rows("Person"));
    }

    [ConformanceFact]
    public async Task ASharedLockLetsAnotherSharedReaderInAndKeepsAWriterOut()
    {
        var id = Seed("ann");
        await using var holder = Open();
        await using var space = Open();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // A second ObjectSpace holds a shared lock inside its own block until it is told to end.
        var holding = Task.Run(() => holder.ExecuteInTransactionAsync(async _ =>
        {
            Assert.NotNull(await holder.GetForUpdateAsync<Person>(id, SpoLockMode.Shared));
            held.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }));
        await Task.WhenAny(held.Task, holding);
        Assert.True(held.Task.IsCompletedSuccessfully, holding.Exception?.ToString());

        try
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                // Another shared reader gets in at once.
                Assert.NotNull(await space.GetForUpdateAsync<Person>(id, SpoLockMode.Shared, SpoLockWait.NoWait));
            });
            // A writer does not: its change waits for the shared lock, and here gives up after half a second.
            using (var writer = Db.OpenApplicationConnection())
            {
                writer.Execute(SetSessionLockWait(500));
                writer.Begin();
                var blocked = Assert.ThrowsAny<Exception>(() => writer.Execute("UPDATE \"Person\" SET \"Name\" = 'changed' WHERE " + Row(id)));
                Assert.True(IsLockError(blocked), blocked.ToString());
                writer.Rollback();
            }
            if (ExclusiveWaitsForShared)
            {
                await space.ExecuteInTransactionAsync(async _ =>
                {
                    var refused = await Assert.ThrowsAnyAsync<Exception>(() => space.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait));
                    Assert.True(IsLockError(refused), refused.ToString());
                });
            }
        }
        finally
        {
            release.SetResult();
        }
        await holding;

        // The shared lock is gone with its block.
        await space.ExecuteInTransactionAsync(async _ => Assert.NotNull(await space.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait)));
    }

    [ConformanceFact]
    public async Task AnExclusiveLockKeepsAnotherExclusiveLockAndAWriterOut()
    {
        var id = Seed("ann");
        await using var holder = Open();
        await using var space = Open();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => holder.ExecuteInTransactionAsync(async _ =>
        {
            Assert.NotNull(await holder.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive));
            held.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }));
        await Task.WhenAny(held.Task, holding);
        Assert.True(held.Task.IsCompletedSuccessfully, holding.Exception?.ToString());

        try
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                var refused = await Assert.ThrowsAnyAsync<Exception>(() => space.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive, SpoLockWait.NoWait));
                Assert.True(IsLockError(refused), refused.ToString());
            });
            using var writer = Db.OpenApplicationConnection();
            writer.Execute(SetSessionLockWait(500));
            writer.Begin();
            var blocked = Assert.ThrowsAny<Exception>(() => writer.Execute("UPDATE \"Person\" SET \"Name\" = 'changed' WHERE " + Row(id)));
            Assert.True(IsLockError(blocked), blocked.ToString());
            writer.Rollback();
        }
        finally
        {
            release.SetResult();
        }
        await holding;
    }

    [ConformanceFact]
    public void AnExclusiveLockDoesNotBlockAnInsertThatRefersToTheLockedRow()
    {
        var id = Seed("ann");
        // A table the model does not know, with a foreign key to the locked row.
        Db.Execute(Db.Ddl("CREATE TABLE \"LockChild\" (\"Id\" INT32 NOT NULL PRIMARY KEY, \"Parent\" BLOB NOT NULL REFERENCES \"Person\" (\"Id\"))"));
        using var space = Open();
        using var other = Db.OpenApplicationConnection();
        other.Execute(SetSessionLockWait(3000)); // a wrong lock would fail this test in three seconds instead of hanging it

        space.ExecuteInTransaction(_ =>
        {
            Assert.NotNull(space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            // The foreign-key check of the insert reads the locked row; an Id never changes (D-110), so the lock lets it.
            other.Begin();
            other.Execute("INSERT INTO \"LockChild\" (\"Id\", \"Parent\") VALUES (1, " + Db.GuidLiteral(id) + ")");
            other.Commit();
        });

        Assert.Equal(1, Rows("LockChild"));
    }

    [ConformanceFact]
    public void TheBlocksLockWaitIsInForceInsideItAndTheSessionsOwnValueBehindIt()
    {
        var id = Seed("ann");
        using var space = Open();
        var before = LockWaitOf(space);
        var options = new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(3) };

        space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(3000, LockWaitOf(space));
            // A call with its own wait changes it for that call only, also when the call finds its row at once.
            Assert.NotNull(space.GetForUpdate<Person>(id, SpoLockMode.Exclusive, TimeSpan.FromSeconds(7)));
            Assert.Equal(3000, LockWaitOf(space));
            Assert.NotNull(space.GetForUpdate<Person>(id, SpoLockMode.Shared, SpoLockWait.NoWait));
            Assert.Equal(3000, LockWaitOf(space));
        }, options);
        Assert.Equal(before, LockWaitOf(space)); // after a commit

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(3000, LockWaitOf(space));
            throw new InvalidOperationException("stop");
        }, options));
        Assert.Equal(before, LockWaitOf(space)); // after a rollback

        // A plain commit sets no lock wait: its transaction waits as the session does.
        var created = space.CreateObject<Person>();
        (created.Name, created.Joined) = ("plain", DateTimeOffset.UnixEpoch);
        space.CommitChanges();
        Assert.Equal(before, LockWaitOf(space));
    }

    [ConformanceFact]
    public void OnTheApplicationsTransactionTheLockWaitIsTheApplicationsAgainBehindTheBlock()
    {
        var id = Seed("ann");
        CheckSchemaOnApplicationConnection(Model);
        using var app = Db.OpenApplicationConnection();
        app.Execute(SetSessionLockWait(4321)); // the application's own setting
        long Wait() => Convert.ToInt64(app.Scalar(LockWaitQuery), CultureInfo.InvariantCulture);
        app.Begin();
        using var space = app.OpenObjectSpace(Model, inTransaction: true);

        space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(10_000, Wait());
            Assert.NotNull(space.GetForUpdate<Person>(id, SpoLockMode.Exclusive, TimeSpan.FromSeconds(2)));
            Assert.Equal(10_000, Wait());
        });
        Assert.Equal(4321, Wait()); // the block ended, the application's transaction did not

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(10_000, Wait());
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(4321, Wait());

        app.Commit();
        Assert.Equal(4321, Wait());
    }

    [ConformanceFact]
    public void AServerHookOfAPlainCommitWaitsTheModelsLockWaitAndLeavesTheSessionAsItWas()
    {
        var script = DhScript.Now;
        var model = new SpoModelBuilder().AddModule<GetForUpdateModule>().UseLockWait(TimeSpan.FromSeconds(1)).Build(NewProvider());
        Guid itemId;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var item = seed.CreateObject<DhItem>();
            item.Label = "counter";
            seed.CommitChanges();
            itemId = item.Id;
        }
        using var other = Db.OpenApplicationConnection();
        other.Begin();
        other.Execute("UPDATE \"DhItem\" SET \"Label\" = 'held' WHERE " + Row(itemId));
        using var space = model.OpenObjectSpace(Db);
        var before = LockWaitOf(space);
        space.CreateObject<DhDoc>().Number = "D-1";
        script.Server = (_, save) => save.Space.GetForUpdate<DhItem>(itemId, SpoLockMode.Exclusive);

        // No block: the locked read bounds its own wait with the model's lock wait, and the commit fails with the lock error.
        var watch = Stopwatch.StartNew();
        var failed = Assert.ThrowsAny<Exception>(space.CommitChanges);
        watch.Stop();
        Assert.True(IsLockError(failed), failed.ToString());
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));
        Assert.Equal(before, LockWaitOf(space));

        // The lock goes away: the same commit succeeds.
        other.Rollback();
        space.CommitChanges();
        Assert.Equal(1, Rows("DhDoc"));
    }

    // ---- [SpoHook(SpoHookSide.Server, Lock = …)] (card P1.F7.4)

    [ConformanceFact]
    public void WhileAServerHookWithALockRunsAnotherConnectionsUpdateOfThatRowWaits()
    {
        var script = HlScript.Now;
        var model = new SpoModelBuilder().AddModule<HookLockModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var account = space.CreateObject<HlAccount>();
        (account.Name, account.Balance) = ("a", 100);
        space.CommitChanges();
        Exception? blocked = null;
        var ran = 0;
        script.Server = (_, _) =>
        {
            ran++;
            // The commit holds the row's lock by now: another connection's change of it gives up after half a second.
            using var other = Db.OpenApplicationConnection();
            other.Execute(SetSessionLockWait(500));
            other.Begin();
            blocked = Record.Exception(() => other.Execute("UPDATE \"HlAccount\" SET \"Balance\" = 0 WHERE " + Row(account.Id)));
            other.Rollback();
        };
        account.Balance = 50;

        space.CommitChanges();

        Assert.Equal(1, ran);
        Assert.NotNull(blocked);
        Assert.True(IsLockError(blocked), blocked.ToString());
        Assert.Equal(50, Convert.ToInt32(Db.Scalar("SELECT \"Balance\" FROM \"HlAccount\""), CultureInfo.InvariantCulture));
    }

    // ---- the typed lock errors and the retry on a real database (card P1.F7.5)

    // Two blocks lock two rows in opposite order: the database ends one of them to break the deadlock.
    private async Task<(Exception? Error, List<int> Attempts)[]> RunOppositeLockOrders(SpoTransactionOptions options)
    {
        var (first, second) = (Seed("first"), Seed("second"));
        await using var left = Open();
        await using var right = Open();
        var leftHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rightHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<(Exception? Error, List<int> Attempts)> Run(ISpoObjectSpace space, Guid mine, Guid theirs, TaskCompletionSource holding, TaskCompletionSource other) => Task.Run<(Exception? Error, List<int> Attempts)>(async () =>
        {
            var attempts = new List<int>();
            var error = await Record.ExceptionAsync(() => space.ExecuteInTransactionAsync(async scope =>
            {
                attempts.Add(scope.Attempt);
                await space.GetForUpdateAsync<Person>(mine, SpoLockMode.Exclusive);
                if (scope.Attempt == 1)
                {
                    // Only the first run waits for the other block to hold its row: that is what makes the deadlock.
                    holding.TrySetResult();
                    await other.Task.WaitAsync(TimeSpan.FromSeconds(60));
                }
                await space.GetForUpdateAsync<Person>(theirs, SpoLockMode.Exclusive);
            }, options));
            return (error, attempts);
        });

        return await Task.WhenAll(Run(left, first, second, leftHolds, rightHolds), Run(right, second, first, rightHolds, leftHolds));
    }

    [ConformanceFact]
    public async Task ADeadlockEndsOneOfTheTwoBlocksWithTheTypedErrorAndTheOtherCommits()
    {
        // A lock wait far longer than the database needs to find the deadlock, so the deadlock and not the wait ends the block.
        var results = await RunOppositeLockOrders(new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(45) });

        var victim = Assert.Single(results, result => result.Error is not null);
        var deadlock = Assert.IsType<SpoDeadlockException>(victim.Error);
        Assert.Equal("SPO1114", deadlock.Code);
        Assert.NotNull(deadlock.InnerException);
        Assert.All(results, result => Assert.Equal([1], result.Attempts)); // no retry was asked for
    }

    [ConformanceFact]
    public async Task WithRetriesTheBlockThatLostTheDeadlockRunsAgainAndBothCommit()
    {
        var results = await RunOppositeLockOrders(new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(45), Retries = 2 });

        Assert.All(results, result => Assert.Null(result.Error));
        // One block ran once; the other lost the deadlock on its first run and succeeded on a later one.
        Assert.Single(results, result => result.Attempts.SequenceEqual([1]));
        var retried = Assert.Single(results, result => result.Attempts.Count > 1);
        Assert.Equal(Enumerable.Range(1, retried.Attempts.Count), retried.Attempts);
    }

    [ConformanceFact]
    public async Task AChangeThatMeetsANewerRowUnderASnapshotIsTheTypedSerializationError()
    {
        var id = Seed("ann");
        await using var space = Open();
        await using var other = Open();

        var error = await Record.ExceptionAsync(() => space.ExecuteInTransactionAsync(async _ =>
        {
            // The first read fixes the block's snapshot.
            var mine = (await space.GetObjectByKeyAsync<Person>(id))!;
            // Another transaction changes the row and commits.
            var theirs = (await other.GetObjectByKeyAsync<Person>(id))!;
            theirs.Name = "theirs";
            await other.CommitChangesAsync();

            mine.Name = "mine";
            await space.CommitChangesAsync(); // the UPDATE meets a row that is newer than the snapshot
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead }));

        var serialization = Assert.IsType<SpoSerializationException>(error);
        Assert.Equal("SPO1115", serialization.Code);
        Assert.NotNull(serialization.InnerException);
        await using var check = Open();
        Assert.Equal("theirs", (await check.GetObjectByKeyAsync<Person>(id))!.Name);
    }
}
