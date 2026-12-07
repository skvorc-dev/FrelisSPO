using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The outcome of a transaction block (D-86, D-124, card P1.F7.2b): the hooks and events behind a commit run once, when the block
/// has committed; a block that did not commit runs none of them and reports one <c>CommitFailed</c> or <c>CommitCancelled</c>.
/// </summary>
/// <remarks>"saved X" and "deleted X" in the trace are <c>OnSaved</c> and <c>OnDeleted</c> of the object named X.</remarks>
public abstract class BlockOutcomeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // A whole-second clock: the provider wrapper below hides the provider's own timestamp resolution from the model.
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 15, 14, 0, 0, TimeSpan.Zero));
    private SpoModel? _model;

    private sealed class Stop : Exception;

    private static ShHooks Script => ShScript.Now;

    private static List<string> Trace => Script.Trace;

    private SpoModel Model(Action? beforeCommit = null)
    {
        _ = Script; // created here, in the test's own flow: a commit runs as an async method even when it is called sync
        return _model ??= new SpoModelBuilder().AddModule<ShModule>().UseTimeProvider(_time).Build(new CommitFaultProvider(NewProvider(), beforeCommit: beforeCommit));
    }

    private ISpoObjectSpace Open() => Model().OpenObjectSpace(Db);

    private static ShDoc NewDoc(ISpoObjectSpace space, string number)
    {
        var doc = space.CreateObject<ShDoc>();
        (doc.Number, doc.Total) = (number, 10);
        return doc;
    }

    private Guid Seed(string number)
    {
        using var space = Open();
        var id = NewDoc(space, number).Id;
        space.CommitChanges();
        Trace.Clear();
        return id;
    }

    // What a second connection sees: committed rows only.
    private long Committed(string table = "ShDoc") => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private sealed class Events
    {
        public List<SpoCommittedEventArgs> Committed { get; } = [];
        public List<SpoCommitFailedEventArgs> Failed { get; } = [];
        public List<SpoCommitCancelledEventArgs> Cancelled { get; } = [];
        public List<string> Objects { get; } = [];
        public int Committing { get; set; }
        public int ModifiedChanged { get; set; }
    }

    private static Events Listen(ISpoObjectSpace space)
    {
        var events = new Events();
        space.Committing += (_, _) => events.Committing++;
        space.Committed += (_, e) => events.Committed.Add(e);
        space.CommitFailed += (_, e) => events.Failed.Add(e);
        space.CommitCancelled += (_, e) => events.Cancelled.Add(e);
        space.ObjectSaved += (_, e) => events.Objects.Add("saved " + Name(e.Object));
        space.ObjectDeleted += (_, e) => events.Objects.Add("deleted " + Name(e.Object));
        space.ModifiedChanged += (_, _) => events.ModifiedChanged++;
        return events;
    }

    private static string Name(SPOLiteObject entity) => entity is ShDoc doc ? doc.Number : ((ShItem)entity).Label;

    [ConformanceFact]
    public void TheHooksBehindACommitRunOnceWhenTheBlockHasCommitted()
    {
        var doomedId = Seed("doomed");
        using var space = Open();
        var doomed = space.GetObjectByKey<ShDoc>(doomedId)!;
        var events = Listen(space);
        var seenByHook = new List<long>();
        Script.Saved = _ => seenByHook.Add(Committed());
        ShDoc? doc = null;
        ShItem? item = null;

        space.ExecuteInTransaction(_ =>
        {
            doc = NewDoc(space, "D-1");
            item = space.CreateObject<ShItem>();
            item.Label = "i-1";
            space.CommitChanges();

            doc.Total = 20; // the same object is written a second time
            space.Delete(doomed);
            space.CommitChanges();

            // Inside the block: every commit announced itself, nothing behind a commit ran.
            Assert.Equal(2, events.Committing);
            Assert.Empty(Trace);
            Assert.Empty(events.Committed);
            Assert.Empty(events.Objects);
        });

        // Once per object, in the order of the first write; the deleted object last, as it was written last.
        Assert.Equal(["saved D-1", "saved i-1", "deleted doomed"], Trace);
        Assert.Equal(["saved D-1", "saved i-1", "deleted doomed"], events.Objects);
        // OnSaved ran behind the block's COMMIT: a second connection saw the rows (the new one and the soft-deleted one).
        Assert.Equal([2L, 2L], seenByHook);
        var committed = Assert.Single(events.Committed);
        Assert.Equal([doc!, item!], committed.Inserted);
        Assert.Empty(committed.Updated);
        Assert.Equal([doomed], committed.Deleted);
        Assert.Empty(events.Failed);
        Assert.Empty(events.Cancelled);
        Assert.False(space.IsModified);
        Assert.Equal(2, events.ModifiedChanged); // modified by the first change, unmodified by the block's commit
    }

    [ConformanceFact]
    public async Task AnUpdatedAndARestoredObjectAreReportedAsUpdatedOnce()
    {
        var (changedId, deletedId) = (Seed("changed"), Seed("deleted"));
        using (var remove = Open())
        {
            remove.Delete(remove.GetObjectByKey<ShDoc>(deletedId)!);
            remove.CommitChanges();
            Trace.Clear();
        }
        await using var space = Open();
        var changed = space.GetObjectByKey<ShDoc>(changedId)!;
        var restored = space.Query<ShDoc>().OnlyDeleted().Single();
        var events = Listen(space);

        await space.ExecuteInTransactionAsync(async _ =>
        {
            changed.Total = 1;
            space.Restore(restored);
            await space.CommitChangesAsync();
            changed.Total = 2;
            restored.Note = "back";
            await space.CommitChangesAsync();
        });

        Assert.Equal(2, Trace.Count);
        Assert.Contains("saved changed", Trace);
        Assert.Contains("saved deleted", Trace);
        var committed = Assert.Single(events.Committed);
        Assert.Empty(committed.Inserted);
        Assert.Equal(2, committed.Updated.Count);
        Assert.Empty(committed.Deleted);
    }

    [ConformanceFact]
    public void ABlockThatFailsRunsNoHookBehindACommitAndReportsOneFailure()
    {
        var existingId = Seed("existing");
        using var space = Open();
        var existing = space.GetObjectByKey<ShDoc>(existingId)!;
        var events = Listen(space);
        var thrown = new Stop();

        Assert.Same(thrown, Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            existing.Total = 20;
            NewDoc(space, "D-1");
            space.CommitChanges();
            existing.Total = 30;
            space.CommitChanges();
            throw thrown;
        })));

        Assert.Empty(Trace);
        Assert.Empty(events.Committed);
        Assert.Empty(events.Objects);
        var failed = Assert.Single(events.Failed);
        Assert.Same(thrown, failed.Exception);
        Assert.Empty(events.Cancelled);
        Assert.Equal(1, Committed());
        Assert.True(space.IsModified);

        // The same ObjectSpace commits everything with one plain commit; now the hooks run, once per object.
        space.CommitChanges();
        Assert.Equal(["saved D-1", "saved existing"], Trace);
        var committed = Assert.Single(events.Committed);
        Assert.Single(committed.Inserted);
        Assert.Equal([existing], committed.Updated);
        Assert.Equal(2, Committed());
        Assert.Single(events.Failed);
    }

    [ConformanceFact]
    public void AHookBehindTheBlocksCommitThatThrowsIsOneErrorAndTheCommitStands()
    {
        using var space = Open();
        var events = Listen(space);
        Script.Saved = entity =>
        {
            if (entity is ShDoc { Number: "D-1" })
                throw new InvalidOperationException("hook failed");
        };

        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges();
            NewDoc(space, "D-2");
            space.CommitChanges();
        }));

        Assert.Equal("SPO1087", error.Code);
        Assert.Equal("hook failed", Assert.Single(error.InnerExceptions).Message);
        // Every hook ran, the commit stands, and the block is not reported as failed.
        Assert.Equal(["saved D-1", "saved D-2"], Trace);
        Assert.Equal(2, Committed());
        Assert.Single(events.Committed);
        Assert.Empty(events.Failed);
        Assert.False(space.IsModified);

        // The ObjectSpace is usable in its committed state.
        Script.Saved = null;
        NewDoc(space, "D-3");
        space.CommitChanges();
        Assert.Equal(3, Committed());
    }

    [ConformanceFact]
    public async Task ACancelledBlockReportsCommitCancelledOnly()
    {
        await using var space = Open();
        var events = Listen(space);
        using var caller = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            NewDoc(space, "D-1");
            await space.CommitChangesAsync();
            await caller.CancelAsync();
        }, cancellationToken: caller.Token));

        Assert.Single(events.Cancelled);
        Assert.Empty(events.Failed);
        Assert.Empty(events.Committed);
        Assert.Empty(Trace);
        Assert.Equal(0, Committed());

        // Cancel() from inside, with a commit in the block that the cancellation reaches first: still one event.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            space.Cancel();
            await space.CommitChangesAsync();
        }));
        Assert.Equal(2, events.Cancelled.Count);
        Assert.Empty(events.Failed);
    }

    [ConformanceFact]
    public void AFailedCommitThatEndsTheBlockIsReportedOnce()
    {
        var id = Seed("existing");
        using var space = Open();
        var existing = space.GetObjectByKey<ShDoc>(id)!;
        Db.Execute("UPDATE \"ShDoc\" SET \"Version\" = 7"); // another connection saved the row meanwhile
        var events = Listen(space);

        var conflict = Assert.Throws<SpoConcurrencyException>(() => space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges();
            existing.Total = 20;
            space.CommitChanges(); // fails and ends the block
        }));

        var failed = Assert.Single(events.Failed); // the commit reported it; the block does not report it again
        Assert.Same(conflict, failed.Exception);
        Assert.Empty(events.Committed);
        Assert.Empty(Trace);
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public void AFailedCommitTheBlockSurvivesIsItsOwnFailureAndTheBlockStillCommitsOnce()
    {
        var id = Seed("existing");
        using var space = Open();
        var existing = space.GetObjectByKey<ShDoc>(id)!;
        Db.Execute("UPDATE \"ShDoc\" SET \"Version\" = 7");
        var events = Listen(space);

        space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges();
            existing.Total = 20;
            Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
            space.Rollback(); // gives the unsaveable change up; what the block wrote stays
            NewDoc(space, "D-2");
            space.CommitChanges();
        });

        Assert.Single(events.Failed);
        var committed = Assert.Single(events.Committed);
        Assert.Equal(2, committed.Inserted.Count);
        Assert.Equal(["saved D-1", "saved D-2"], Trace);
        Assert.Equal(3, Committed());
    }

    [ConformanceFact]
    public void ABlockWithAnUnknownOutcomeRunsNothingBehindACommit()
    {
        var space = Model(beforeCommit: () => throw new IOException("disk gone")).OpenObjectSpace(Db);
        var events = Listen(space);
        var readInHandler = false;
        space.CommitFailed += (_, _) => readInHandler = space.ModifiedObjects is not null; // the handler may still read the ObjectSpace

        var uncertain = Assert.Throws<SpoCommitUncertainException>(() => space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges();
        }));

        Assert.Empty(Trace);
        Assert.Empty(events.Committed);
        Assert.Empty(events.Objects);
        Assert.Same(uncertain, Assert.Single(events.Failed).Exception);
        Assert.True(readInHandler); // it was not discarded yet when the handler ran
        Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
        space.Dispose();
    }

    [ConformanceFact]
    public void AHookBehindTheBlocksCommitMayUseTheObjectSpaceAsBehindAPlainCommit()
    {
        using var space = Open();
        ShItem? made = null;
        SpoObjectSpaceException? refused = null;
        Script.Saved = entity =>
        {
            if (entity is not ShDoc)
                return;
            made = space.CreateObject<ShItem>(); // a tracked change for the next commit (D-124)
            made.Label = "from hook";
            Assert.Equal(1, space.Query<ShDoc>().Count());
            refused = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
        };

        space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges();
        });

        Assert.Equal("SPO1085", refused!.Code);
        Assert.True(space.IsNewObject(made!));
        Assert.Equal(0, Committed("ShItem"));
        Script.Saved = null;
        space.CommitChanges();
        Assert.Equal(1, Committed("ShItem"));
    }

    [ConformanceFact]
    public void AnObjectASavingHookCreatedInsideABlockIsStillNewAfterTheBlockRolledBack()
    {
        using var space = Open();
        ShItem? made = null;
        Script.Saving = (_, _) =>
        {
            if (made is not null)
                return;
            made = space.CreateObject<ShItem>();
            made.Label = "from hook";
        };

        Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            NewDoc(space, "D-1");
            space.CommitChanges(); // the hook's object joins this commit and is written too
            Assert.Equal(1, space.Query<ShItem>().Count());
            throw new Stop();
        }));

        // A failed commit undoes nothing a hook did (D-123): the object is tracked as new, and the next commit saves it.
        Assert.True(space.IsNewObject(made!));
        Assert.Equal(0, Committed("ShItem"));
        space.CommitChanges();
        Assert.Equal(1, Committed("ShItem"));
        Assert.Equal(1, Committed());
    }

    [ConformanceFact]
    public async Task ABlockInsideABlockReportsNothingByItself()
    {
        await using var space = Open();
        var events = Listen(space);

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewDoc(space, "outer");
            await space.CommitChangesAsync();

            ShDoc? lost = null;
            await Assert.ThrowsAsync<Stop>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                lost = NewDoc(space, "lost");
                await space.CommitChangesAsync();
                throw new Stop();
            }));
            space.Delete(lost!);
            // The inner block's failure is not the outcome of the transaction.
            Assert.Empty(events.Failed);
            Assert.Empty(Trace);

            await space.ExecuteInTransactionAsync(async _ =>
            {
                NewDoc(space, "inner");
                await space.CommitChangesAsync();
            });
            Assert.Empty(events.Committed); // nor is its normal end
            Assert.Empty(Trace);
        });

        Assert.Equal(["saved outer", "saved inner"], Trace);
        Assert.Equal(2, Assert.Single(events.Committed).Inserted.Count);
        Assert.Empty(events.Failed);
    }
}
