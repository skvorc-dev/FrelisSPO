#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count or time
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of <see cref="CeItem"/> do, per test, and the one trace hooks, events and the provider write into.</summary>
public sealed class CeHooks
{
    public List<string> Trace { get; } = [];

    public Action<CeItem, SpoSavingContext>? Saving { get; set; }

    public Action<CeItem>? Server { get; set; }
}

public static class CeScript
{
    private static readonly AsyncLocal<CeHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static CeHooks Now => Current.Value ??= new CeHooks();
}

[SpoEntity("cccbdeee-377d-4736-b859-dd2783c9d383")]
public partial class CeItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    protected override void OnSaving(SpoSavingContext save)
    {
        CeScript.Now.Trace.Add("OnSaving " + Name);
        CeScript.Now.Saving?.Invoke(this, save);
    }

    protected override void OnDeleting(SpoDeletingContext delete) => CeScript.Now.Trace.Add("OnDeleting " + Name);

    protected override void OnSavingServer(SpoSavingContext save)
    {
        CeScript.Now.Trace.Add("OnSavingServer " + Name);
        CeScript.Now.Server?.Invoke(this);
    }

    protected override void OnSaved() => CeScript.Now.Trace.Add("OnSaved " + Name);

    protected override void OnDeleted() => CeScript.Now.Trace.Add("OnDeleted " + Name);
}

// No hook at all: the events are for every object.
[SpoEntity("393e94ad-b82d-4923-806c-d8dfa3426989")]
public partial class CePlain : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class CommitEventModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CeItem.SpoMetadata, CePlain.SpoMetadata];
}

/// <summary>The commit events on the phases (card P1.F5.7, D-79, D-78, D-121, D-123, D-124, D-81).</summary>
public abstract class CommitEventTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private Action? _beforeCommit;

    private static CeHooks Script => CeScript.Now;

    private static List<string> Trace => CeScript.Now.Trace;

    // The provider writes "begin", every statement and "commit" into the same trace as the hooks and the events.
    private SpoModel Model()
    {
        var hooks = Script;
        return new SpoModelBuilder().AddModule<CommitEventModule>().Build(CommitFaultProvider.Wrap(NewProvider(),
            onBegin: () => hooks.Trace.Add("begin"),
            beforeCommit: () =>
            {
                hooks.Trace.Add("commit");
                _beforeCommit?.Invoke();
            },
            onWrite: statement => hooks.Trace.Add(statement.Split(':')[0])));
    }

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000005{n}");

    // "upd" (key 1) and "del" (key 2), stored.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        space.CreateObject<CeItem>(K(1)).Name = "upd";
        space.CreateObject<CeItem>(K(2)).Name = "del";
        space.CommitChanges();
        Trace.Clear();
    }

    // Every event writes one line into the trace.
    private static void Subscribe(ISpoObjectSpace space)
    {
        var trace = CeScript.Now.Trace;
        space.Committing += (_, e) => trace.Add($"Committing {e.Pending.Count}");
        space.ObjectSaving += (_, e) => trace.Add($"ObjectSaving {Name(e.Object)} new={e.IsNew}");
        space.ObjectDeleting += (_, e) => trace.Add($"ObjectDeleting {Name(e.Object)} soft={e.IsSoftDelete}");
        space.ObjectSaved += (_, e) => trace.Add("ObjectSaved " + Name(e.Object));
        space.ObjectDeleted += (_, e) => trace.Add("ObjectDeleted " + Name(e.Object));
        space.Committed += (_, e) => trace.Add($"Committed i={e.Inserted.Count} u={e.Updated.Count} d={e.Deleted.Count}");
        space.CommitFailed += (_, e) => trace.Add($"CommitFailed {e.Phase} {e.Exception.GetType().Name}");
        space.CommitCancelled += (_, e) => trace.Add($"CommitCancelled {e.Phase}");
    }

    private static string Name(SPOLiteObject obj) => obj is CeItem item ? item.Name : ((CePlain)obj).Label;

    private long Count(string table = "CeItem") => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    // ---- the order ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HooksAndEventsRunInThePhaseOrderForAnInsertAnUpdateAndADelete(bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        Subscribe(space);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var del = space.GetObjectByKey<CeItem>(K(2))!;
        upd.Rank = 5;
        space.Delete(del);
        space.CreateObject<CeItem>(K(3)).Name = "new";
        Trace.Clear();

        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.Equal(
        [
            // Phase 1: the pending set is fixed.
            "Committing 3",
            // Phase 2: the saving passes, no transaction; each event right behind the object's own hook.
            "OnDeleting del", "ObjectDeleting del soft=True",
            "OnSaving new", "ObjectSaving new new=True",
            "OnSaving upd", "ObjectSaving upd new=False",
            // Phase 3: the transaction opens; the server hooks.
            "begin",
            "OnSavingServer new", "OnSavingServer upd",
            // Phase 4: the statements and COMMIT.
            "insert CeItem", "update CeItem", "update CeItem",
            "commit",
            // Phase 5: the hooks behind the commit, each followed by its event, then Committed.
            "OnSaved new", "ObjectSaved new",
            "OnSaved upd", "ObjectSaved upd",
            "OnDeleted del", "ObjectDeleted del",
            "Committed i=1 u=1 d=1",
        ], Trace);
        Assert.Equal(3, Count());
    }

    [ConformanceFact]
    public void TheEventsAreRaisedForAClassWithoutAnyHook()
    {
        var model = Model();
        _ = Script;
        using var space = Open(model);
        Subscribe(space);
        var plain = space.CreateObject<CePlain>(1);
        plain.Label = "p";
        space.CommitChanges();
        plain.Label = "q";
        space.CommitChanges();
        space.Delete(plain);
        Trace.Clear();

        space.CommitChanges();

        Assert.Equal(["Committing 1", "ObjectDeleting q soft=False", "begin", "delete CePlain", "commit", "ObjectDeleted q", "Committed i=0 u=0 d=1"], Trace);
        Assert.Equal(0, Count("CePlain"));
    }

    // ---- Committing and exclusion ----

    [ConformanceFact]
    public void CommittingFiresWithAnEmptySetAndCommittedHasEmptyLists()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Subscribe(space);

        space.CommitChanges();

        Assert.Equal("Committing 0", Trace[0]);
        Assert.Equal("Committed i=0 u=0 d=0", Trace[^1]);
        Assert.DoesNotContain(Trace, line => line.StartsWith("insert", StringComparison.Ordinal) || line.StartsWith("update", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void ExcludingTheOnlyObjectOpensNoTransactionAndTheNextCommitWritesIt()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var exclude = true;
        SpoCommittedEventArgs? committed = null;
        space.Committing += (_, e) =>
        {
            Assert.Same(upd, Assert.Single(e.Pending));
            if (exclude)
                e.Exclude(upd);
        };
        space.Committed += (_, e) => committed = e;
        Trace.Clear();

        space.CommitChanges();

        // No hook, no transaction, no statement; Committed with empty lists.
        Assert.Empty(Trace);
        Assert.NotNull(committed);
        Assert.Equal((0, 0, 0), (committed.Inserted.Count, committed.Updated.Count, committed.Deleted.Count));
        // Still tracked as changed.
        Assert.True(space.IsModifiedObject(upd));
        Assert.Equal(5, upd.Rank);
        Assert.Equal(1L, upd.Version);

        exclude = false;
        space.CommitChanges();
        Assert.Equal(["OnSaving upd", "begin", "OnSavingServer upd", "update CeItem", "commit", "OnSaved upd"], Trace);
        Assert.Same(upd, Assert.Single(committed.Updated));
        Assert.Equal(2L, upd.Version);
    }

    [ConformanceFact]
    public void AnExcludedObjectThatAnotherHookChangesInALaterPassIsStillNotWritten()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var other = space.GetObjectByKey<CeItem>(K(2))!;
        var created = space.CreateObject<CeItem>(K(3));
        created.Name = "new";
        other.Rank = 1;
        var exclude = true;
        space.Committing += (_, e) =>
        {
            if (!exclude)
                return;
            e.Exclude(upd);
            e.Exclude(created);
            e.Exclude(upd); // twice is the same
        };
        // The hook of the other object changes the excluded one while the passes run.
        Script.Saving = (item, _) =>
        {
            if (item.Name == "del")
                upd.Rank = 77;
        };
        Trace.Clear();

        space.CommitChanges();

        Assert.DoesNotContain("OnSaving upd", Trace);
        Assert.DoesNotContain("OnSaving new", Trace);
        Assert.Single(Trace, "update CeItem"); // only the object that was not excluded
        Assert.DoesNotContain("insert CeItem", Trace);
        Assert.True(space.IsModifiedObject(upd));
        Assert.True(space.IsNewObject(created));
        Assert.Equal(77, upd.Rank);
        Assert.Equal(2, Count());

        exclude = false;
        Script.Saving = null;
        Trace.Clear();
        space.CommitChanges();
        Assert.Contains("insert CeItem", Trace);
        Assert.Single(Trace, "update CeItem");
        Assert.Equal(3, Count());
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ACommittingHandlerMayCreateAndDeleteObjectsAndTheyJoinTheCommit()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var del = space.GetObjectByKey<CeItem>(K(2))!;
        SpoCommittingEventArgs? kept = null;
        space.Committing += (sender, e) =>
        {
            kept = e;
            var own = (ISpoObjectSpace)sender!;
            own.CreateObject<CeItem>(K(4)).Name = "made";
            own.Delete(del);
            Assert.Equal(2, own.Query<CeItem>().Count()); // a read is allowed too
        };
        Trace.Clear();

        space.CommitChanges();

        Assert.Contains("OnSaving made", Trace);
        Assert.Contains("OnDeleting del", Trace);
        Assert.Contains("insert CeItem", Trace);
        Assert.Equal(["made", "upd"], space.Query<CeItem>().OrderBy(i => i.Name).Select(i => i.Name).ToList());
        // The arguments are valid only while the event runs.
        Assert.Throws<InvalidOperationException>(() => kept!.Exclude(del));
    }

    [ConformanceFact]
    public void AThrowingCommittingHandlerFailsTheCommitAndKeepsTheTrackingState()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Subscribe(space);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var created = space.CreateObject<CeItem>(K(3));
        var fail = true;
        space.Committing += (_, _) =>
        {
            if (fail)
                throw new InvalidOperationException("not now");
        };
        Trace.Clear();

        Assert.Throws<InvalidOperationException>(space.CommitChanges);

        Assert.Equal(["Committing 2", "CommitFailed Preparing InvalidOperationException"], Trace);
        Assert.Equal(2, Count());
        Assert.True(space.IsModifiedObject(upd));
        Assert.True(space.IsNewObject(created));
        Assert.Equal(5, upd.Rank);
        fail = false;
        space.CommitChanges();
        Assert.Equal(3, Count());
    }

    // ---- ObjectSaving ----

    [ConformanceFact]
    public void ARejectionFromObjectSavingStandsNextToTheHooksRejections()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var del = space.GetObjectByKey<CeItem>(K(2))!;
        upd.Rank = 5;
        space.Delete(del);
        Script.Saving = (_, save) => save.Reject("hook", "the hook says no");
        space.ObjectSaving += (_, e) => e.Reject("event", "the handler says no");
        space.ObjectDeleting += (_, e) => e.Reject("event-delete", "the handler keeps it");
        Trace.Clear();

        var rejected = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal("SPO1081", rejected.Code);
        Assert.Equal(["event-delete", "hook", "event"], rejected.Rejections.Select(r => r.Code));
        Assert.Same(del, rejected.Rejections[0].Entity);
        Assert.Same(upd, rejected.Rejections[2].Entity);
        Assert.DoesNotContain("begin", Trace);
        Assert.True(space.IsModifiedObject(upd));
    }

    [ConformanceFact]
    public void AHandlerThatChangesAnotherObjectMakesThatObjectsHookRunAgain()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var other = space.GetObjectByKey<CeItem>(K(2))!;
        upd.Rank = 5;
        other.Rank = 1;
        // When "del" is saved, the handler sets a value on "upd", whose hook already ran in this pass (D-121).
        space.ObjectSaving += (_, e) =>
        {
            if (e.Object == other && upd.Rank != 50)
                upd.Rank = 50;
        };
        Trace.Clear();

        space.CommitChanges();

        Assert.Equal(2, Trace.Count(line => line == "OnSaving upd"));
        Assert.Equal(1, Trace.Count(line => line == "OnSaving del"));
        Assert.Equal(1, Trace.Count(line => line == "begin"));
        Assert.Equal(50L, Convert.ToInt64(Db.Scalar($"SELECT \"Rank\" FROM \"CeItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void TheSavingArgumentsCarryTheHooksContext()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var seen = new List<string>();
        space.ObjectSaving += (sender, e) =>
        {
            Assert.Same(space, sender);
            Assert.Same(space, e.Context.Space);
            var changed = new List<string>();
            foreach (var property in e.Context.ChangedProperties)
                changed.Add(property);
            seen.Add($"{((CeItem)e.Object).Name} new={e.IsNew} changed={string.Join(",", changed)} was={e.Context.Original<int>(nameof(CeItem.Rank))}");
        };

        space.CommitChanges();

        Assert.Equal(["upd new=False changed=Rank was=0"], seen);
    }

    // ---- Committed, CommitFailed, CommitCancelled ----

    [ConformanceFact]
    public void TheCommittedListsMatchTheRowsWritten()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var del = space.GetObjectByKey<CeItem>(K(2))!;
        var untouched = space.CreateObject<CePlain>(1);
        space.CommitChanges();
        upd.Rank = 5;
        space.Delete(del);
        var created = space.CreateObject<CeItem>(K(3));
        SpoCommittedEventArgs? committed = null;
        space.Committed += (_, e) => committed = e;

        space.CommitChanges();

        Assert.NotNull(committed);
        Assert.Same(created, Assert.Single(committed.Inserted));
        Assert.Same(upd, Assert.Single(committed.Updated));
        Assert.Same(del, Assert.Single(committed.Deleted));
        Assert.DoesNotContain(untouched, committed.Updated);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUncertainCommitRaisesCommitFailedOnceBeforeTheObjectSpaceIsDiscarded(bool async)
    {
        var model = Model();
        Seed(model);
        var space = Open(model);
        Subscribe(space);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var created = space.CreateObject<CeItem>(K(3));
        var failures = new List<SpoCommitFailedEventArgs>();
        var readInside = -1;
        space.CommitFailed += (_, e) =>
        {
            failures.Add(e);
            readInside = space.ModifiedObjects.Count; // still readable: not discarded yet
        };
        _beforeCommit = () => throw new InvalidOperationException("the connection dropped");
        Trace.Clear();

        var uncertain = async
            ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        var failed = Assert.Single(failures);
        Assert.Same(uncertain, failed.Exception);
        Assert.Equal(SpoCommitPhase.Writing, failed.Phase);
        // One change set, built once: the one on the exception.
        Assert.Same(uncertain.Changes, ((SpoCommitUncertainException)failed.Exception).Changes);
        Assert.Equal(
            [(SpoChangeOperation.Added, SpoKeyValue.FromGuid(K(3))), (SpoChangeOperation.Updated, SpoKeyValue.FromGuid(K(1)))],
            uncertain.Changes.Select(c => (c.Operation, c.Key)));
        Assert.Equal(2, readInside);
        Assert.DoesNotContain(Trace, line => line.StartsWith("Committed", StringComparison.Ordinal) || line.StartsWith("CommitCancelled", StringComparison.Ordinal));
        Assert.Equal("SPO1015", Assert.Throws<SpoObjectSpaceException>(() => space.ModifiedObjects).Code);
        await space.DisposeAsync();
    }

    [ConformanceFact]
    public void ACancelledCommitRaisesCommitCancelledOnlyAndAFailedOneCommitFailedOnly()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Subscribe(space);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;

        // Cancelled in the saving pass, then in the server phase.
        Script.Saving = (_, save) => save.Space.Cancel();
        Trace.Clear();
        Assert.Throws<OperationCanceledException>(space.CommitChanges);
        Assert.Equal("CommitCancelled Saving", Trace[^1]);
        Assert.DoesNotContain(Trace, line => line.StartsWith("CommitFailed", StringComparison.Ordinal));
        Script.Saving = null;
        Script.Server = _ => space.Cancel();
        Trace.Clear();
        Assert.Throws<OperationCanceledException>(space.CommitChanges);
        Assert.Equal("CommitCancelled Server", Trace[^1]);

        // Failed in the server phase, then a hook's own OperationCanceledException: a failure, not a cancellation.
        Script.Server = _ => throw new InvalidOperationException("no");
        Trace.Clear();
        Assert.Throws<InvalidOperationException>(space.CommitChanges);
        Assert.Equal("CommitFailed Server InvalidOperationException", Trace[^1]);
        Assert.DoesNotContain(Trace, line => line.StartsWith("CommitCancelled", StringComparison.Ordinal));
        Script.Server = null;
        Script.Saving = (_, _) => throw new OperationCanceledException();
        Trace.Clear();
        Assert.Throws<OperationCanceledException>(space.CommitChanges);
        Assert.Equal("CommitFailed Saving OperationCanceledException", Trace[^1]);

        Script.Saving = null;
        Trace.Clear();
        space.CommitChanges();
        Assert.Equal("Committed i=0 u=1 d=0", Trace[^1]);
    }

    [ConformanceFact]
    public void AVersionConflictNamesTheTrackedObjectAndIsACommitFailureInTheWritingPhase()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Subscribe(space);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        var del = space.GetObjectByKey<CeItem>(K(2))!;
        upd.Rank = 5;
        Db.Execute($"UPDATE \"CeItem\" SET \"Version\" = 9 WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        Trace.Clear();

        var conflict = Assert.Throws<SpoConcurrencyException>(space.CommitChanges);

        Assert.Same(upd, conflict.Object);
        Assert.Equal((SpoKeyValue)K(1), conflict.Key);
        Assert.Equal("CommitFailed Writing SpoConcurrencyException", Trace[^1]);
        // A form reloads exactly that object and saves again.
        space.ReloadObject((SPOLiteObject)conflict.Object!);
        upd.Rank = 6;
        space.CommitChanges();
        Assert.Equal(10L, upd.Version);

        // The same for a delete with a stale version.
        space.Delete(del);
        space.Purge(del);
        Db.Execute($"UPDATE \"CeItem\" SET \"Version\" = 9 WHERE \"Id\" = {Db.GuidLiteral(K(2))}");
        Assert.Same(del, Assert.Throws<SpoConcurrencyException>(space.CommitChanges).Object);
    }

    [ConformanceFact]
    public void AnExceptionFromAnOutcomeHandlerDoesNotReplaceTheCommitsOwn()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var ran = 0;
        space.CommitFailed += (_, _) => throw new NotSupportedException("handler one");
        space.CommitFailed += (_, _) => ran++;
        Script.Saving = (_, _) => throw new InvalidOperationException("the commit's own failure");

        var failure = Assert.Throws<InvalidOperationException>(space.CommitChanges);

        Assert.Equal("the commit's own failure", failure.Message);
        Assert.Equal(1, ran); // the second handler still ran
    }

    // ---- after the commit ----

    [ConformanceFact]
    public void ThrowingCommittedHandlersDoNotStopTheOthersAndTheCommitStands()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var ran = new List<string>();
        space.Committed += (_, _) =>
        {
            ran.Add("first");
            throw new InvalidOperationException("first");
        };
        space.Committed += (_, _) => ran.Add("clean");
        space.Committed += (_, _) =>
        {
            ran.Add("third");
            throw new NotSupportedException("third");
        };
        space.ObjectSaved += (_, _) => throw new ArgumentException("object");
        var failedRaised = false;
        space.CommitFailed += (_, _) => failedRaised = true;

        var after = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        Assert.Equal("SPO1087", after.Code);
        Assert.Equal(["first", "clean", "third"], ran);
        // The object event's failure and both Committed failures, in the order they were thrown.
        Assert.Equal([typeof(ArgumentException), typeof(InvalidOperationException), typeof(NotSupportedException)], after.InnerExceptions.Select(e => e.GetType()));
        Assert.False(failedRaised); // the commit succeeded
        Assert.Equal(2L, upd.Version);
        Assert.False(space.IsModified);
        Assert.Equal(5L, Convert.ToInt64(Db.Scalar($"SELECT \"Rank\" FROM \"CeItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void CommittedHandlerEditSurvivesRefusedReentryForTheNextSave()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var first = space.GetObjectByKey<CeItem>(K(1))!;
        var other = space.GetObjectByKey<CeItem>(K(2))!;
        first.Rank = 5;

        void EditAndSave(object? sender, SpoCommittedEventArgs args)
        {
            space.Committed -= EditAndSave;
            other.Rank = 10;
            space.CommitChanges();
        }

        var observed = new List<SpoCommitResult>();
        var failed = false;
        space.Committed += EditAndSave;
        space.Committed += (_, args) => observed.Add(args.Result);
        space.CommitFailed += (_, _) => failed = true;

        var after = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        Assert.Equal(SpoAfterCommitException.ErrorCode, after.Code);
        var refused = Assert.IsType<SpoObjectSpaceException>(Assert.Single(after.InnerExceptions));
        Assert.Equal("SPO1085", refused.Code);
        Assert.Same(after.Result, Assert.Single(observed));
        Assert.Same(first, Assert.Single(after.Result.Updated));
        Assert.False(failed);
        Assert.False(space.IsModifiedObject(first));
        Assert.True(space.IsModifiedObject(other));
        Assert.Equal(10, other.Rank);
        Assert.Equal(2L, first.Version);
        Assert.Equal(1L, other.Version);
        using (var read = Open(model))
        {
            Assert.Equal(5, read.GetObjectByKey<CeItem>(K(1))!.Rank);
            Assert.Equal(0, read.GetObjectByKey<CeItem>(K(2))!.Rank);
        }

        var next = space.CommitChanges();

        Assert.Same(other, Assert.Single(next.Updated));
        Assert.Equal(2, observed.Count);
        Assert.Same(next, observed[1]);
        Assert.False(space.IsModified);
        Assert.Equal(2L, first.Version);
        Assert.Equal(2L, other.Version);
        using var finalRead = Open(model);
        Assert.Equal(10, finalRead.GetObjectByKey<CeItem>(K(2))!.Rank);
    }

    // ---- calls from handlers ----

    [ConformanceFact]
    public void HandlersFollowTheCallRulesOfTheHooksOfTheirPhase()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var upd = space.GetObjectByKey<CeItem>(K(1))!;
        upd.Rank = 5;
        var results = new List<string>();
        string Try(string name, Action call)
        {
            try
            {
                call();
                return name + " ok";
            }
            catch (SpoObjectSpaceException refused) when (refused.Code == "SPO1085")
            {
                Assert.Contains(name.Split(' ')[0], refused.Message, StringComparison.Ordinal);
                return name + " refused";
            }
        }

        space.Committing += (_, _) => results.AddRange([Try("Committing read", () => space.Query<CeItem>().Count()), Try("Committing commit", () => space.CommitChanges()),
            Try("Committing rollback", space.Rollback), Try("Committing dispose", space.Dispose)]);
        // The object events also fire for the objects the handlers create: each handler acts once, for the changed item.
        space.ObjectSaving += (_, e) =>
        {
            if (e.Object == upd)
                results.AddRange([Try("ObjectSaving change", () => space.CreateObject<CePlain>(5)), Try("ObjectSaving commit", () => space.CommitChanges())]);
        };
        space.ObjectSaved += (_, e) =>
        {
            if (e.Object == upd)
                results.AddRange([Try("ObjectSaved read", () => space.Query<CeItem>().Count()), Try("ObjectSaved change", () => space.CreateObject<CePlain>(6)),
                    Try("ObjectSaved commit", () => space.CommitChanges())]);
        };
        space.Committed += (_, _) => results.AddRange([Try("Committed change", () => space.CreateObject<CePlain>(7)), Try("Committed rollback", space.Rollback)]);

        space.CommitChanges();

        Assert.Equal(
        [
            "Committing read ok", "Committing commit refused", "Committing rollback refused", "Committing dispose refused",
            "ObjectSaving change ok", "ObjectSaving commit refused",
            "ObjectSaved read ok", "ObjectSaved change ok", "ObjectSaved commit refused",
            "Committed change ok", "Committed rollback refused",
        ], results);
        // What a handler behind the commit created waits for the next commit.
        Assert.True(space.IsModified);

        // An outcome handler may read state only.
        results.Clear();
        space.CommitFailed += (_, _) => results.AddRange([Try("CommitFailed read", () => _ = space.ModifiedObjects), Try("CommitFailed change", () => space.CreateObject<CePlain>(8)),
            Try("CommitFailed commit", () => space.CommitChanges())]);
        Script.Saving = (_, _) => throw new InvalidOperationException("no");
        upd.Rank = 6;
        Assert.Throws<InvalidOperationException>(space.CommitChanges);
        Assert.Equal(["CommitFailed read ok", "CommitFailed change refused", "CommitFailed commit refused"], results.TakeLast(3));
    }

    // ---- cost and lifetime ----

    [ConformanceFact]
    public void WithoutSubscribersACommitCreatesNoEventArguments()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var core = (SpoObjectSpace)space;
        var upd = space.GetObjectByKey<CeItem>(K(1))!;

        void Commit(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                upd.Rank++;
                space.CommitChanges();
            }
        }

        // The counter is the guarantee. Comparing allocated bytes is not: a driver's own allocations per commit (about
        // 10 KB on SQL Server) vary by more than the event arguments of a commit.
        Commit(20);
        Assert.Equal(0, core.EventArgsCreated);

        Subscribe(space);
        var created = core.EventArgsCreated;
        Commit(20);

        // With subscribers every commit creates its arguments; without, none.
        Assert.True(core.EventArgsCreated - created >= 20 * 4, $"created {core.EventArgsCreated - created}");
    }

    private sealed class Subscriber
    {
        public int Seen { get; private set; }

        public void OnCommitted(object? sender, SpoCommittedEventArgs e) => Seen++;

        public void OnSaving(object? sender, SpoObjectSavingEventArgs e) => Seen++;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeAndForget(ISpoObjectSpace space)
    {
        var subscriber = new Subscriber();
        space.Committed += subscriber.OnCommitted;
        space.ObjectSaving += subscriber.OnSaving;
        return new WeakReference(subscriber);
    }

    [ConformanceFact]
    public void AfterDisposeNoHandlerIsReferenced()
    {
        var model = Model();
        _ = Script;
        var space = Open(model);
        var weak = SubscribeAndForget(space);
        space.CreateObject<CePlain>(1);
        space.CommitChanges();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.True(weak.IsAlive); // the ObjectSpace holds its subscriber while it lives

        space.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(weak.IsAlive);
        GC.KeepAlive(space);
    }
}
