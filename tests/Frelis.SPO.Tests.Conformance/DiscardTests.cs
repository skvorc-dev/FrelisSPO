using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary><c>Discard</c> (card P1.F5b.10, D-183): one object's pending change is taken back, every other object keeps its own.</summary>
public abstract class DiscardTests : ConformanceTests
{
    private readonly bool _remote;

    protected DiscardTests(ProviderFixture fixture) : base(fixture)
    {
        _remote = fixture.IsRemote;
        _ = RbScript.Now;
        AgScript.Reset();
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<RollbackModule>().Build(NewProvider());

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000005{n}");

    // Owners "o1" and "o2"; items 1 (owned by "o1") and 2; item 3 is soft-deleted.
    private SpoModel Seeded()
    {
        var model = Model();
        using var space = Open(model);
        space.CreateObject<RbOwner>("o1").Label = "one";
        space.CreateObject<RbOwner>("o2").Label = "two";
        for (var i = 1; i <= 3; i++)
            space.CreateObject<RbItem>(K(i)).Name = "item " + i;
        ReferenceKey.Set(space.GetObjectByKey<RbItem>(K(1))!, "Owner", "o1");
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<RbItem>(K(3))!);
        space.CommitChanges();
        return model;
    }

    [ConformanceFact]
    public void AChangedObjectGetsItsValuesBackAndTheOthersKeepTheirs()
    {
        var model = Seeded();
        using var space = Open(model);
        var one = space.GetObjectByKey<RbItem>(K(1))!;
        var two = space.GetObjectByKey<RbItem>(K(2))!;
        one.Name = "changed";
        one.Rank = 7;
        two.Name = "kept";
        var raised = new List<string?>();
        one.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        space.Discard(one);

        Assert.Equal(("item 1", 0), (one.Name, one.Rank));
        Assert.Equal([nameof(RbItem.Name), nameof(RbItem.Rank)], raised.Order());
        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(one));
        Assert.Equal([two], space.ModifiedObjects);
        Assert.Same(two, Assert.Single(space.CommitChanges().Updated));
    }

    [ConformanceFact]
    public void ADeleteAndARestoreMarkAreTakenBack()
    {
        var model = Seeded();
        using var space = Open(model);
        var soft = space.GetObjectByKey<RbItem>(K(1))!;
        var lite = space.GetObjectByKey<RbOwner>("o2")!;
        var id = K(3);
        var restored = space.Query<RbItem>().IncludeDeleted().Single(i => i.Id == id);
        space.Delete(soft);
        space.Delete(lite);
        space.Restore(restored);
        restored.Note = "back";
        var changes = 0;
        space.ModifiedChanged += (_, _) => changes++;

        space.Discard(soft);
        space.Discard(lite);
        space.Discard(restored);

        Assert.False(space.IsModified);
        Assert.Equal(1, changes);
        Assert.Null(restored.Note);
        Assert.True(restored.IsDeleted);
        Assert.True(space.CommitChanges().IsEmpty);
        Assert.Same(soft, space.GetObjectByKey<RbItem>(K(1)));
    }

    [ConformanceFact]
    public void APurgeMarkIsTakenBack()
    {
        if (_remote)
            return; // Purge is refused on a middle-tier client
        var model = Seeded();
        using var space = Open(model);
        var item = space.GetObjectByKey<RbItem>(K(1))!;
        space.Delete(item);
        space.Purge(item);

        space.Discard(item);

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(item));
        Assert.True(space.CommitChanges().IsEmpty);
    }

    [ConformanceFact]
    public void ANewObjectLeavesAndOnlyIt()
    {
        var model = Seeded();
        using var space = Open(model);
        var kept = space.CreateObject<RbItem>(K(4));
        kept.Name = "kept";
        var gone = space.CreateObject<RbItem>(K(5));
        gone.Name = "gone";

        space.Discard(gone);

        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Discard(gone)).Code);
        Assert.Equal([kept], space.ModifiedObjects);
        Assert.Same(kept, Assert.Single(space.CommitChanges().Inserted));
        Assert.Null(space.GetObjectByKey<RbItem>(K(5)));
    }

    [ConformanceFact]
    public void AnUnchangedObjectIsLeftAsItIsAndAnUntrackedOneIsRefused()
    {
        var model = Seeded();
        using var space = Open(model);
        var one = space.GetObjectByKey<RbItem>(K(1))!;
        var raised = 0;
        one.PropertyChanged += (_, _) => raised++;
        var changes = 0;
        space.ModifiedChanged += (_, _) => changes++;

        space.Discard(one);

        Assert.Equal((0, 0), (raised, changes));
        using var other = Open(model);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => other.Discard(one)).Code);
    }

    [ConformanceFact]
    public void ItIsRefusedFromAHookOfACommit()
    {
        var model = Seeded();
        using var space = Open(model);
        var one = space.GetObjectByKey<RbItem>(K(1))!;
        one.Name = "changed";
        string? code = null;
        RbScript.Now.Saving = save => code = Assert.Throws<SpoObjectSpaceException>(() => save.Space.Discard(one)).Code;

        space.CommitChanges();

        Assert.Equal("SPO1085", code);
    }

    [ConformanceFact]
    public void AMovedReferenceMovesTheChildBackIntoItsCollection()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using var space = Open(model);
        var first = space.CreateObject<AgInvoice>();
        var second = space.CreateObject<AgInvoice>();
        (first.Number, second.Number) = (1, 2);
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (11, first);
        space.CommitChanges();
        Assert.Equal([line], first.Lines);
        line.Invoice = second;

        space.Discard(line);

        Assert.Same(first, line.Invoice);
        Assert.Equal([line], first.Lines);
        Assert.Empty(second.Lines);
    }

    [ConformanceFact]
    public void ANewOwnerTakesItsNewOwnedObjectsAlongAndANewChildLeavesTheCollection()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using var space = Open(model);
        var stored = space.CreateObject<AgInvoice>();
        stored.Number = 1;
        space.CommitChanges();
        var child = space.CreateObject<AgLine>();
        (child.Number, child.Invoice) = (11, stored);
        var owner = space.CreateObject<AgInvoice>();
        owner.Number = 2;
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (21, owner);
        var part = space.CreateObject<AgPart>();
        (part.Number, part.Line) = (211, line);

        space.Discard(child);
        space.Discard(owner);

        Assert.Empty(stored.Lines);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void AnOwnersDeleteTakesBackWhatAFailedCommitHadMarkedOnItsOwnedObjects()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        Guid id;
        using (var seed = Open(model))
        {
            var invoice = seed.CreateObject<AgInvoice>();
            invoice.Number = 1;
            var line = seed.CreateObject<AgLine>();
            (line.Number, line.Invoice) = (11, invoice);
            var part = seed.CreateObject<AgPart>();
            (part.Number, part.Line) = (111, line);
            seed.CommitChanges();
            id = invoice.Id;
        }
        using var space = Open(model);
        var owner = space.GetObjectByKey<AgInvoice>(id)!;
        space.Delete(owner);
        AgScript.Reject = 11;
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        Assert.Equal(3, space.ModifiedObjects.Count);

        space.Discard(owner);

        Assert.False(space.IsModified);
        Assert.Single(owner.Lines);
        // Deleting it again cascades again.
        AgScript.Reset();
        space.Delete(owner);
        Assert.Equal(3, space.CommitChanges().Deleted.Count);
    }

    [ConformanceFact]
    public void DiscardingOneOwnedObjectLeavesTheOwnersDeleteAndTheCommitMarksItAgain()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using var space = Open(model);
        var owner = space.CreateObject<AgInvoice>();
        owner.Number = 1;
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (11, owner);
        space.CommitChanges();
        space.Delete(owner);
        AgScript.Reject = 11;
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());

        space.Discard(line);

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(line));
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(owner));
        AgScript.Reset();
        Assert.Equal(2, space.CommitChanges().Deleted.Count);
    }

    // The state a commit that did not finish leaves: the owner is marked for delete, and so is its line, by the cascade.
    private (ISpoObjectSpace Space, AgInvoice Owner, AgLine Line) OwnerWithARefusedDelete(SpoModel model)
    {
        var space = Open(model);
        var owner = space.CreateObject<AgInvoice>();
        owner.Number = 1;
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (11, owner);
        space.CommitChanges();
        Assert.Single(owner.Lines);
        space.Delete(owner);
        AgScript.Reject = 11;
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        AgScript.Reset();
        return (space, owner, line);
    }

    [ConformanceFact]
    public void ReloadingAnOwnerTakesBackWhatAFailedCommitHadMarkedOnItsOwnedObjects()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        var (space, owner, line) = OwnerWithARefusedDelete(model);
        using var _ = space;

        space.ReloadObject(owner);

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(line));
        Assert.False(space.IsModified);
        Assert.Same(line, Assert.Single(owner.Lines));
        space.CommitChanges();
        using (var fresh = Open(model))
            Assert.Single(fresh.GetObjectByKey<AgInvoice>(owner.Id)!.Lines);
        // Deleting it again cascades again.
        space.Delete(owner);
        Assert.Equal(2, space.CommitChanges().Deleted.Count);
    }

    [ConformanceFact]
    public void ReloadingOneOwnedObjectLeavesTheOwnersDeleteAndTheCommitMarksItAgain()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        var (space, owner, line) = OwnerWithARefusedDelete(model);
        using var _ = space;

        space.ReloadObject(line);

        Assert.Equal(SpoPendingIntent.None, space.GetPendingIntent(line));
        Assert.Equal(SpoPendingIntent.Delete, space.GetPendingIntent(owner));
        Assert.Equal(2, space.CommitChanges().Deleted.Count);
    }

    [ConformanceFact]
    public void AnOwnedObjectGivenUpByItselfLeavesTheOthersOfTheFailedCommitToTheirOwner()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using var space = Open(model);
        var owner = space.CreateObject<AgInvoice>();
        owner.Number = 1;
        var (first, second) = (space.CreateObject<AgLine>(), space.CreateObject<AgLine>());
        (first.Number, first.Invoice, second.Number, second.Invoice) = (11, owner, 12, owner);
        space.CommitChanges();
        space.Delete(owner);
        AgScript.Reject = 11;
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        AgScript.Reset();

        space.Discard(first);
        space.Discard(owner);

        Assert.False(space.IsModified);
        Assert.Equal(2, owner.Lines.Count);
    }

    [ConformanceFact]
    public void ReloadingALineRemovedFromItsOwnersCollectionPutsItBack()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using var space = Open(model);
        var owner = space.CreateObject<AgInvoice>();
        owner.Number = 1;
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (11, owner);
        space.CommitChanges();
        Assert.Single(owner.Lines);
        owner.Lines.Remove(line);
        Assert.Empty(owner.Lines);

        space.ReloadObject(line);

        Assert.Same(owner, line.Invoice);
        Assert.Same(line, Assert.Single(owner.Lines));
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ThePendingManyToManyLinksOfTheObjectAreUndoneOnBothEnds()
    {
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());
        using var space = Open(model);
        var tag = space.CreateObject<BkTag>(new SpoKeyValue("t1"));
        var other = space.CreateObject<BkTag>(new SpoKeyValue("t2"));
        var item = space.CreateObject<BkItem>(1);
        var second = space.CreateObject<BkItem>(2);
        item.Tags.Add(tag);
        space.CommitChanges();
        item.Tags.Remove(tag);
        item.Tags.Add(other);
        second.Tags.Add(other);

        space.Discard(item);

        Assert.Equal([tag], item.Tags);
        Assert.Equal([item], tag.Items);
        Assert.Equal([second], other.Items);
        var result = space.CommitChanges();
        Assert.Single(result.LinkChanges);
        Assert.Empty(result.Updated);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadKeepsPendingLinksAndRefreshDropsThemOnBothEnds(bool useAsync)
    {
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());
        using var space = Open(model);
        var original = space.CreateObject<BkTag>(new SpoKeyValue("original"));
        var pending = space.CreateObject<BkTag>(new SpoKeyValue("pending"));
        var item = space.CreateObject<BkItem>(1);
        item.Tags.Add(original);
        space.CommitChanges();
        Assert.Same(original, Assert.Single(item.Tags));
        Assert.Same(item, Assert.Single(original.Items));
        Assert.Empty(pending.Items);

        item.Tags.Remove(original);
        item.Tags.Add(pending);
        if (useAsync)
            await space.ReloadObjectAsync(item);
        else
            space.ReloadObject(item);

        Assert.Same(pending, Assert.Single(item.Tags));
        Assert.Same(item, Assert.Single(pending.Items));
        Assert.Empty(original.Items);

        if (useAsync)
            await space.RefreshAsync();
        else
            space.Refresh();

        Assert.Same(original, Assert.Single(item.Tags));
        Assert.Same(item, Assert.Single(original.Items));
        Assert.Empty(pending.Items);
        Assert.Empty(space.CommitChanges().LinkChanges);
    }

    [ConformanceFact]
    public void InATransactionBlockOnlyWhatTheBlockHasNotWrittenIsDiscarded()
    {
        if (_remote)
            return; // a middle-tier client runs no transaction block
        var model = Seeded();
        using var space = Open(model);
        var one = space.GetObjectByKey<RbItem>(K(1))!;
        var two = space.GetObjectByKey<RbItem>(K(2))!;

        space.ExecuteInTransaction(_ =>
        {
            one.Name = "written";
            space.Delete(two);
            space.CommitChanges();
            one.Name = "pending";

            space.Discard(one);
            space.Discard(two);

            Assert.Equal("written", one.Name);
            Assert.True(space.IsObjectToDelete(two));
        });

        using var check = Open(model);
        Assert.Equal("written", check.GetObjectByKey<RbItem>(K(1))!.Name);
        Assert.Null(check.GetObjectByKey<RbItem>(K(2)));
    }

    [ConformanceFact]
    public void ANestedObjectSpaceDiscardsItsOwnCopyAndTheParentIsUntouched()
    {
        var model = Seeded();
        using var space = Open(model);
        var one = space.GetObjectByKey<RbItem>(K(1))!;
        one.Name = "parent";
        using var child = space.CreateNestedObjectSpace();
        var copy = child.GetObject(one);
        copy.Name = "child";
        var created = child.CreateObject<RbItem>(K(6));
        created.Name = "new";
        var two = child.GetObjectByKey<RbItem>(K(2))!;
        child.Delete(two);

        child.Discard(copy);
        child.Discard(created);
        child.Discard(two);

        Assert.Equal("parent", copy.Name);
        Assert.False(child.IsModified);
        Assert.Equal("parent", one.Name);
        Assert.True(child.CommitChanges().IsEmpty);
        Assert.Equal([one], space.ModifiedObjects);
    }
}
