using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Transaction blocks (D-86, card P1.F7.1a): <c>ExecuteInTransaction</c> commits everything or nothing, a commit inside it writes
/// behind a savepoint, and a block inside a block is a savepoint.
/// </summary>
/// <remarks>"Committed" is always asked of a second connection (<see cref="ProviderDatabase.Scalar"/>), never of the ObjectSpace under test.</remarks>
public abstract class TransactionBlockTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private sealed class Stop : Exception;

    private ISpoObjectSpace Open(Action? beforeCommit = null, Action? afterCommit = null, Action<string>? onSavepoint = null) =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time)
            .Build(new CommitFaultProvider(NewProvider(), beforeCommit, afterCommit, onSavepoint: onSavepoint)).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name, Guid? id = null)
    {
        var created = space.CreateObject<Person>(id ?? Guid.Empty);
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    // What a second connection sees: committed rows only.
    private long Committed() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), System.Globalization.CultureInfo.InvariantCulture);

    private List<string> CommittedNames()
    {
        using var check = Open();
        return [.. check.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal)];
    }

    [ConformanceFact]
    public void TwoCommitsInABlockReachOtherConnectionsWhenTheBlockEnds()
    {
        using var space = Open();
        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "first");
            space.CommitChanges();
            Assert.Equal(0, Committed());
            Assert.Equal(1, space.Query<Person>().Count()); // the block reads its own writes

            NewPerson(space, "second");
            space.CommitChanges();
            Assert.Equal(0, Committed());
        });

        Assert.Equal(2, Committed());
        Assert.Equal(["first", "second"], CommittedNames());
    }

    [ConformanceFact]
    public async Task TheAsyncFormCommitsWhenTheBlockEnds()
    {
        await using var space = Open();
        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "first");
            await space.CommitChangesAsync();
            Assert.Equal(0, Committed());
            NewPerson(space, "second");
            await space.CommitChangesAsync();
            Assert.Equal(1, await space.Query<Person>().CountAsync(p => p.Name == "second"));
        });

        Assert.Equal(2, Committed());
    }

    [ConformanceFact]
    public void ABlockThatThrowsCommitsNothingAndPassesTheExceptionOnUnchanged()
    {
        using var space = Open();
        var thrown = new Stop();

        var caught = Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "first");
            space.CommitChanges();
            NewPerson(space, "second");
            space.CommitChanges();
            throw thrown;
        }));

        Assert.Same(thrown, caught);
        Assert.Equal(0, Committed());

        // The transaction is closed and the two objects are pending again: the next plain commit runs in its own transaction,
        // saves them with the new one, and is visible at once.
        NewPerson(space, "later");
        space.CommitChanges();
        Assert.Equal(["first", "later", "second"], CommittedNames());
    }

    [ConformanceFact]
    public async Task AnAsyncBlockThatThrowsCommitsNothing()
    {
        await using var space = Open();
        var thrown = new Stop();

        var caught = await Assert.ThrowsAsync<Stop>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "first");
            await space.CommitChangesAsync();
            throw thrown;
        }));

        Assert.Same(thrown, caught);
        Assert.Equal(0, Committed());
    }

    [ConformanceFact]
    public void ANestedBlockThatThrowsLosesItsWritesAndTheOuterBlockCommits()
    {
        var savepoints = new List<string>();
        using var space = Open(onSavepoint: savepoints.Add);

        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "outer-1");
            space.CommitChanges();

            Person? inner = null;
            Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
            {
                inner = NewPerson(space, "inner");
                space.CommitChanges();
                Assert.Equal(2, space.Query<Person>().Count());
                throw new Stop();
            }));
            Assert.Equal(1, space.Query<Person>().Count()); // the inner block's row is gone, the outer block's row is still there
            space.Delete(inner!); // new again, so it just leaves; left alone, the next commit would insert it

            NewPerson(space, "outer-2");
            space.CommitChanges();
        });

        Assert.Equal(["outer-1", "outer-2"], CommittedNames());
        // spo_<depth>_<n>: the depth is the number of open savepoints, n counts every savepoint of the transaction.
        Assert.Equal(
            [
                "create spo_1_1", "release spo_1_1", // the first commit
                "create spo_1_2", // the inner block
                "create spo_2_3", "release spo_2_3", // its commit
                "rollback spo_1_2", // its exception
                "create spo_1_4", "release spo_1_4", // the last commit
            ],
            savepoints);
    }

    [ConformanceFact]
    public async Task ANestedBlockThatEndsNormallyKeepsItsWrites()
    {
        var savepoints = new List<string>();
        await using var space = Open(onSavepoint: savepoints.Add);

        await space.ExecuteInTransactionAsync(async _ =>
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                NewPerson(space, "inner");
                await space.CommitChangesAsync();
            });
            Assert.Equal(0, Committed());
        });

        Assert.Equal(["inner"], CommittedNames());
        Assert.Equal(["create spo_1_1", "create spo_2_2", "release spo_2_2", "release spo_1_1"], savepoints);
    }

    [ConformanceFact]
    public async Task TheFormsWithAResultReturnTheBlocksValueAndTheScopeCountsTheAttempt()
    {
        await using var space = Open();

        var sync = space.ExecuteInTransaction(scope =>
        {
            NewPerson(space, "sync");
            space.CommitChanges();
            return scope.Attempt + 40;
        });
        var async = await space.ExecuteInTransactionAsync(async scope =>
        {
            NewPerson(space, "async");
            await space.CommitChangesAsync();
            return "attempt " + scope.Attempt;
        });
        var nested = space.ExecuteInTransaction(_ => space.ExecuteInTransaction(_ => 7));

        Assert.Equal(41, sync);
        Assert.Equal("attempt 1", async);
        Assert.Equal(7, nested);
        Assert.Equal(2, Committed());
    }

    [ConformanceFact]
    public void AFailedCommitInsideABlockUndoesOnlyItselfAndTheBlockGoesOn()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            seed.CommitChanges();
        }

        // The provider itself, without the fault wrapper, so the database's error arrives as the typed violation.
        using var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time).Build(NewProvider()));
        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "before");
            space.CommitChanges();

            var duplicate = NewPerson(space, "duplicate", clash);
            Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
            space.Delete(duplicate);

            // The transaction is still usable: a read and a further commit succeed (PostgreSQL would refuse both without the savepoint).
            Assert.Equal(2, space.Query<Person>().Count());
            NewPerson(space, "after");
            space.CommitChanges();
        });

        Assert.Equal(["after", "before", "existing"], CommittedNames());
    }

    [ConformanceFact]
    public void ACommitOfTheBlockThatFailsIsUncertainAndDiscardsTheObjectSpace()
    {
        var space = Open(beforeCommit: () => throw new IOException("disk gone"));
        Person? first = null, second = null;

        var ex = Assert.Throws<SpoCommitUncertainException>(() => space.ExecuteInTransaction(_ =>
        {
            first = NewPerson(space, "first");
            space.CommitChanges();
            second = NewPerson(space, "second");
            space.CommitChanges();
        }));

        Assert.Equal("SPO1014", ex.Code);
        Assert.IsType<IOException>(ex.InnerException);
        Assert.Equal(
            [
                new SpoChangeSummary(typeof(Person).FullName!, first!.Id, SpoChangeOperation.Added),
                new SpoChangeSummary(typeof(Person).FullName!, second!.Id, SpoChangeOperation.Added),
            ],
            ex.Changes);
        Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
        Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => { })).Code);
        space.Dispose();
        Assert.Equal(0, Committed());
    }

    [ConformanceFact]
    public async Task ALostAcknowledgementOfTheBlocksCommitIsUncertainThoughTheRowsAreStored()
    {
        var space = Open(afterCommit: () => throw new IOException("ack lost"));

        var ex = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "stored");
            await space.CommitChangesAsync();
        }));

        Assert.Single(ex.Changes);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
        await space.DisposeAsync();
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public void TheWritesOfANestedBlockThatFailedAreNotInTheChangeSummary()
    {
        var space = Open(beforeCommit: () => throw new IOException("disk gone"));
        Person? kept = null;

        var ex = Assert.Throws<SpoCommitUncertainException>(() => space.ExecuteInTransaction(_ =>
        {
            Person? lost = null;
            Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
            {
                lost = NewPerson(space, "lost");
                space.CommitChanges();
                throw new Stop();
            }));
            space.Delete(lost!); // new again after the inner block failed; deleted, it is not part of the outer block's work
            kept = NewPerson(space, "kept");
            space.CommitChanges();
        }));

        Assert.Equal([new SpoChangeSummary(typeof(Person).FullName!, kept!.Id, SpoChangeOperation.Added)], ex.Changes);
        space.Dispose();
    }

    [ConformanceFact]
    public void ABlockWhoseRollbackToASavepointFailedDoesNotCommit()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            seed.CommitChanges();
        }

        using var space = Open(onSavepoint: action =>
        {
            if (action.StartsWith("rollback", StringComparison.Ordinal))
                throw new IOException("connection lost");
        });

        // The block catches the failed commit and ends normally, but what the database holds for the transaction is unknown:
        // the block does not commit, and it ends with the error that started it.
        Exception? inside = null;
        var ex = Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "before");
            space.CommitChanges();
            NewPerson(space, "duplicate", clash);
            inside = Assert.ThrowsAny<Exception>(space.CommitChanges); // the provider's own error: the fault wrapper hides the dialect that maps it
        }));

        Assert.Same(inside, ex);
        Assert.IsNotType<IOException>(ex);
        Assert.Equal(["existing"], CommittedNames());
    }

    [ConformanceFact]
    public async Task ACancelledTokenStopsTheBlockBeforeItStartsAndBeforeItCommits()
    {
        await using var space = Open();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var ran = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, cancellationToken: cancelled.Token));
        Assert.False(ran);

        using var during = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "written");
            await space.CommitChangesAsync();
            await during.CancelAsync();
        }, cancellationToken: during.Token));
        Assert.Equal(0, Committed());
        Assert.True(space.IsModified); // what the cancelled block wrote is pending again
        space.Rollback();

        // The ObjectSpace is still usable.
        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "later");
            await space.CommitChangesAsync();
        });
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public void AnEmptyBlockAndABlockWithoutACommitWriteNothing()
    {
        using var space = Open();
        space.ExecuteInTransaction(_ => { });
        space.ExecuteInTransaction(_ => { NewPerson(space, "pending"); });
        Assert.Equal(0, Committed());

        // The object is still pending: the block does not commit changes by itself.
        space.CommitChanges();
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public async Task TheSyncFormsAreRefusedInABrowserHostAndTheAsyncFormsRun()
    {
        await using var space = Open();
        ((SpoObjectSpace)space).IsBrowserHost = true;
        var ran = false;

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => ran = true));
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, error.Code);
        Assert.Contains("ExecuteInTransactionAsync", error.Message, StringComparison.Ordinal);
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => { })).Code);
        Assert.False(ran);

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "async");
            await space.CommitChangesAsync();
        });
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public void ANullBlockIsRefused()
    {
        using var space = Open();
        Assert.Throws<ArgumentNullException>(() => space.ExecuteInTransaction((Action<ISpoTransactionScope>)null!));
        Assert.Throws<ArgumentNullException>(() => space.ExecuteInTransaction((Func<ISpoTransactionScope, int>)null!));
        Assert.Throws<ArgumentNullException>(() => { _ = space.ExecuteInTransactionAsync((Func<ISpoTransactionScope, Task>)null!); });
        Assert.Throws<ArgumentNullException>(() => { _ = space.ExecuteInTransactionAsync((Func<ISpoTransactionScope, Task<int>>)null!); });
    }
}
