using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of the running test saw and what they are told to do; per test, since the suites run in parallel.</summary>
public static class NcScript
{
    private static readonly AsyncLocal<List<string>?> Lines = new();
    private static readonly AsyncLocal<bool> RejectNested = new();

    public static List<string> Trace => Lines.Value ??= [];

    /// <summary>Whether <c>OnSaving</c> of an invoice rejects a nested commit.</summary>
    public static bool Reject
    {
        get => RejectNested.Value;
        set => RejectNested.Value = value;
    }

    public static void Reset()
    {
        Lines.Value = [];
        Reject = false;
    }
}

[SpoEntity("c1a7e4b2-3f9d-4c58-9a61-0d5e8b2f7a01")]
public partial class NcInvoice : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    [SpoAssociation("NcInvoice-Lines")] public partial SpoCollection<NcLine> Lines { get; }

    // D-125: only the entity's own code sets the Id; the tests ask for it where an application would have its own method.
    public void ChangeId(Guid id) => Id = id;

    protected override void AfterConstruction() => NcScript.Trace.Add("constructed");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaving(SpoSavingContext save)
    {
        NcScript.Trace.Add($"saving:{Number}:{save.IsNestedCommit}");
        // A hook that creates an object skips the nested commit, so the root creates it once.
        if (Number == "audit" && save.IsNew && !save.IsNestedCommit)
            save.Space.CreateObject<NcAudit>().Text = Number;
        if (NcScript.Reject && save.IsNestedCommit)
            save.Reject("NOT-HERE", "Not here.");
    }

    [SpoHook(SpoHookSide.Client)]
    protected override void OnDeleting(SpoDeletingContext delete) => NcScript.Trace.Add($"deleting:{Number}:{delete.IsNestedCommit}");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaved() => NcScript.Trace.Add($"saved:{Number}");
}

[SpoEntity("c1a7e4b2-3f9d-4c58-9a61-0d5e8b2f7a02")]
public partial class NcLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("NcInvoice-Lines")] public partial NcInvoice? Invoice { get; set; }
}

[SpoEntity("c1a7e4b2-3f9d-4c58-9a61-0d5e8b2f7a03")]
public partial class NcAudit : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

[SpoEntity("c1a7e4b2-3f9d-4c58-9a61-0d5e8b2f7a04")]
public partial class NcCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class NestedCommitModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NcInvoice.SpoMetadata, NcLine.SpoMetadata, NcAudit.SpoMetadata, NcCode.SpoMetadata];
}

/// <summary>
/// The commit of a nested ObjectSpace (card P1.F5b.2b, D-82): the saving passes run in the child, everything is checked first, and the
/// changes are merged into the parent's instances without a statement; only the root writes.
/// </summary>
public abstract class NestedCommitTests : ConformanceTests
{
    private readonly bool _remote;

    protected NestedCommitTests(ProviderFixture fixture) : base(fixture)
    {
        _remote = fixture.IsRemote;
        NcScript.Reset();
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<NestedCommitModule>().Build(NewProvider());

    private sealed record Seeded(Guid First, Guid Second);

    // Two invoices, every Total 1; the first has one line.
    private Seeded Seed(SpoModel model)
    {
        using var space = Open(model);
        var first = space.CreateObject<NcInvoice>();
        (first.Number, first.Total) = ("A-1", 1);
        var second = space.CreateObject<NcInvoice>();
        (second.Number, second.Total) = ("A-2", 1);
        var line = space.CreateObject<NcLine>();
        (line.Name, line.Invoice) = ("first line", first);
        space.CommitChanges();
        NcScript.Reset();
        return new(first.Id, second.Id);
    }

    private static NcInvoice Get(ISpoObjectSpace space, Guid id) => space.GetObjectByKey<NcInvoice>(id)!;

    private static SpoNestedConflict OneConflict(ISpoObjectSpace child)
    {
        var error = Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());
        Assert.Equal("SPO1315", error.Code);
        return Assert.Single(error.Conflicts);
    }

    [ConformanceFact]
    public void TwoChildrenThatChangeDifferentFieldsOfOneObjectBothMerge()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var a = parent.CreateNestedObjectSpace();
        using var b = parent.CreateNestedObjectSpace();
        var inA = a.GetObject(invoice);
        var inB = b.GetObject(invoice);
        inA.Total = 5;
        inB.Note = "from b";

        a.CommitChanges();
        b.CommitChanges();

        Assert.Equal((5, "from b"), (invoice.Total, invoice.Note));
        Assert.True(parent.IsModifiedObject(invoice));
        Assert.Equal(1, parent.GetOriginalValue(invoice, nameof(NcInvoice.Total)));
        Assert.False(a.IsModified);
        Assert.False(b.IsModified);
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal((5, "from b"), (Get(reader, data.First).Total, Get(reader, data.First).Note));
    }

    [ConformanceFact]
    public void TheSecondChildToChangeTheSameFieldGetsTheConflictThatNamesObjectAndField()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var a = parent.CreateNestedObjectSpace();
        using var b = parent.CreateNestedObjectSpace();
        a.GetObject(invoice).Total = 5;
        var inB = b.GetObject(invoice);
        inB.Total = 777001;
        a.CommitChanges();

        var error = Assert.Throws<SpoNestedConflictException>(() => b.CommitChanges());

        var conflict = Assert.Single(error.Conflicts);
        Assert.Same(inB, conflict.Object);
        Assert.Equal((nameof(NcInvoice.Total), SpoNestedConflictKind.Changed), (conflict.PropertyName, conflict.Kind));
        Assert.Contains("NcInvoice.Total", error.Message);
        Assert.DoesNotContain("777001", error.Message);
        Assert.Equal(5, invoice.Total);
        Assert.Equal(777001, inB.Total); // the child keeps its changes
        Assert.True(b.IsModified);
        // The same child commits again with the same conflict: nothing was taken as seen.
        Assert.Equal(nameof(NcInvoice.Total), OneConflict(b).PropertyName);
    }

    [ConformanceFact]
    public void AValueAChildSetBackDoesNotChangeTheParentsObjectButStillCountsAsAWrite()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        var line = Assert.Single(invoice.Lines);
        using var child = parent.CreateNestedObjectSpace();
        using var other = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        var lineCopy = child.GetObject(line);
        var late = other.GetObject(invoice);
        (copy.Total, lineCopy.Invoice) = (5, child.GetObject(Get(parent, data.Second)));
        (copy.Total, lineCopy.Invoice) = (1, copy);

        child.CommitChanges();

        Assert.Equal(SpoPendingIntent.None, parent.GetPendingIntent(invoice));
        Assert.Equal(SpoPendingIntent.None, parent.GetPendingIntent(line));
        Assert.False(parent.IsModified);
        // For another child the merge is a write of the field, as before.
        late.Total = 7;
        Assert.Equal(nameof(NcInvoice.Total), OneConflict(other).PropertyName);
    }

    [ConformanceFact]
    public void AChildsOwnMergeIsNoConflictNextTime()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);

        copy.Total = 2;
        child.CommitChanges();
        copy.Total = 3;
        child.CommitChanges();
        child.Delete(copy);
        child.CommitChanges();

        Assert.Equal(3, invoice.Total);
        Assert.True(parent.IsObjectToDelete(invoice));
    }

    [ConformanceFact]
    public void AFieldTheChildHasNotSeenStaysAConflictAfterItsCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        invoice.Note = "parent"; // the copy still holds the old note
        copy.Total = 2;
        child.CommitChanges();

        copy.Note = "child";

        Assert.Equal(nameof(NcInvoice.Note), OneConflict(child).PropertyName);
        Assert.Equal("parent", invoice.Note);
    }

    [ConformanceFact]
    public void ADeleteConflictsWithAChangeMadeMeanwhile()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var deleting = parent.CreateNestedObjectSpace();
        using var changing = parent.CreateNestedObjectSpace();
        var doomed = deleting.GetObject(invoice);
        changing.GetObject(invoice).Total = 5;
        deleting.Delete(doomed);
        changing.CommitChanges();

        var conflict = OneConflict(deleting);

        Assert.Same(doomed, conflict.Object);
        Assert.Equal(((string?)null, SpoNestedConflictKind.ChangedBeforeDelete), (conflict.PropertyName, conflict.Kind));
        Assert.False(parent.IsObjectToDelete(invoice));
    }

    [ConformanceFact]
    public void AChangeConflictsWithADeleteMadeMeanwhile()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var deleting = parent.CreateNestedObjectSpace();
        using var changing = parent.CreateNestedObjectSpace();
        deleting.Delete(deleting.GetObject(invoice));
        var copy = changing.GetObject(invoice);
        copy.Total = 5;
        deleting.CommitChanges();

        var conflict = OneConflict(changing);

        Assert.Same(copy, conflict.Object);
        Assert.Equal(SpoNestedConflictKind.Deleted, conflict.Kind);
        Assert.Equal(1, invoice.Total);
        Assert.True(parent.IsObjectToDelete(invoice));
    }

    [ConformanceFact]
    public void WhatTheChildChangedGoesUpWithASoftDelete()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        copy.Note = "why";
        child.Delete(copy);

        child.CommitChanges();

        Assert.Equal("why", invoice.Note);
        Assert.True(parent.IsObjectToDelete(invoice));
        parent.CommitChanges();
        using var reader = Open(model);
        var stored = reader.Query<NcInvoice>().IncludeDeleted().ToList().Single(i => i.Id == data.First);
        Assert.Equal(("why", true), (stored.Note, stored.IsDeleted));
    }

    [ConformanceFact]
    public void ADeleteOfAnObjectAnotherChildDeletedTooIsNoConflict()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var a = parent.CreateNestedObjectSpace();
        using var b = parent.CreateNestedObjectSpace();
        a.Delete(a.GetObject(invoice));
        b.Delete(b.GetObject(invoice));

        a.CommitChanges();
        b.CommitChanges();

        Assert.True(parent.IsObjectToDelete(invoice));
        Assert.Empty(b.ModifiedObjects);
    }

    [ConformanceFact]
    public void AConflictOnOneObjectMergesNothingOfTheOthersAndReportsEveryProblem()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        var second = Get(parent, data.Second);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(first).Total = 10;
        var copy = child.GetObject(second);
        (copy.Total, copy.Note) = (20, "child");
        var created = child.CreateObject<NcInvoice>();
        created.Number = "new";
        second.Total = 2;
        second.Note = "parent";

        var error = Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());

        Assert.Equal([nameof(NcInvoice.Note), nameof(NcInvoice.Total)], error.Conflicts.Select(c => c.PropertyName).Order());
        Assert.All(error.Conflicts, c => Assert.Same(copy, c.Object));
        Assert.Equal((1, 2), (first.Total, second.Total));
        Assert.False(parent.IsModifiedObject(first));
        Assert.Same(second, Assert.Single(parent.ModifiedObjects)); // the new object did not arrive either
        Assert.Equal(3, child.ModifiedObjects.Count);
        Assert.True(child.IsNewObject(created));
    }

    [ConformanceFact]
    public void ANewObjectBecomesOneNewObjectOfTheParentWithoutASecondAfterConstruction()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var created = child.CreateObject<NcInvoice>();
        (created.Number, created.Total) = ("N-1", 4);

        child.CommitChanges();

        var inParent = Assert.IsType<NcInvoice>(Assert.Single(parent.ModifiedObjects));
        Assert.NotSame(created, inParent);
        Assert.True(parent.IsNewObject(inParent));
        Assert.Equal((created.Id, "N-1", 4), (inParent.Id, inParent.Number, inParent.Total));
        Assert.Same(inParent, parent.GetObject(created));
        Assert.Same(created, child.GetObject(inParent));
        Assert.Same(created, child.GetObjectByKey<NcInvoice>(created.Id));
        Assert.False(child.IsModified);
        Assert.False(child.IsNewObject(created));
        Assert.Single(NcScript.Trace, line => line == "constructed");
        // The Id of the child's object is fixed from here on.
        var error = Assert.Throws<SpoObjectStateException>(() => created.ChangeId(Guid.CreateVersion7()));
        Assert.Equal(SpoObjectStateException.IdCommitted, error.Code);

        parent.CommitChanges();

        using var reader = Open(model);
        var stored = Assert.Single(reader.Query<NcInvoice>().ToList());
        Assert.Equal((created.Id, "N-1", 4), (stored.Id, stored.Number, stored.Total));
    }

    [ConformanceFact]
    public void TheChildsLaterChangesOfANewObjectGoIntoTheParentsNewObject()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var created = child.CreateObject<NcInvoice>();
        created.Number = "N-1";
        child.CommitChanges();
        var inParent = parent.GetObject(created);

        created.Total = 8;
        child.CommitChanges();
        Assert.Equal(8, inParent.Total);

        child.Delete(created);
        child.CommitChanges();

        Assert.Empty(parent.ModifiedObjects); // a new object of the parent is untracked
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(0, reader.Query<NcInvoice>().Count());
    }

    [ConformanceFact]
    public void ANewObjectOfTheParentHasACopyInTheChildAndTakesItsChanges()
    {
        var model = Model();
        using var parent = Open(model);
        var created = parent.CreateObject<NcInvoice>();
        created.Number = "P-1";
        var line = parent.CreateObject<NcLine>();
        line.Invoice = created;
        using var child = parent.CreateNestedObjectSpace();

        var copy = child.GetObject(created);

        Assert.NotSame(created, copy);
        Assert.Same(copy, child.GetObject(created));
        Assert.Same(copy, child.GetObjectByKey<NcInvoice>(created.Id));
        Assert.Same(copy, child.GetObject(line).Invoice);
        Assert.False(child.IsModified);
        Assert.DoesNotContain(child.Query<NcInvoice>().ToList(), i => i.Id == created.Id); // never a query result
        Assert.Equal(SpoObjectStateException.IdLinked, Assert.Throws<SpoObjectStateException>(() => created.ChangeId(Guid.CreateVersion7())).Code);
        copy.Total = 9;
        child.CommitChanges();

        Assert.Equal(9, created.Total);
        Assert.True(parent.IsNewObject(created));
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(9, Get(reader, created.Id).Total);
    }

    [ConformanceFact]
    public void ANewObjectTheParentDeletedAgainIsADeletionForTheChild()
    {
        var model = Model();
        using var parent = Open(model);
        var created = parent.CreateObject<NcInvoice>();
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(created).Total = 9;
        parent.Delete(created);

        Assert.Equal(SpoNestedConflictKind.Deleted, OneConflict(child).Kind);
    }

    [ConformanceFact]
    public void AHookThatCreatesAnObjectAndSkipsANestedCommitCreatesItOnce()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        child.CreateObject<NcInvoice>().Number = "audit";

        child.CommitChanges();
        Assert.Single(parent.ModifiedObjects);
        parent.CommitChanges();

        using var reader = Open(model);
        Assert.Equal(1, reader.Query<NcAudit>().Count());
        Assert.Equal(1, reader.Query<NcInvoice>().Count());
    }

    [ConformanceFact]
    public void TheHooksRunInTheChildAsANestedCommitAndAgainAtTheRoot()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(Get(parent, data.First)).Total = 5;
        child.Delete(child.GetObject(Get(parent, data.Second)));
        var saving = new List<bool>();
        var childCommitted = 0;
        child.ObjectSaving += (sender, _) => saving.Add(((ISpoObjectSpace)sender!).IsNested);
        child.Committed += (_, _) => childCommitted++;

        child.CommitChanges();

        Assert.Equal(["deleting:A-2:True", "saving:A-1:True"], NcScript.Trace.Order());
        Assert.Equal([true], saving);
        Assert.Equal(0, childCommitted); // nothing behind a commit runs in a child
        NcScript.Trace.Clear();

        parent.CommitChanges();

        Assert.Contains("deleting:A-2:False", NcScript.Trace);
        Assert.Contains("saving:A-1:False", NcScript.Trace);
        Assert.Contains("saved:A-1", NcScript.Trace);
        Assert.DoesNotContain(NcScript.Trace, line => line.EndsWith(":True", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void ARejectionInTheChildMergesNothing()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(invoice).Total = 5;
        child.CreateObject<NcLine>().Name = "new";
        var failed = 0;
        child.CommitFailed += (_, _) => failed++;
        NcScript.Reject = true;

        var error = Assert.Throws<SpoCommitRejectedException>(() => child.CommitChanges());

        Assert.Equal("NOT-HERE", Assert.Single(error.Rejections).Code);
        Assert.Equal(1, invoice.Total);
        Assert.False(parent.IsModified);
        Assert.Equal(1, failed);
        NcScript.Reject = false;
        child.CommitChanges(); // the child kept everything
        Assert.Equal(5, invoice.Total);
        Assert.Equal(2, parent.ModifiedObjects.Count);
    }

    [ConformanceFact]
    public void TheParentRaisesItsEventsAndAThrowingNestedCommittingHandlerMergesNothing()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var invoice = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(invoice);
        copy.Total = 5;
        var created = child.CreateObject<NcLine>();
        var changed = new List<string>();
        var modified = 0;
        parent.ObjectChanged += (_, e) => changed.Add(e.PropertyName);
        parent.ModifiedChanged += (_, _) => modified++;
        void Refuse(object? sender, SpoNestedCommittingEventArgs args)
        {
            Assert.Same(child, args.Child);
            Assert.Same(created, Assert.Single(args.Inserted));
            Assert.Same(copy, Assert.Single(args.Updated));
            Assert.Empty(args.Deleted);
            // Observe only: neither ObjectSpace may be changed from the handler.
            Assert.Equal("SPO1085", Assert.Throws<SpoObjectSpaceException>(() => parent.CreateObject<NcLine>()).Code);
            Assert.Equal("SPO1085", Assert.Throws<SpoObjectSpaceException>(() => child.CreateObject<NcLine>()).Code);
            throw new InvalidOperationException("not now");
        }
        parent.NestedCommitting += Refuse;

        Assert.Throws<InvalidOperationException>(() => child.CommitChanges());

        Assert.False(parent.IsModified);
        Assert.Empty(changed);
        Assert.Equal(0, modified);
        Assert.True(child.IsModified);
        parent.NestedCommitting -= Refuse;
        SpoNestedCommittedEventArgs? committed = null;
        parent.NestedCommitted += (_, args) => committed = args;

        child.CommitChanges();

        Assert.Contains(nameof(NcInvoice.Total), changed);
        Assert.Equal(1, modified);
        Assert.NotNull(committed);
        Assert.Same(child, committed.Child);
        Assert.Same(invoice, Assert.Single(committed.Updated));
        Assert.Same(parent.GetObject(created), Assert.Single(committed.Inserted));
        Assert.Empty(committed.Deleted);
    }

    [ConformanceFact]
    public void AHandlerThatThrowsDuringTheMergeDoesNotStopIt()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        var second = Get(parent, data.Second);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(first).Total = 5;
        child.GetObject(second).Total = 6;
        parent.ObjectChanged += (_, _) => throw new InvalidOperationException("handler");

        var error = Assert.Throws<SpoAfterCommitException>(() => child.CommitChanges());

        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.Equal((5, 6), (first.Total, second.Total));
        Assert.False(child.IsModified);
        child.CommitChanges(); // nothing is left to merge
    }

    [ConformanceFact]
    public void AChildCommitRunsNoStatement()
    {
        var statements = new List<string>();
        var model = new SpoModelBuilder().AddModule<NestedCommitModule>().Build(CommitFaultProvider.Wrap(
            NewProvider(), onQuery: q => statements.Add("query " + q.Table.Name), onBegin: () => statements.Add("begin"),
            onWrite: w => statements.Add("write " + w), onRows: (table, _) => statements.Add("rows " + table)));
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        _ = first.Lines.Count;
        using var child = parent.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();
        var copy = grand.GetObject(first);
        copy.Total = 5;
        var line = grand.CreateObject<NcLine>();
        (line.Name, line.Invoice) = ("new", copy);
        grand.Delete(grand.GetObjectByKey<NcInvoice>(data.Second)!);
        statements.Clear();

        grand.CommitChanges();
        child.CommitChanges();

        Assert.Empty(statements);
        Assert.Equal(5, first.Total);
        Assert.Equal(2, first.Lines.Count);
        Assert.Empty(statements);
    }

    [ConformanceFact]
    public void ReferencesBetweenNewObjectsPointAtTheParentsInstancesAndTheRootStoresThem()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        _ = first.Lines.Count;
        using var child = parent.CreateNestedObjectSpace();
        var line = child.CreateObject<NcLine>(); // created in front of the invoice it refers to
        var invoice = child.CreateObject<NcInvoice>();
        invoice.Number = "N-1";
        (line.Name, line.Invoice) = ("of the new", invoice);
        var moved = child.CreateObject<NcLine>();
        (moved.Name, moved.Invoice) = ("of the stored", child.GetObject(first));

        child.CommitChanges();

        var newInvoice = parent.GetObject(invoice);
        var newLine = parent.GetObject(line);
        Assert.Same(newInvoice, newLine.Invoice);
        Assert.Same(newLine, Assert.Single(newInvoice.Lines));
        Assert.Same(first, parent.GetObject(moved).Invoice);
        Assert.Contains(parent.GetObject(moved), first.Lines);
        Assert.Equal(2, first.Lines.Count);
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal("of the new", Assert.Single(Get(reader, invoice.Id).Lines).Name);
        Assert.Equal(2, Get(reader, data.First).Lines.Count);
    }

    [ConformanceFact]
    public void AReferenceTheChildChangesPointsAtTheParentsInstance()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        var second = Get(parent, data.Second);
        var line = Assert.Single(first.Lines);
        _ = second.Lines.Count;
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(line).Invoice = child.GetObject(second);

        child.CommitChanges();

        Assert.Same(second, line.Invoice);
        Assert.Empty(first.Lines);
        Assert.Same(line, Assert.Single(second.Lines));
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Single(Get(reader, data.Second).Lines);
    }

    [ConformanceFact]
    public void AReferenceToAnObjectTheParentDeletedIsAConflict()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var second = Get(parent, data.Second);
        using var child = parent.CreateNestedObjectSpace();
        var line = child.CreateObject<NcLine>();
        line.Invoice = child.GetObject(second);
        parent.Delete(second);

        var conflict = OneConflict(child);

        Assert.Same(line, conflict.Object);
        Assert.Equal((nameof(NcLine.Invoice), SpoNestedConflictKind.ReferenceDeleted), (conflict.PropertyName, conflict.Kind));
    }

    [ConformanceFact]
    public void AReferenceToANewObjectThatWasDeletedAgainIsAConflict()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var invoice = child.CreateObject<NcInvoice>();
        var line = child.CreateObject<NcLine>();
        line.Invoice = invoice;
        child.Delete(invoice);

        var conflict = OneConflict(child);

        Assert.Equal((nameof(NcLine.Invoice), SpoNestedConflictKind.ReferenceUnknown), (conflict.PropertyName, conflict.Kind));
        Assert.Empty(parent.ModifiedObjects);
    }

    [ConformanceFact]
    public void ANewObjectWithAKeyTheParentHoldsIsAConflict()
    {
        var model = Model();
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var inChild = child.CreateObject<NcCode>("k");
        parent.CreateObject<NcCode>("k");

        var conflict = OneConflict(child);

        Assert.Same(inChild, conflict.Object);
        Assert.Equal(SpoNestedConflictKind.KeyInUse, conflict.Kind);
        Assert.Single(parent.ModifiedObjects);
    }

    [ConformanceFact]
    public void AGrandchildMergesIntoTheChildAndTheChildIntoTheRoot()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var first = Get(root, data.First);
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();
        grand.GetObject(first).Total = 5; // the child holds nothing of it
        var created = grand.CreateObject<NcLine>();
        (created.Name, created.Invoice) = ("deep", grand.GetObject(first));

        grand.CommitChanges();

        Assert.Equal(1, first.Total);
        Assert.False(root.IsModified);
        Assert.Equal(2, child.ModifiedObjects.Count);
        Assert.Equal(5, child.GetObject(first).Total);

        child.CommitChanges();

        Assert.Equal(5, first.Total);
        Assert.Equal(2, root.ModifiedObjects.Count);
        root.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(5, Get(reader, data.First).Total);
        Assert.Equal(2, Get(reader, data.First).Lines.Count);
    }

    [ConformanceFact]
    public void AGrandchildsFieldTheRootChangedMeanwhileIsAConflict()
    {
        var model = Model();
        var data = Seed(model);
        using var root = Open(model);
        var first = Get(root, data.First);
        using var child = root.CreateNestedObjectSpace();
        using var grand = child.CreateNestedObjectSpace();
        grand.GetObject(first).Total = 5;
        first.Total = 3;

        Assert.Equal(nameof(NcInvoice.Total), OneConflict(grand).PropertyName);
        Assert.False(child.IsModified);
    }

    [ConformanceFact]
    public void ARowOnlyTheChildReadReachesTheParentWithTheVersionTheChildRead()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        Get(child, data.First).Total = 5;
        child.CommitChanges();
        var inParent = Assert.IsType<NcInvoice>(Assert.Single(parent.ModifiedObjects));
        Assert.Equal(1, parent.GetOriginalValue(inParent, nameof(NcInvoice.Total)));
        using (var other = Open(model))
        {
            Get(other, data.First).Note = "meanwhile";
            other.CommitChanges();
        }

        Assert.Throws<SpoConcurrencyException>(() => parent.CommitChanges()); // the row the child read is not the row any more
    }

    [ConformanceFact]
    public void ARowTheParentReadWithAnotherValueIsAConflict()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        Get(child, data.First).Total = 5;
        using (var other = Open(model))
        {
            Get(other, data.First).Total = 3;
            other.CommitChanges();
        }
        var inParent = Get(parent, data.First); // loaded for itself, behind the other commit

        Assert.Equal(nameof(NcInvoice.Total), OneConflict(child).PropertyName);
        Assert.Equal(3, inParent.Total);
    }

    [ConformanceFact]
    public void FailedRootWriteKeepsTheMergedChangesAndAnOpenSiblingCanStillMerge()
    {
        if (_remote)
            return; // the fault hook belongs to the local provider

        var injectFailure = false;
        var writes = 0;
        var failure = new InvalidOperationException("The second write failed.");
        using var model = new SpoModelBuilder().AddModule<NestedCommitModule>().Build(CommitFaultProvider.Wrap(
            NewProvider(), onWrite: _ =>
            {
                if (injectFailure && ++writes == 2)
                    throw failure;
            }));
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        var second = Get(parent, data.Second);
        using var child = parent.CreateNestedObjectSpace();
        using var sibling = parent.CreateNestedObjectSpace();
        child.GetObject(first).Total = 5;
        child.GetObject(second).Total = 6;
        sibling.GetObject(first).Note = "sibling";
        child.CommitChanges();

        injectFailure = true;
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(parent.CommitChanges));
        injectFailure = false;

        Assert.Equal(2, writes);
        Assert.True(parent.IsModified);
        Assert.False(child.IsModified);
        Assert.True(sibling.IsModified);
        Assert.Equal((5, 6), (first.Total, second.Total));
        using (var read = Open(model))
            Assert.Equal((1, 1), (Get(read, data.First).Total, Get(read, data.Second).Total));

        sibling.CommitChanges();
        parent.CommitChanges();

        using var check = Open(model);
        Assert.Equal((5, "sibling"), (Get(check, data.First).Total, Get(check, data.First).Note));
        Assert.Equal(6, Get(check, data.Second).Total);
    }

    [ConformanceFact]
    public void ChildRollbackDiscardsPendingRestoreAndPurge()
    {
        if (_remote)
            return; // a remote ObjectSpace refuses Purge

        using var model = Model();
        var data = Seed(model);
        using (var seed = Open(model))
        {
            seed.Delete(Get(seed, data.First));
            seed.Delete(Get(seed, data.Second));
            seed.CommitChanges();
        }

        using var parent = Open(model);
        var deleted = parent.Query<NcInvoice>().IncludeDeleted().OrderBy(invoice => invoice.Number).ToList();
        using var child = parent.CreateNestedObjectSpace();
        var restore = child.GetObject(deleted[0]);
        var purge = child.GetObject(deleted[1]);
        child.Restore(restore);
        child.Purge(purge);
        Assert.True(child.IsModified);
        Assert.True(child.IsObjectToDelete(purge));

        child.Rollback();

        Assert.False(child.IsModified);
        Assert.False(child.IsObjectToDelete(purge));
        Assert.True(restore.IsDeleted);
        Assert.True(purge.IsDeleted);
        Assert.False(parent.IsModified);
        Assert.Empty(child.CommitChanges().Restored);
        Assert.Empty(parent.CommitChanges().Purged);
        using var check = Open(model);
        Assert.Equal(2, check.Query<NcInvoice>().IncludeDeleted().Count());
        Assert.Empty(check.Query<NcInvoice>());
    }

    [ConformanceFact]
    public void RestoreAndPurgeMarksMoveUp()
    {
        if (_remote)
            return; // a remote ObjectSpace refuses Purge
        var model = Model();
        var data = Seed(model);
        using (var seed = Open(model))
        {
            seed.Delete(Get(seed, data.First));
            seed.Delete(Get(seed, data.Second));
            seed.CommitChanges();
        }
        using var parent = Open(model);
        var deleted = parent.Query<NcInvoice>().IncludeDeleted().OrderBy(i => i.Number).ToList();
        using var child = parent.CreateNestedObjectSpace();
        child.Restore(child.GetObject(deleted[0]));
        child.Purge(child.GetObject(deleted[1]));

        child.CommitChanges();

        Assert.False(parent.IsObjectToDelete(deleted[0]));
        Assert.True(parent.IsObjectToDelete(deleted[1]));
        parent.CommitChanges();
        using var reader = Open(model);
        var left = Assert.Single(reader.Query<NcInvoice>().IncludeDeleted().ToList());
        Assert.Equal(("A-1", false), (left.Number, left.IsDeleted));
    }

    [ConformanceFact]
    public async Task AnAsyncCommitMergesToo()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = Get(parent, data.First);
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(first).Total = 5;

        var result = await child.CommitChangesAsync();

        Assert.True(result.IsNestedCommit);
        Assert.Same(first, Assert.Single(result.Updated));
        Assert.Equal(5, first.Total);
    }
}
