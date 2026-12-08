using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A persistent class whose hooks say whether the commit that ran them was in memory (card P1.F5b.5).</summary>
[SpoEntity("c1a7e4b2-3f9d-4c58-9a61-0d5e8b2f7a31")]
public partial class NpsItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaving(SpoSavingContext save)
    {
        NcScript.Trace.Add($"saving:{Name}:{save.IsNew}:{save.IsInMemoryCommit}:{save.IsNestedCommit}");
        if (Name == "reject")
            save.Reject("NPS-NO", "Not allowed.");
    }

    [SpoHook(SpoHookSide.Client)]
    protected override void OnDeleting(SpoDeletingContext delete) => NcScript.Trace.Add($"deleting:{Name}:{delete.IsInMemoryCommit}");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaved() => NcScript.Trace.Add($"saved:{Name}");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnDeleted() => NcScript.Trace.Add($"deleted:{Name}");
}

public sealed class NonPersistentSpaceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NpsItem.SpoMetadata];
}

/// <summary>
/// The non-persistent ObjectSpace (card P1.F5b.5, D-112): it holds any objects, persistent classes included, reads through its link like a
/// child does, and never writes; its commit accepts the changes in memory.
/// </summary>
public abstract class NonPersistentSpaceTests : ConformanceTests
{
    private readonly bool _remote;
    private readonly List<string> _statements = [];

    protected NonPersistentSpaceTests(ProviderFixture fixture) : base(fixture)
    {
        _remote = fixture.IsRemote;
        NcScript.Reset();
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<NonPersistentSpaceModule>().Build(CommitFaultProvider.Wrap(
        NewProvider(),
        onQuery: query => _statements.Add("query " + query.Table.Name),
        onBegin: () => _statements.Add("begin"),
        onWrite: write => _statements.Add("write " + write)));

    private Guid Seed(SpoModel model, string name = "one")
    {
        using var space = Open(model);
        var item = space.CreateObject<NpsItem>();
        (item.Name, item.Count) = (name, 1);
        space.CommitChanges();
        NcScript.Reset();
        _statements.Clear();
        return item.Id;
    }

    private bool Wrote() => _statements.Exists(s => s.StartsWith("write", StringComparison.Ordinal) || s == "begin");

    private static string CodeOf(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    [ConformanceFact]
    public void ALinkedSpaceIsNotNestedAndNamesNoParent()
    {
        var model = Model();
        using var link = Open(model);
        using var preview = link.CreateNonPersistentObjectSpace();

        Assert.True(preview.IsNonPersistent);
        Assert.False(link.IsNonPersistent);
        Assert.False(preview.IsNested);
        Assert.Null(preview.Parent);
        Assert.Same(link.Context, preview.Context);
    }

    [ConformanceFact]
    public void CreateChangeDeleteAndCommitSendNoWriteAndLeaveTheLinkedObjectsAlone()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        var held = link.GetObjectByKey<NpsItem>(id)!;
        _statements.Clear();
        using var preview = link.CreateNonPersistentObjectSpace();

        var copy = preview.GetObject(held);
        copy.Name = "changed";
        var created = preview.CreateObject<NpsItem>();
        created.Name = "made";
        Assert.True(preview.IsModified);
        var result = preview.CommitChanges();

        Assert.Equal(0, result.Count);
        Assert.False(Wrote());
        Assert.False(preview.IsModified);
        Assert.Equal("one", held.Name);
        Assert.False(link.IsModified);
        Assert.Contains("saving:changed:False:True:False", NcScript.Trace);
        Assert.Contains("saving:made:True:True:False", NcScript.Trace);
        Assert.Contains("saved:changed", NcScript.Trace);

        // A delete leaves the preview and is never written; the link still holds the object, unmarked.
        preview.Delete(copy);
        preview.CommitChanges();

        Assert.False(Wrote());
        Assert.Contains("deleting:changed:True", NcScript.Trace);
        Assert.Contains("deleted:changed", NcScript.Trace);
        Assert.False(link.IsModified);
        Assert.False(link.IsModifiedObject(held));
        using var other = Open(model);
        Assert.Equal(["one"], other.Query<NpsItem>().Select(i => i.Name).ToList());
    }

    [ConformanceFact]
    public void ARejectionStopsTheInMemoryCommitAndCommittedListsTheLocalChanges()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        using var preview = link.CreateNonPersistentObjectSpace();
        var inserted = new List<SPOLiteObject>();
        var updated = new List<SPOLiteObject>();
        preview.Committed += (_, e) =>
        {
            inserted.AddRange(e.Inserted);
            updated.AddRange(e.Updated);
        };
        var copy = preview.GetObjectByKey<NpsItem>(id)!;
        copy.Name = "reject";

        var error = Assert.Throws<SpoCommitRejectedException>(() => preview.CommitChanges());

        Assert.Contains(error.Rejections, r => r.Code == "NPS-NO");
        Assert.True(preview.IsModified);
        Assert.Empty(inserted);
        copy.Name = "fine";
        var made = preview.CreateObject<NpsItem>();
        made.Name = "made";
        preview.CommitChanges();

        Assert.False(preview.IsModified);
        Assert.Same(made, Assert.Single(inserted));
        Assert.Same(copy, Assert.Single(updated));
        Assert.False(Wrote());
    }

    [ConformanceFact]
    public void WithoutALinkAQueryIsTheTypedErrorAndLocalObjectsAreFound()
    {
        var model = Model();
        using var preview = model.CreateNonPersistentObjectSpace();
        var item = preview.CreateObject<NpsItem>();
        item.Name = "local";

        Assert.Same(item, preview.GetObjectByKey<NpsItem>(item.Id));
        Assert.Null(preview.GetObjectByKey<NpsItem>(Guid.NewGuid()));
        Assert.Same(item, preview.GetObject(item));
        Assert.Equal("SPO1319", CodeOf(() => preview.Query<NpsItem>().ToList()));
        preview.CommitChanges();

        Assert.False(preview.IsModified);
        Assert.Contains("saving:local:True:True:False", NcScript.Trace);
        Assert.Same(item, preview.GetObjectByKey<NpsItem>(item.Id));
        Assert.Empty(_statements);
        preview.Delete(item);
        preview.CommitChanges();
        Assert.Null(preview.GetObjectByKey<NpsItem>(item.Id));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void ADisposedLinkIsTheTypedErrorOnTheNextLinkedReadAndLocalObjectsStayUsable()
    {
        var model = Model();
        var id = Seed(model);
        var link = Open(model);
        using var preview = link.CreateNonPersistentObjectSpace();
        var copy = preview.GetObjectByKey<NpsItem>(id)!;
        link.Dispose();

        Assert.Equal("SPO1320", CodeOf(() => preview.Query<NpsItem>().ToList()));
        Assert.Equal("SPO1320", CodeOf(() => preview.GetObjectByKey<NpsItem>(Guid.NewGuid())));
        Assert.Equal("SPO1320", CodeOf(() => preview.ReloadObject(copy)));
        Assert.Same(copy, preview.GetObjectByKey<NpsItem>(id)); // held here: no read is needed
        copy.Name = "after";
        preview.CreateObject<NpsItem>().Name = "made after";
        preview.CommitChanges();
        Assert.Contains("saved:made after", NcScript.Trace);
        Assert.False(preview.IsModified);
        Assert.Contains("saved:after", NcScript.Trace);
    }

    [ConformanceFact]
    public void ReloadObjectShowsTheLinkedInstancesCurrentValueAndRunsNoStatement()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        var held = link.GetObjectByKey<NpsItem>(id)!;
        using var preview = link.CreateNonPersistentObjectSpace();
        var copy = preview.GetObject(held);
        copy.Name = "mine";
        held.Name = "linked-newer"; // not committed: the link's instance, not the database, is the source
        _statements.Clear();

        preview.ReloadObject(copy);

        Assert.Equal("linked-newer", copy.Name);
        Assert.False(preview.IsModified);
        Assert.Empty(_statements);
        Assert.Equal("linked-newer", held.Name);
        Assert.True(link.IsModifiedObject(held)); // the link's own change is untouched
    }

    [ConformanceFact]
    public void ARollbackIsLocalAndAChildOfThePreviewMergesIntoItWithoutAWrite()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        using var preview = link.CreateNonPersistentObjectSpace();
        var copy = preview.GetObjectByKey<NpsItem>(id)!;
        copy.Name = "dropped";
        preview.Rollback();
        Assert.Equal("one", copy.Name);
        Assert.False(preview.IsModified);

        using var child = preview.CreateNestedObjectSpace();
        Assert.Same(preview, child.Parent);
        var inner = child.GetObject(copy);
        inner.Name = "from child";
        child.CommitChanges();
        Assert.Equal("from child", copy.Name);
        Assert.True(preview.IsModified);
        preview.CommitChanges();

        Assert.False(preview.IsModified);
        Assert.False(Wrote());
        Assert.False(link.IsModified);
        Assert.Equal("one", link.GetObjectByKey<NpsItem>(id)!.Name);
    }

    [ConformanceFact]
    public void WritesLocksAndBlocksAreTheTypedErrorAndSendNothing()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        using var preview = link.CreateNonPersistentObjectSpace();

        // A remote link refuses these first, with its own code (SPO1300 range of the remote ObjectSpace); the preview of a local one says SPO1321.
        var bulk = Assert.Throws<SpoObjectSpaceException>(() => preview.Query<NpsItem>().ExecuteDelete());
        var locked = Assert.Throws<SpoObjectSpaceException>(() => preview.GetForUpdate<NpsItem>(id, SpoLockMode.Shared));
        if (!_remote)
            Assert.Equal(["SPO1321", "SPO1321"], new[] { bulk.Code, locked.Code });
        Assert.False(Wrote());
    }

    [ConformanceFact]
    public void AQueryThroughTheLinkIsAReadAndCopiesWhatTheLinkHolds()
    {
        var model = Model();
        var id = Seed(model);
        using var link = Open(model);
        var held = link.GetObjectByKey<NpsItem>(id)!;
        held.Name = "pending";
        using var preview = link.CreateNonPersistentObjectSpace();
        _statements.Clear();

        var found = preview.Query<NpsItem>().Where(i => i.Count == 1).ToList();

        var copy = Assert.Single(found);
        Assert.NotSame(held, copy);
        Assert.Equal("pending", copy.Name); // the link's instance, mapped through the chain
        Assert.False(Wrote());
        Assert.False(preview.IsModified);
    }
}
