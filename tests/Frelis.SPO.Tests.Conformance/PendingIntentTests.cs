using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary><c>GetPendingIntent</c> (card P1.F5b.8): for every mark it says what the next commit then does.</summary>
public abstract class PendingIntentTests : ConformanceTests
{
    private readonly bool _remote;

    protected PendingIntentTests(ProviderFixture fixture) : base(fixture)
    {
        _remote = fixture.IsRemote;
        _ = RbScript.Now;
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<RollbackModule>().Build(NewProvider());

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000003{n}");

    // Four items; items 3 and 4 are soft-deleted. Two owners (no soft delete).
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        space.CreateObject<RbOwner>("o1").Label = "one";
        space.CreateObject<RbOwner>("o2").Label = "two";
        for (var i = 1; i <= 4; i++)
            space.CreateObject<RbItem>(K(i)).Name = "item " + i;
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<RbItem>(K(3))!);
        space.Delete(space.GetObjectByKey<RbItem>(K(4))!);
        space.CommitChanges();
    }

    private static RbItem Deleted(ISpoObjectSpace space, int n)
    {
        var id = K(n);
        return space.Query<RbItem>().IncludeDeleted().Single(i => i.Id == id);
    }

    [ConformanceFact]
    public void EveryMarkAnswersWhatTheNextCommitThenDoes()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var untouched = space.GetObjectByKey<RbOwner>("o1")!;
        var changed = space.GetObjectByKey<RbItem>(K(1))!;
        var deleted = space.GetObjectByKey<RbItem>(K(2))!;
        var removed = space.GetObjectByKey<RbOwner>("o2")!;
        var restored = Deleted(space, 3);
        var created = space.CreateObject<RbItem>(K(5));
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(changed));
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(restored));

        changed.Name = "changed";
        changed.Name = "item 1"; // set back: the change bit stays, so it is still written (D-106)
        space.Delete(deleted);
        space.Delete(removed);
        space.Restore(restored);
        restored.Note = "back";
        created.Name = "new";

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(untouched));
        Assert.Equal(SpoPendingIntent.Update, space.GetPendingIntent(changed));
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(deleted));
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(removed));
        Assert.Equal(SpoPendingIntent.Restore, space.GetPendingIntent(restored));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(created));

        var result = space.CommitChanges();

        Assert.Same(created, Assert.Single(result.Inserted));
        Assert.Same(changed, Assert.Single(result.Updated));
        Assert.Same(restored, Assert.Single(result.Restored));
        Assert.Equal(2, result.Deleted.Count);
        Assert.Contains(deleted, result.Deleted);
        Assert.Contains(removed, result.Deleted);
        Assert.Empty(result.Purged);
        foreach (var kept in new SPOLiteObject[] { untouched, changed, restored, created })
            Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(kept));
        // A committed delete left the ObjectSpace.
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.GetPendingIntent(deleted)).Code);
    }

    [ConformanceFact]
    public void APurgeAnswersPurgeAndTheLaterMarkDecides()
    {
        if (_remote)
            return; // Purge is refused on a middle-tier client
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var purged = Deleted(space, 3);
        var live = space.GetObjectByKey<RbItem>(K(1))!;
        var again = Deleted(space, 4);

        space.Purge(purged);
        space.Delete(live);
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(live));
        space.Purge(live);
        space.Purge(again);
        space.Restore(again);

        Assert.Equal(SpoPendingIntent.Purge, space.GetPendingIntent(purged));
        Assert.Equal(SpoPendingIntent.Purge, space.GetPendingIntent(live));
        Assert.Equal(SpoPendingIntent.Restore, space.GetPendingIntent(again));

        var result = space.CommitChanges();

        Assert.Equal(2, result.Purged.Count);
        Assert.Contains(purged, result.Purged);
        Assert.Contains(live, result.Purged);
        Assert.Same(again, Assert.Single(result.Restored));
    }

    [ConformanceFact]
    public void RollbackAnswersNoneAndAnUntrackedObjectIsSpo1012()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var changed = space.GetObjectByKey<RbItem>(K(1))!;
        var deleted = space.GetObjectByKey<RbItem>(K(2))!;
        var created = space.CreateObject<RbItem>(K(5));
        changed.Rank = 9;
        space.Delete(deleted);

        space.Rollback();

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(changed));
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(deleted));
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.GetPendingIntent(created)).Code);
    }

    [ConformanceFact]
    public void InATransactionBlockItAnswersForTheNextCommit()
    {
        if (_remote)
            return; // a middle-tier client runs no transaction block
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var deleted = space.GetObjectByKey<RbItem>(K(2))!;

        space.ExecuteInTransaction(_ =>
        {
            var created = space.CreateObject<RbItem>(K(5));
            created.Name = "new";
            space.Delete(deleted);
            space.CommitChanges();

            Assert.True(space.IsNewObject(created));
            Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(created));
            Assert.True(space.IsObjectToDelete(deleted));
            Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(deleted));

            created.Name = "renamed";
            Assert.Equal(SpoPendingIntent.Update, space.GetPendingIntent(created));
            var result = space.CommitChanges();
            Assert.True(result.IsPending);
            Assert.Same(created, Assert.Single(result.Updated));
            Assert.Empty(result.Deleted);
        });
    }

    [ConformanceFact]
    public void ANestedObjectSpaceAnswersForItsOwnCommit()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var parentNew = space.CreateObject<RbItem>(K(5));
        parentNew.Name = "new in the parent";
        var item = space.GetObjectByKey<RbItem>(K(1))!;
        using var child = space.CreateNestedObjectSpace();
        var copy = child.GetObject(item);
        var newCopy = child.GetObject(parentNew);
        var created = child.CreateObject<RbItem>(K(6));
        created.Name = "new in the child";
        Assert.Equal(SpoPendingIntent.None, child.GetPendingIntent(newCopy));
        newCopy.Rank = 3;
        child.Delete(copy);

        Assert.Equal(SpoPendingIntent.Update, child.GetPendingIntent(newCopy));
        Assert.Equal(SpoPendingIntent.Delete, child.GetPendingIntent(copy));
        Assert.Equal(SpoPendingIntent.Insert, child.GetPendingIntent(created));
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(item));

        child.CommitChanges();

        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(parentNew));
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(item));
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(space.GetObject(created)));
    }

    [ConformanceFact]
    public void ANonPersistentObjectAnswersLikeAnyOther()
    {
        var model = new SpoModelBuilder().AddModule<NonPersistentModule>().Build(NewProvider());
        using var space = Open(model);
        var note = space.CreateObject<NpNote>();
        note.Text = "a";
        Assert.Equal(SpoPendingIntent.Insert, space.GetPendingIntent(note));
        space.CommitChanges();
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(note));
        note.Text = "b";
        Assert.Equal(SpoPendingIntent.Update, space.GetPendingIntent(note));
        space.Delete(note);
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(note));
    }
}
