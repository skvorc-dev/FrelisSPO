using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of <see cref="SeDoc"/> do and the one trace hooks and events write into, per test.</summary>
public sealed class SeHooks
{
    public List<string> Trace { get; } = [];

    public Action<SeDoc, SpoSavingContext>? Saving { get; set; }

    public Action<SeDoc, SpoDeletingContext>? Deleting { get; set; }

    /// <summary>A value <c>OnLoaded</c> assigns to <c>Rank</c>, or null.</summary>
    public int? RankOnLoaded { get; set; }
}

public static class SeScript
{
    private static readonly AsyncLocal<SeHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first call, so it is created in the test's own flow.</summary>
    public static SeHooks Now => Current.Value ??= new SeHooks();
}

// Hooks that write into the trace, so the order of hooks and events shows.
[SpoEntity("e676d881-24ab-4d88-9445-c233e6d55207")]
public partial class SeDoc : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => SeScript.Now.Trace.Add($"OnChanged {propertyName}");

    protected override void OnLoaded()
    {
        SeScript.Now.Trace.Add("OnLoaded " + Title);
        if (SeScript.Now.RankOnLoaded is { } rank)
            Rank = rank;
    }

    protected override void OnSaving(SpoSavingContext save) => SeScript.Now.Saving?.Invoke(this, save);

    protected override void OnDeleting(SpoDeletingContext delete) => SeScript.Now.Deleting?.Invoke(this, delete);
}

// No hook and no setter hook: a setter of it boxes nothing.
[SpoEntity("706287b0-a6ac-4a4f-931a-bd81412e206b")]
public partial class SeCount : SPOLiteObject<int>
{
    [SpoField(1)] public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
    [SpoField(2)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class StateEventModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SeDoc.SpoMetadata, SeCount.SpoMetadata];
}

/// <summary>
/// The change and state events and <c>Reject</c> with a property (card P1.F5.7b, D-79, D-106, D-119, D-80).
/// </summary>
public abstract class StateEventTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<StateEventModule>().Build(NewProvider());

    private static SeHooks Script => SeScript.Now;

    private static List<string> Trace => SeScript.Now.Trace;

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000006{n}");

    // Docs "a" (key 1) and "b" (key 2); counters 1 and 2.
    private void Seed(SpoModel model)
    {
        _ = Script;
        using var space = Open(model);
        space.CreateObject<SeDoc>(K(1)).Title = "a";
        space.CreateObject<SeDoc>(K(2)).Title = "b";
        space.CreateObject<SeCount>(1).Label = "one";
        space.CreateObject<SeCount>(2).Label = "two";
        space.CommitChanges();
        Trace.Clear();
    }

    private static string Describe(SpoObjectsChangedEventArgs e) =>
        $"{e.Kind}: {string.Join(",", e.Objects.Select(o => o is SeDoc doc ? doc.Title : ((SeCount)o).Label))}";

    // ---- ObjectChanged ----

    [ConformanceFact]
    public void ObjectChangedFiresOncePerRealChangeAfterTheObjectsOwnNotifications()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        a.PropertyChanged += (_, e) => Trace.Add("PropertyChanged " + e.PropertyName);
        space.ObjectChanged += (sender, e) =>
        {
            Assert.Same(space, sender);
            Assert.Same(a, e.Object);
            Trace.Add($"ObjectChanged {e.PropertyName} {e.OldValue} -> {e.NewValue} now={(e.PropertyName == nameof(SeDoc.Rank) ? a.Rank : a.Title)}");
        };
        Trace.Clear();

        a.Rank = 5;
        a.Rank = 5; // an equal value is no change
        a.Rank = 6;
        a.Title = "renamed";

        Assert.Equal(
        [
            "OnChanged Rank", "PropertyChanged Rank", "ObjectChanged Rank 0 -> 5 now=5",
            "OnChanged Rank", "PropertyChanged Rank", "ObjectChanged Rank 5 -> 6 now=6",
            "OnChanged Title", "PropertyChanged Title", "ObjectChanged Title a -> renamed now=renamed",
        ], Trace);
    }

    [ConformanceFact]
    public void ObjectChangedIsNotRaisedWhileLoadingOrForWhatTheCommitStamps()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var changes = new List<string>();
        space.ObjectChanged += (_, e) => changes.Add($"{((e.Object as SeDoc)?.Title ?? "count")}.{e.PropertyName}");

        // Loading: materializing a row sets every property and raises nothing.
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var all = space.Query<SeDoc>().ToList();
        Assert.Empty(changes);

        // A commit stamps ModifiedAt and the version through the system path.
        a.Rank = 5;
        var created = space.CreateObject<SeDoc>(K(3));
        created.Title = "new";
        changes.Clear();
        space.CommitChanges();
        Assert.Empty(changes);
        Assert.Equal(2L, a.Version);

        // A reload and a rollback write through the system path too.
        a.Rank = 9;
        changes.Clear();
        space.Rollback();
        space.ReloadObject(a);
        space.Refresh();
        Assert.Empty(changes);

        // A property a hook assigns behind the load is a change like any other.
        Script.RankOnLoaded = 77;
        using var other = Open(model);
        var seen = new List<string>();
        other.ObjectChanged += (_, e) => seen.Add(e.PropertyName);
        _ = other.GetObjectByKey<SeDoc>(K(2));
        Assert.Equal([nameof(SeDoc.Rank)], seen);
        Assert.Equal(2, all.Count);
    }

    [ConformanceFact]
    public void WithoutAnObjectChangedSubscriberASetterOfATrackedObjectAllocatesNothing()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var counter = space.GetObjectByKey<SeCount>(1)!;
        var flips = 0;
        space.ModifiedChanged += (_, _) => flips++; // a subscriber of another event changes nothing about it
        counter.Value = 1;
        counter.Value = 2; // the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            counter.Value = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1999, counter.Value);
        Assert.Equal(1, flips);
        Assert.Equal(0, ((SpoObjectSpace)space).EventArgsCreated);

        // With a subscriber the values arrive, boxed.
        var last = (Old: (object?)null, New: (object?)null);
        space.ObjectChanged += (_, e) => last = (e.OldValue, e.NewValue);
        counter.Value = 7;
        Assert.Equal((1999, 7), ((int)last.Old!, (int)last.New!));
    }

    [ConformanceFact]
    public void AnObjectChangedHandlersExceptionPassesToTheSetterAndTheValueIsStored()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        space.ObjectChanged += (_, _) => throw new InvalidOperationException("from the handler");

        var thrown = Assert.Throws<InvalidOperationException>(() => a.Rank = 5);

        Assert.Equal("from the handler", thrown.Message);
        Assert.Equal(5, a.Rank);
        Assert.True(space.IsModifiedObject(a));
    }

    // ---- ObjectsChanged: one test per kind ----

    [ConformanceFact]
    public void CreatedIsRaisedForCreateObjectWithTheCompleteObject()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var events = new List<string>();
        space.ObjectsChanged += (sender, e) =>
        {
            events.Add(Describe(e));
            // Outside the busy section: the handler may use the ObjectSpace, also to change it.
            Assert.True(space.IsNewObject(e.Objects[0]));
        };

        var created = space.CreateObject<SeCount>(3);
        created.Label = "three";
        var byType = space.CreateObject(typeof(SeDoc));

        Assert.Equal(["Created: ", "Created: "], events); // announced once each, before the caller set anything
        Assert.NotNull(byType);
        // A failed creation announces nothing.
        Assert.Throws<ArgumentException>(() => space.CreateObject<SeCount>(3));
        Assert.Equal(2, events.Count);
    }

    [ConformanceFact]
    public void DeleteMarkedIsRaisedForStoredObjectsAndRemovedForNewOnes()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var b = space.GetObjectByKey<SeDoc>(K(2))!;
        var one = space.GetObjectByKey<SeCount>(1)!;
        var created = space.CreateObject<SeCount>(3);
        created.Label = "three";
        var events = new List<string>();
        space.ObjectsChanged += (_, e) => events.Add(Describe(e));

        space.Delete(a);
        space.Delete(a); // marking a marked object does nothing: no event
        space.Delete(new SPOLiteObject[] { b, created, one });

        Assert.Equal(["DeleteMarked: a", "DeleteMarked: b,one", "Removed: three"], events);

        // A purge of an object that is already marked adds no mark; of a deleted one it does.
        events.Clear();
        space.Purge(a);
        Assert.Empty(events);
    }

    [ConformanceFact]
    public void UndeletedAndRemovedAreRaisedByRollback()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var created = space.CreateObject<SeCount>(3);
        created.Label = "three";
        space.Delete(a);
        var events = new List<string>();
        space.ObjectsChanged += (_, e) => events.Add(Describe(e));

        space.Rollback();

        Assert.Equal(["Undeleted: a", "Removed: three"], events.Order(StringComparer.Ordinal).Reverse());
        events.Clear();
        space.Rollback(); // nothing pending: nothing to report
        Assert.Empty(events);
    }

    [ConformanceFact]
    public void RemovedIsRaisedForACommittedDelete()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var one = space.GetObjectByKey<SeCount>(1)!;
        var b = space.GetObjectByKey<SeDoc>(K(2))!;
        b.Rank = 5;
        var events = new List<string>();
        space.ObjectsChanged += (_, e) => events.Add(Describe(e));
        space.Delete(a);
        space.Delete(one);
        events.Clear();

        space.CommitChanges();

        var removed = Assert.Single(events);
        Assert.StartsWith("Removed: ", removed, StringComparison.Ordinal);
        Assert.Equal(["a", "one"], removed["Removed: ".Length..].Split(',').Order(StringComparer.Ordinal));
        Assert.Null(a.SpoOwner);
    }

    [ConformanceFact]
    public void RemovedIsRaisedWhenAReloadOrARefreshFindsTheRowMissing()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var one = space.GetObjectByKey<SeCount>(1)!;
        var two = space.GetObjectByKey<SeCount>(2)!;
        space.Delete(two);
        var events = new List<string>();
        space.ObjectsChanged += (_, e) => events.Add(Describe(e));
        events.Clear();
        Db.Execute($"DELETE FROM \"SeDoc\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        Db.Execute("DELETE FROM \"SeCount\" WHERE \"Id\" = 1");

        Assert.Equal("SPO1092", Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(a)).Code);
        Assert.Equal(["Removed: a"], events);

        events.Clear();
        space.Refresh();
        // The refresh cleared the delete mark of "two" and found "one" gone.
        Assert.Equal(["Removed: one", "Undeleted: two"], events.Order(StringComparer.Ordinal));
        Assert.Null(one.SpoOwner);
    }

    // ---- ObjectLoaded ----

    [ConformanceFact]
    public void ObjectLoadedFollowsOnLoadedForEveryMaterializedObjectOnly()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        space.ObjectLoaded += (_, e) => Trace.Add("ObjectLoaded " + ((e.Object as SeDoc)?.Title ?? ((SeCount)e.Object).Label));

        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        _ = space.GetObjectByKey<SeDoc>(K(1)); // the identity map: no load
        var docs = space.Query<SeDoc>().OrderBy(d => d.Title).ToList(); // "a" is tracked, "b" is materialized
        _ = space.Query<SeDoc>().ReadOnly().ToList(); // read-only objects are not objects of the ObjectSpace
        _ = space.FindObject<SeCount>(c => c.Label == "one");

        Assert.Equal(
        [
            "OnLoaded a", "ObjectLoaded a",
            "OnLoaded b", "ObjectLoaded b",
            "OnLoaded a", "OnLoaded b", // the read-only query: hooks, no event
            "ObjectLoaded one",
        ], Trace);
        Assert.Same(a, docs[0]);
    }

    [ConformanceFact]
    public void AnObjectLoadedHandlerMayReadButNotChangeAndAThrowingOneFailsTheLoad()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var mode = "read";
        var counted = -1;
        space.ObjectLoaded += (_, _) =>
        {
            switch (mode)
            {
                case "read":
                    counted = space.Query<SeCount>().Count(); // the rows of the statement are read: a read is allowed (D-83)
                    break;
                case "change":
                    space.CreateObject<SeCount>(); // a change is not
                    break;
                case "throw":
                    throw new InvalidOperationException("no");
            }
        };

        Assert.NotNull(space.GetObjectByKey<SeDoc>(K(1)));
        Assert.True(counted >= 0);

        using var other = Open(model);
        other.ObjectLoaded += (_, _) =>
        {
            if (mode == "change")
                other.CreateObject<SeCount>();
            else if (mode == "throw")
                throw new InvalidOperationException("no");
        };
        mode = "change";
        Assert.Equal("SPO1085", Assert.Throws<SpoObjectSpaceException>(() => other.GetObjectByKey<SeDoc>(K(1))).Code);
        mode = "throw";
        Assert.Throws<InvalidOperationException>(() => other.Query<SeDoc>().ToList());

        // Nothing of the failed loads is tracked.
        Assert.Empty(((SpoObjectSpace)other).ModifiedObjects);
        mode = "none";
        Assert.NotNull(other.GetObjectByKey<SeDoc>(K(1)));
    }

    // ---- ModifiedChanged: one test per flip point ----

    [ConformanceFact]
    public void ModifiedChangedFiresAtEveryFlipAndNeverWithoutOne()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var b = space.GetObjectByKey<SeDoc>(K(2))!;
        var flips = new List<bool>();
        space.ModifiedChanged += (sender, _) => flips.Add(((ISpoObjectSpace)sender!).IsModified);

        // The first change; a second change is no flip.
        a.Rank = 1;
        b.Rank = 1;
        a.Title = "x";
        Assert.Equal([true], flips);

        // A successful commit.
        space.CommitChanges();
        Assert.Equal([true, false], flips);
        space.CommitChanges(); // nothing pending: no flip
        Assert.Equal(2, flips.Count);

        // Rollback.
        a.Rank = 2;
        space.Rollback();
        Assert.Equal([true, false, true, false], flips);
        space.Rollback();
        Assert.Equal(4, flips.Count);

        // CreateObject, and Delete of the last new object.
        var created = space.CreateObject<SeCount>(3);
        var second = space.CreateObject<SeCount>(4);
        space.Delete(created);
        Assert.Equal(5, flips.Count); // one new object is still there
        space.Delete(second);
        Assert.Equal([true, false, true, false, true, false], flips);

        // A delete mark, and Refresh.
        space.Delete(b);
        space.Refresh();
        Assert.Equal([true, false, true, false, true, false, true, false], flips);

        // ReloadObject of the last modified object.
        a.Rank = 3;
        b.Rank = 3;
        space.ReloadObject(a);
        Assert.Equal(9, flips.Count); // "b" is still modified
        space.ReloadObject(b);
        Assert.Equal([true, false, true, false, true, false, true, false, true, false], flips);

        // A failed commit flips nothing.
        a.Rank = 4;
        Script.Saving = (_, _) => throw new InvalidOperationException("no");
        Assert.Throws<InvalidOperationException>(space.CommitChanges);
        Assert.Equal(11, flips.Count);
        Assert.True(flips[^1]);
    }

    [ConformanceFact]
    public void ASubscriberStartsFromTheStateOfTheMomentItSubscribes()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        a.Rank = 1; // modified before anyone listens
        var flips = new List<bool>();
        void OnFlip(object? sender, EventArgs e) => flips.Add(space.IsModified);

        space.ModifiedChanged += OnFlip;
        a.Rank = 2;
        Assert.Empty(flips); // it was modified already
        space.CommitChanges();
        Assert.Equal([false], flips);

        space.ModifiedChanged -= OnFlip;
        a.Rank = 3;
        Assert.Single(flips);
    }

    // ---- Rollback, reload, refresh ----

    [ConformanceFact]
    public void RollbackRaisesItsFiveStepsInOrder()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        a.Rank = 5;
        var created = space.CreateObject<SeCount>(3);
        created.Label = "three";
        space.RollingBack += (_, _) => Trace.Add($"RollingBack rank={a.Rank} modified={space.IsModified}");
        a.PropertyChanged += (_, e) => Trace.Add($"PropertyChanged {e.PropertyName} rank={a.Rank}");
        space.ObjectsChanged += (_, e) => Trace.Add("ObjectsChanged " + Describe(e));
        space.ModifiedChanged += (_, _) => Trace.Add($"ModifiedChanged {space.IsModified}");
        space.RolledBack += (_, _) => Trace.Add($"RolledBack modified={space.IsModified}");
        Trace.Clear();

        space.Rollback();

        Assert.Equal(
        [
            "RollingBack rank=5 modified=True",
            "PropertyChanged Rank rank=0",
            "ObjectsChanged Removed: three",
            "ModifiedChanged False",
            "RolledBack modified=False",
        ], Trace);
    }

    [ConformanceFact]
    public void AStateEventHandlerMayReadButNotChangeAndItsExceptionPassesToTheCaller()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        a.Rank = 5;
        var outcome = new List<string>();
        space.RolledBack += (_, _) =>
        {
            outcome.Add("read " + space.Query<SeDoc>().Count());
            try
            {
                space.CreateObject<SeCount>(9);
            }
            catch (SpoObjectSpaceException refused)
            {
                outcome.Add(refused.Code);
            }
            throw new InvalidOperationException("from RolledBack");
        };

        var thrown = Assert.Throws<InvalidOperationException>(space.Rollback);

        Assert.Equal("from RolledBack", thrown.Message);
        Assert.Equal(["read 2", "SPO1085"], outcome);
        // The rollback itself happened.
        Assert.Equal(0, a.Rank);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ObjectReloadedRefreshingAndRefreshedAreRaised()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var b = space.GetObjectByKey<SeDoc>(K(2))!;
        var one = space.GetObjectByKey<SeCount>(1)!;
        var created = space.CreateObject<SeCount>(3);
        created.Label = "three";
        space.ObjectReloaded += (_, e) => Trace.Add($"ObjectReloaded {((SeDoc)e.Object).Title} rank={((SeDoc)e.Object).Rank}");
        space.Refreshing += (_, _) => Trace.Add($"Refreshing modified={space.IsModified}");
        space.Refreshed += (_, e) => Trace.Add("Refreshed removed=" + string.Join(",", e.Removed.Select(o => o is SeDoc doc ? doc.Title : ((SeCount)o).Label)));
        Db.Execute($"UPDATE \"SeDoc\" SET \"Rank\" = 42 WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        Trace.Clear();

        space.ReloadObject(a);

        Assert.Equal(["OnLoaded a", "ObjectReloaded a rank=42"], Trace);

        Db.Execute($"DELETE FROM \"SeDoc\" WHERE \"Id\" = {Db.GuidLiteral(K(2))}");
        Trace.Clear();
        space.Refresh();
        // Refreshing before anything is discarded; Refreshed with the stored object whose row was gone (not the discarded new one).
        Assert.Equal("Refreshing modified=True", Trace[0]);
        Assert.Null(created.SpoOwner);
        Assert.Equal("Refreshed removed=b", Trace[^1]);
        Assert.DoesNotContain(Trace, line => line.StartsWith("ObjectReloaded", StringComparison.Ordinal));
        Assert.Null(b.SpoOwner);
        Assert.Same(space, one.SpoOwner);

        Trace.Clear();
        space.Refresh();
        Assert.Equal("Refreshed removed=", Trace[^1]);
    }

    // ---- Reject with a property ----

    [ConformanceFact]
    public void ARejectionWithAPropertyCarriesItInTheCommitRejection()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        var b = space.GetObjectByKey<SeDoc>(K(2))!;
        a.Rank = -1;
        space.Delete(b);
        Script.Saving = (doc, save) =>
        {
            save.Reject("rank.negative", "The rank must not be negative.", nameof(SeDoc.Rank));
            save.Reject("whole", "And the document as a whole."); // the two-argument call still compiles
        };
        Script.Deleting = (_, delete) => delete.Reject("title.in.use", "The title is still used.", nameof(SeDoc.Title));
        space.ObjectSaving += (_, e) => e.Reject("event", "From the event.", nameof(SeDoc.Title));
        space.ObjectDeleting += (_, e) => e.Reject("event.delete", "From the delete event.");

        var rejected = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal(
            [("title.in.use", "Title"), ("event.delete", null), ("rank.negative", "Rank"), ("whole", null), ("event", "Title")],
            rejected.Rejections.Select(r => (r.Code, r.PropertyName)));
        Assert.Same(a, rejected.Rejections[2].Entity);
    }

    [ConformanceFact]
    public void ARejectionForAnUnknownPropertyIsAnArgumentErrorThatFailsTheCommit()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<SeDoc>(K(1))!;
        a.Rank = 1;
        Script.Saving = (_, save) => save.Reject("c", "m", "Missing");

        var argument = Assert.Throws<ArgumentException>(space.CommitChanges);

        Assert.Equal("propertyName", argument.ParamName);
        Assert.Contains("'Missing'", argument.Message, StringComparison.Ordinal);
        Assert.Equal(1L, a.Version);
        Script.Saving = null;
        space.ObjectSaving += (_, e) => e.Reject("c", "m", "AlsoMissing");
        Assert.Throws<ArgumentException>(space.CommitChanges);
    }
}
