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

/// <summary>An order with lines, tags linked many-to-many, a field a context may not read and a field the server side of a save fills.</summary>
[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b01")]
public partial class WrOrder : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public string Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); } = "";
    [SpoField(4)] public string? Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }

    [SpoAssociation("WrOrder-Lines")] public partial SpoCollection<WrLine> Lines { get; }
    [SpoAssociation("WrOrder-Tags")] public partial SpoCollection<WrTag> Tags { get; }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (!save.IsNew && Stamp.Length == 0)
            Stamp = "server";
    }
}

[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b02")]
public partial class WrLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("WrOrder-Lines")] public partial WrOrder? Order { get; set; }
}

[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b03")]
public partial class WrTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("WrOrder-Tags")] public partial SpoCollection<WrOrder> Orders { get; }
}

/// <summary>A document whose number the root commit assigns.</summary>
[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b04")]
public partial class WrTicket : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential] public int? Ticket { get => field; set => SetPropertyValue(nameof(Ticket), ref field, value); }
}

/// <summary>A box that owns its parts: removing a part from its collection deletes it.</summary>
[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b05")]
public partial class WrBox : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("WrBox-Parts"), SpoAggregated] public partial SpoCollection<WrPart> Parts { get; }
}

[SpoEntity("5b8e2d7a-1c4f-4e69-b0a3-6d9f1e2c3b06")]
public partial class WrPart : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("WrBox-Parts")] public partial WrBox? Box { get; set; }
}

public sealed class NestedWiringModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [WrOrder.SpoMetadata, WrLine.SpoMetadata, WrTag.SpoMetadata, WrTicket.SpoMetadata, WrBox.SpoMetadata, WrPart.SpoMetadata];
}

/// <summary>
/// Cards P1.F5b.7: a nested and a non-persistent ObjectSpace in the steps before them (collections, many-to-many links, blocks, numbers,
/// the factory, the execution context and its seams, the commit result, server changes, lists).
/// </summary>
public abstract class NestedWiringTests : ConformanceTests
{
    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000009a1");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000009ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000009cb");

    private readonly bool _remote;
    private readonly List<string> _statements = [];

    protected NestedWiringTests(ProviderFixture fixture) : base(fixture) => _remote = fixture.IsRemote;

    private SpoModel Model(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<NestedWiringModule>();
        configure?.Invoke(builder);
        return builder.Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: query => _statements.Add("query " + query.Table.Name), onWrite: write => _statements.Add("write " + write)));
    }

    private sealed record Seeded(Guid First, Guid Second, Guid Line, Guid TagOne, Guid TagTwo, Guid Box, Guid PartOne, Guid PartTwo);

    // Order A with a line and the tag one, order B alone, a second tag, and a box with two parts.
    private Seeded Seed(SpoModel model)
    {
        using var space = Open(model);
        var first = space.CreateObject<WrOrder>();
        (first.Number, first.Total, first.Secret) = ("A", 1, "s3cret");
        var second = space.CreateObject<WrOrder>();
        (second.Number, second.Total) = ("B", 2);
        var line = space.CreateObject<WrLine>();
        (line.Name, line.Order) = ("L1", first);
        var one = space.CreateObject<WrTag>();
        one.Name = "T1";
        var two = space.CreateObject<WrTag>();
        two.Name = "T2";
        first.Tags.Add(one);
        var box = space.CreateObject<WrBox>();
        box.Name = "box";
        var (p1, p2) = (space.CreateObject<WrPart>(), space.CreateObject<WrPart>());
        (p1.Name, p1.Box, p2.Name, p2.Box) = ("P1", box, "P2", box);
        space.CommitChanges();
        _statements.Clear();
        return new(first.Id, second.Id, line.Id, one.Id, two.Id, box.Id, p1.Id, p2.Id);
    }

    private static string[] Names(IEnumerable<WrLine> lines) => [.. lines.Select(static l => l.Name).Order(StringComparer.Ordinal)];

    private static string[] Names(IEnumerable<WrTag> tags) => [.. tags.Select(static t => t.Name).Order(StringComparer.Ordinal)];

    private static string[] Names(IEnumerable<WrPart> parts) => [.. parts.Select(static p => p.Name).Order(StringComparer.Ordinal)];

    private int Queries() => _statements.Count(static s => s.StartsWith("query", StringComparison.Ordinal));

    // ---- Collections (step F5c) ----

    [ConformanceFact]
    public void ALineAddedAndALineRemovedInAChildReachTheParentsLoadedCollectionAndThenTheDatabase()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        Assert.Equal(["L1"], Names(first.Lines)); // loaded in the parent
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(first);
        var existing = Assert.Single(copy.Lines);
        var added = child.CreateObject<WrLine>();
        added.Name = "L2";
        copy.Lines.Add(added);
        copy.Lines.Remove(existing);
        Assert.Equal(["L2"], Names(copy.Lines));
        Assert.Equal(["L1"], Names(first.Lines)); // nothing before the commit

        child.CommitChanges();

        Assert.Equal(["L2"], Names(first.Lines));
        Assert.Null(parent.GetObjectByKey<WrLine>(data.Line)!.Order);
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["L2"], Names(reader.GetObjectByKey<WrOrder>(data.First)!.Lines));
        Assert.Equal(2, reader.Query<WrLine>().Count());
    }

    [ConformanceFact]
    public void APartRemovedFromAnAggregatedCollectionInAChildIsDeletedAtTheRootCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var box = parent.GetObjectByKey<WrBox>(data.Box)!;
        Assert.Equal(["P1", "P2"], Names(box.Parts));
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(box);
        copy.Parts.Remove(copy.Parts.Single(static p => p.Name == "P1"));
        Assert.Equal(["P2"], Names(copy.Parts));

        child.CommitChanges();

        Assert.Equal(["P2"], Names(box.Parts));
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["P2"], Names(reader.Query<WrPart>().ToList()));
    }

    [ConformanceFact]
    public void AManyToManyLinkAddedAndOneRemovedInAChildBecomeOneLinkRowEachAtTheRoot()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var (one, two) = (parent.GetObjectByKey<WrTag>(data.TagOne)!, parent.GetObjectByKey<WrTag>(data.TagTwo)!);
        Assert.Equal(["T1"], Names(first.Tags));
        _ = two.Orders.Count;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(first);
        copy.Tags.Add(child.GetObject(two));
        copy.Tags.Remove(copy.Tags.Single(static t => t.Name == "T1"));
        var newTag = child.CreateObject<WrTag>();
        newTag.Name = "T3";
        copy.Tags.Add(newTag);

        child.CommitChanges();

        Assert.Equal(["T2", "T3"], Names(first.Tags));
        Assert.DoesNotContain(first, one.Orders);
        Assert.Contains(first, two.Orders);
        Assert.True(parent.IsModified);
        parent.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["T2", "T3"], Names(reader.GetObjectByKey<WrOrder>(data.First)!.Tags));
        Assert.Empty(reader.GetObjectByKey<WrTag>(data.TagOne)!.Orders);
        Assert.Single(reader.GetObjectByKey<WrTag>(data.TagTwo)!.Orders);
    }

    [ConformanceFact]
    public void ChildRollbackRestoresLoadedCollectionsAndLinks()
    {
        using var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var second = parent.GetObjectByKey<WrOrder>(data.Second)!;
        Assert.Equal(["L1"], Names(first.Lines));
        Assert.Empty(second.Lines);
        Assert.Equal(["T1"], Names(first.Tags));

        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(first);
        var other = child.GetObject(second);
        var line = Assert.Single(copy.Lines);
        Assert.Empty(other.Lines);
        line.Order = other;
        copy.Tags.Remove(Assert.Single(copy.Tags));
        copy.Tags.Add(child.GetObject(parent.GetObjectByKey<WrTag>(data.TagTwo)!));
        Assert.Empty(copy.Lines);
        Assert.Equal(["L1"], Names(other.Lines));
        Assert.Equal(["T2"], Names(copy.Tags));

        child.Rollback();

        Assert.False(child.IsModified);
        Assert.False(parent.IsModified);
        Assert.Same(copy, line.Order);
        Assert.Equal(["L1"], Names(copy.Lines));
        Assert.Empty(other.Lines);
        Assert.Equal(["T1"], Names(copy.Tags));
        Assert.Equal(["L1"], Names(first.Lines));
        Assert.Empty(second.Lines);
        Assert.Equal(["T1"], Names(first.Tags));
    }

    [ConformanceFact]
    public void ALinkAChildMadeForItsNewObjectIsListedOnBothEndsInTheParent()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        Assert.Equal(["T1"], Names(first.Tags));
        using var child = parent.CreateNestedObjectSpace();
        var tag = child.CreateObject<WrTag>();
        tag.Name = "T3";
        child.GetObject(first).Tags.Add(tag);

        child.CommitChanges();

        var merged = first.Tags.Single(static t => t.Name == "T3");
        Assert.Same(first, Assert.Single(merged.Orders));
    }

    [ConformanceFact]
    public void ALineTheParentCreatedAndAChildMovedAndDeletedLeavesTheOwnersLoadedCollection()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var second = parent.GetObjectByKey<WrOrder>(data.Second)!;
        Assert.Empty(second.Lines);
        var line = parent.CreateObject<WrLine>();
        line.Name = "L2";
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(line);
        copy.Order = child.GetObject(second);
        child.Delete(copy);

        child.CommitChanges();

        Assert.Empty(second.Lines);
        Assert.False(parent.IsModified);
    }

    [ConformanceFact]
    public void AChildsManyToManyCollectionDoesNotListWhatTheChildDeletedAndCommitted()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var one = parent.GetObjectByKey<WrTag>(data.TagOne)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(first);
        Assert.Equal(["T1"], Names(copy.Tags));
        child.Delete(child.GetObject(one));

        child.CommitChanges();

        Assert.Empty(copy.Tags);
    }

    [ConformanceFact]
    public void AReferenceToAnObjectTheParentMarkedReadsNullInAChildAndIsKeptUntilItIsSet()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var line = parent.GetObjectByKey<WrLine>(data.Line)!;
        Assert.Same(first, line.Order);
        parent.Delete(first);
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(line);

        Assert.Null(copy.Order);
        Assert.Same(first, line.Order);
        copy.Name = "renamed";
        child.CommitChanges();
        Assert.Same(first, line.Order);
    }

    [ConformanceFact]
    public void TheSameLinkFromTwoChildrenIsOneChangeAndOneRow()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var two = parent.GetObjectByKey<WrTag>(data.TagTwo)!;
        using var childOne = parent.CreateNestedObjectSpace();
        using var childTwo = parent.CreateNestedObjectSpace();
        childOne.GetObject(first).Tags.Add(childOne.GetObject(two));
        childTwo.GetObject(first).Tags.Add(childTwo.GetObject(two));

        childOne.CommitChanges();
        var second = childTwo.CommitChanges();

        Assert.Equal(["T1", "T2"], Names(first.Tags));
        Assert.Single(second.LinkChanges); // what the child brought; the pair is one pending link of the parent
        parent.CommitChanges(); // one insert: a second one would break the key of the link table
        using var reader = Open(model);
        Assert.Equal(["T1", "T2"], Names(reader.GetObjectByKey<WrOrder>(data.First)!.Tags));
    }

    [ConformanceFact]
    public void ALinkToATagTheParentDeletedIsAConflictAndNothingIsMerged()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var two = parent.GetObjectByKey<WrTag>(data.TagTwo)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(first);
        copy.Tags.Add(child.GetObject(two));
        parent.Delete(two);

        var error = Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());

        var conflict = Assert.Single(error.Conflicts);
        Assert.Equal(SpoNestedConflictKind.ReferenceDeleted, conflict.Kind);
        Assert.Equal(nameof(WrTag.Orders), conflict.PropertyName); // the deleted end's side of the link
        Assert.Equal(["T1"], Names(first.Tags));
        Assert.True(child.IsModified); // the child keeps its changes
    }

    [ConformanceFact]
    public void ALinkOfAnObjectTheChildDeletesIsLeftOutAndTheRootRemovesItsLinkRows()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        Assert.Equal(["T1"], Names(first.Tags));
        using var child = parent.CreateNestedObjectSpace();
        var tag = child.GetObjectByKey<WrTag>(data.TagOne)!;
        child.GetObject(first).Tags.Add(child.GetObject(parent.GetObjectByKey<WrTag>(data.TagTwo)!));
        child.Delete(tag);

        child.CommitChanges();
        parent.CommitChanges();

        using var reader = Open(model);
        Assert.Equal(["T2"], Names(reader.GetObjectByKey<WrOrder>(data.First)!.Tags));
    }

    [ConformanceFact]
    public void ACollectionTheParentHasLoadedIsReadInTheChildWithNoStatementAndHoldsTheChildsCopies()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        Assert.Single(first.Lines);
        Assert.Single(first.Tags);
        // A line the parent added and has not committed is in its collection, so it is in the child's.
        var pending = parent.CreateObject<WrLine>();
        (pending.Name, pending.Order) = ("pending", first);
        using var child = parent.CreateNestedObjectSpace();
        _statements.Clear();

        var copy = child.GetObject(first);
        var lines = copy.Lines.ToList();
        var tags = copy.Tags.ToList();

        if (!_remote)
            Assert.Equal(0, Queries());
        Assert.Equal(["L1", "pending"], Names(lines));
        Assert.Equal(["T1"], Names(tags));
        Assert.Same(child.GetObject(parent.GetObjectByKey<WrLine>(data.Line)!), lines.Single(static l => l.Name == "L1"));
        Assert.Same(child.GetObject(pending), lines.Single(static l => l.Name == "pending"));
        Assert.NotSame(parent.GetObjectByKey<WrTag>(data.TagOne), tags[0]);
        Assert.Same(copy, lines[0].Order);
        child.CommitChanges(); // nothing changed: nothing to merge
    }

    [ConformanceFact]
    public void ACollectionTheParentHasNotLoadedIsReadThroughTheRootAndShowsTheParentsPendingChanges()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var line = parent.GetObjectByKey<WrLine>(data.Line)!;
        line.Name = "L1 edited"; // a pending change of the parent: the chain rule maps the row through its instance
        var two = parent.GetObjectByKey<WrTag>(data.TagTwo)!;
        two.Orders.Add(first); // a link the parent has not committed; first.Tags is not loaded
        using var child = parent.CreateNestedObjectSpace();
        _statements.Clear();

        var copy = child.GetObject(first);

        Assert.Equal(["L1 edited"], Names(copy.Lines));
        Assert.Equal(["T1", "T2"], Names(copy.Tags));
        if (!_remote)
            Assert.True(Queries() >= 2);
    }

    // ---- Transaction blocks, locks and numbers (steps F7, F8) ----

    [ConformanceFact]
    public void BlocksLocksAndNumberAdministrationAreTypedErrorsInAChildAndInAPreview()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        using var preview = parent.CreateNonPersistentObjectSpace();
        string[] childCodes = _remote ? [SpoObjectSpaceException.RemoteRefused] : [SpoObjectSpaceException.NestedRefused];
        string[] previewCodes = _remote ? [SpoObjectSpaceException.RemoteRefused] : [SpoObjectSpaceException.NonPersistentSpaceRefused];

        foreach (var (space, codes) in new[] { (child, childCodes), (preview, previewCodes) })
        {
            Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => { })).Code, codes);
            Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => space.GetForUpdate<WrOrder>(data.First, SpoLockMode.Exclusive)).Code, codes);
            Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => space.AcceptSuppliedNumbers()).Code, codes);
            Assert.Contains(Assert.Throws<SpoObjectSpaceException>(() => space.SetNextNumber(new SpoSeries(WrTicket.SpoMetadata.Id, 2, []), 5)).Code, codes);
        }
        Assert.DoesNotContain(_statements, static s => s.StartsWith("write", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void ANumberComesWithTheRootCommitAndAChildCreatedObjectGetsItThen()
    {
        var model = Model();
        _ = Seed(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var ticket = child.CreateObject<WrTicket>();
        ticket.Name = "T";
        _statements.Clear();

        var result = child.CommitChanges();

        Assert.Null(ticket.Ticket); // the child never assigns
        var inParent = Assert.IsType<WrTicket>(Assert.Single(result.Inserted));
        Assert.Null(inParent.Ticket);
        Assert.Empty(_statements);
        parent.CommitChanges();
        Assert.Equal(1, inParent.Ticket);
        using var reader = Open(model);
        Assert.Equal(1, Assert.Single(reader.Query<WrTicket>().ToList()).Ticket);
    }

    // ---- The factory and the execution context (steps F9, F10) ----

    [ConformanceFact]
    public void TheFactoryMakesANonPersistentObjectSpaceLinkedOrWithoutALink()
    {
        var definition = new SpoModelBuilder().AddModule<NestedWiringModule>().Define();
        using var factory = Db.CreateFactory(definition);
        using var space = factory.CreateObjectSpace();
        var order = space.CreateObject<WrOrder>();
        order.Number = "F";
        space.CommitChanges();

        using var linked = factory.CreateNonPersistentObjectSpace(space);
        Assert.True(linked.IsNonPersistent);
        Assert.Same(space.Context, linked.Context);
        Assert.Equal("F", Assert.Single(linked.Query<WrOrder>().ToList()).Number);

        using var alone = factory.CreateNonPersistentObjectSpace();
        Assert.True(alone.IsNonPersistent);
        var made = alone.CreateObject<WrOrder>();
        made.Number = "local";
        alone.CommitChanges();
        Assert.False(alone.IsModified);
        Assert.Same(made, alone.GetObjectByKey<WrOrder>(made.Id));
        Assert.Equal(SpoObjectSpaceException.NonPersistentNoLink, Assert.Throws<SpoObjectSpaceException>(() => alone.Query<WrOrder>().ToList()).Code);
        using var reader = factory.CreateObjectSpace();
        Assert.Equal(1, reader.Query<WrOrder>().Count());
    }

    [ConformanceFact]
    public void ANonPersistentObjectSpaceWithoutALinkTakesTheTenantAndCompanyOfAContext()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTenantMode().Define();
        using var factory = Db.CreateFactory(definition);
        var context = SpoExecutionContext.Create(b =>
        {
            b.TenantId = Tenant;
            b.CurrentCompanyId = CompanyA;
            b.ActiveCompanyIds.Add(CompanyB);
        });

        // The empty context does not fit a model with tenants and companies, as for a persistent ObjectSpace.
        Assert.Equal(SpoExecutionContextException.TenantMissingCode, Assert.Throws<SpoExecutionContextException>(() => factory.CreateNonPersistentObjectSpace()).Code);

        using var preview = factory.CreateNonPersistentObjectSpace(context);
        Assert.Same(context, preview.Context);
        var customer = preview.CreateObject<CmCustomer>(7);
        customer.Name = "preview";
        Assert.Equal(CompanyA, preview.GetCompanyOf(customer)); // the company is the context's current one
        preview.CommitChanges();
        Assert.False(preview.IsModified);
        Assert.Equal(CompanyA, preview.GetCompanyOf(customer));
        Assert.Equal(SpoObjectSpaceException.NonPersistentNoLink, Assert.Throws<SpoObjectSpaceException>(() => preview.Query<CmCustomer>().ToList()).Code);

        // A child and a preview of an ObjectSpace use the very same context instance, so they hold the same tenant and companies.
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTenantMode().Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, context);
        using var child = space.CreateNestedObjectSpace();
        using var linked = space.CreateNonPersistentObjectSpace();
        Assert.Same(space.Context, child.Context);
        Assert.Same(space.Context, linked.Context);
        if (!_remote)
            Assert.Same(context, child.Context); // a remote ObjectSpace holds the context the server sealed
    }

    [ConformanceFact]
    public void ANotGrantedFieldStaysNotGrantedInTheCopyAndIsNeverPartOfAMerge()
    {
        var model = Model(b => b.UseFieldAccess(new DenySecret()));
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        Assert.Throws<SpoFieldNotGrantedException>(() => first.Secret);
        using var child = parent.CreateNestedObjectSpace();
        using var preview = parent.CreateNonPersistentObjectSpace();
        var copy = child.GetObject(first);
        Assert.Throws<SpoFieldNotGrantedException>(() => copy.Secret);
        Assert.Throws<SpoFieldNotGrantedException>(() => preview.GetObject(first).Secret);

        copy.Total = 40;
        child.CommitChanges();

        Assert.Equal(40, first.Total);
        Assert.Throws<SpoFieldNotGrantedException>(() => first.Secret);
        parent.CommitChanges();
        Assert.Equal("s3cret", Convert.ToString(Db.Scalar("SELECT \"Secret\" FROM \"WrOrder\" WHERE \"Number\" = 'A'"), System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class DenySecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(WrOrder.Secret) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // ---- The commit result and server changes (step F11) ----

    [ConformanceFact]
    public void AChildCommitReturnsTheResultTheEventCarriesAndItListsTheParentsInstances()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        var second = parent.GetObjectByKey<WrOrder>(data.Second)!;
        var two = parent.GetObjectByKey<WrTag>(data.TagTwo)!;
        SpoNestedCommittedEventArgs? seen = null;
        parent.NestedCommitted += (_, args) => seen = args;
        using var child = parent.CreateNestedObjectSpace();
        child.GetObject(first).Total = 77;
        child.Delete(child.GetObject(second));
        var made = child.CreateObject<WrOrder>();
        made.Number = "C";
        child.GetObject(first).Tags.Add(child.GetObject(two));

        var result = child.CommitChanges();

        Assert.True(result.IsNestedCommit);
        Assert.False(result.IsPending);
        Assert.NotNull(seen);
        Assert.Same(result, seen!.Result);
        Assert.Same(first, Assert.Single(result.Updated));
        Assert.Same(second, Assert.Single(result.Deleted));
        Assert.Equal("C", Assert.IsType<WrOrder>(Assert.Single(result.Inserted)).Number);
        Assert.NotSame(made, result.Inserted[0]);
        var link = Assert.Single(result.LinkChanges);
        Assert.True(link.Added);
        Assert.Equal("WrOrder-Tags", link.Association);
        // The result of the root commit is its own and is not nested.
        var rootResult = parent.CommitChanges();
        Assert.False(rootResult.IsNestedCommit);
        Assert.NotSame(result, rootResult);
        Assert.Single(rootResult.Inserted);
        // A commit with nothing to merge still is a nested result, empty.
        var empty = child.CommitChanges();
        Assert.True(empty.IsNestedCommit);
        Assert.True(empty.IsEmpty);
    }

    [ConformanceFact]
    public void AServerChangeAppliedToTheParentsObjectMakesAnOpenChildThatEditedTheSameFieldConflict()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        using var editsStamp = parent.CreateNestedObjectSpace();
        using var editsNumber = parent.CreateNestedObjectSpace();
        editsStamp.GetObject(first).Stamp = "child";
        editsNumber.GetObject(first).Number = "A-child";

        first.Total = 9;
        parent.CommitChanges(); // the server side of the save fills Stamp
        Assert.Equal("server", first.Stamp);

        var conflict = Assert.Single(Assert.Throws<SpoNestedConflictException>(() => editsStamp.CommitChanges()).Conflicts);
        Assert.Equal((nameof(WrOrder.Stamp), SpoNestedConflictKind.Changed), (conflict.PropertyName, conflict.Kind));
        editsNumber.CommitChanges(); // another field of the same object merges
        Assert.Equal("A-child", first.Number);
        Assert.Equal("server", first.Stamp);
    }

    // ---- Lists (step F18) ----

    [ConformanceFact]
    public void StreamsAndCursorPagesInAChildFollowTheChainRule()
    {
        var model = Model();
        var data = Seed(model);
        using var parent = Open(model);
        var first = parent.GetObjectByKey<WrOrder>(data.First)!;
        first.Total = 55;
        parent.Delete(parent.GetObjectByKey<WrOrder>(data.Second)!);
        using var child = parent.CreateNestedObjectSpace();

        var listed = child.Query<WrOrder>().OrderBy(static o => o.Number).ToList();
        Assert.Equal(["A"], listed.Select(static o => o.Number));
        Assert.Equal(55, listed[0].Total); // a copy of the parent's pending instance
        Assert.Same(child.GetObject(first), listed[0]);

        if (_remote)
            return; // a remote ObjectSpace has no stream
        var streamed = child.Query<WrOrder>().OrderBy(static o => o.Number).AsEnumerable().ToList();
        Assert.Equal(["A"], streamed.Select(static o => o.Number));
        Assert.Same(listed[0], streamed[0]);
    }

    [ConformanceFact]
    public void AServerCollectionMadeInAChildReadsThroughTheRootsDataLayerWithTheChildsContext()
    {
        if (_remote)
            return; // a server-mode collection is local
        var definition = new SpoModelBuilder().AddModule<NestedWiringModule>().Define();
        using var factory = Db.CreateFactory(definition);
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<WrOrder>().Number = "S1";
            seed.CreateObject<WrOrder>().Number = "S2";
            seed.CommitChanges();
        }
        using var parent = factory.CreateObjectSpace();
        using var child = parent.CreateNestedObjectSpace();

        using var list = child.CreateServerCollection<WrOrder>(q => q.OrderBy(static o => o.Number), pageSize: 10);

        Assert.Equal(2, list.Count);
        Assert.Equal("S2", list[1].Number);
        var editable = child.GetObject(list[0]);
        editable.Total = 3;
        Assert.False(parent.IsModified);
    }
}
