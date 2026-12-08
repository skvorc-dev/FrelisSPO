using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

#pragma warning disable SPO0047 // The detached cases need an object made with new on purpose: it belongs to no ObjectSpace.

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A customer with business methods that create children (card P1.F5c.10, D-179 (2)).</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c11")]
public partial class AnCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("AnOrder-Customer")]
    public SpoCollection<AnOrder> Orders => GetCollection<AnOrder>(nameof(Orders));

    [SpoAssociation("AnNote-Customer"), SpoAggregated] public partial SpoCollection<AnNote> Notes { get; }

    /// <summary>The business method of the example: creates the child through the accessor.</summary>
    public AnOrder? StartOrder(int number)
    {
        if (ObjectSpace is not { } space)
            return null;
        var order = space.CreateObject<AnOrder>();
        order.Number = number;
        Orders.Add(order);
        return order;
    }

    public ISpoObjectSpace? SpaceSeen => ObjectSpace;
}

/// <summary>An order that sets a default when it is created.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c12")]
public partial class AnOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoField(3), SpoAssociation("AnOrder-Customer")] public partial AnCustomer? Customer { get; set; }

    protected override void AfterConstruction() => Label = "new";
}

/// <summary>An aggregated child with a generated end.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c13")]
public partial class AnNote : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2), SpoAssociation("AnNote-Customer")] public partial AnCustomer? Customer { get; set; }
}

public sealed class AddNewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AnCustomer.SpoMetadata, AnOrder.SpoMetadata, AnNote.SpoMetadata];
}

/// <summary>
/// <c>SpoCollection&lt;T&gt;.AddNew()</c> and the protected <c>ObjectSpace</c> accessor of an object (card P1.F5c.10, D-179 (2)): a business
/// method creates a child through the owner's ObjectSpace, on a generated and a hand-written collection, local and remote.
/// </summary>
public abstract class AddNewTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<AddNewModule>().Build(NewProvider());

    private Guid SeedCustomer(SpoModel model)
    {
        using var space = Open(model);
        var customer = space.CreateObject<AnCustomer>();
        customer.Name = "Ann";
        space.CommitChanges();
        return customer.Id;
    }

    [ConformanceFact]
    public void AddNewOnAHandWrittenCollectionCreatesLinksAndSavesTheChild()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        Guid orderId;
        using (var space = Open(model))
        {
            var customer = space.GetObjectByKey<AnCustomer>(customerId)!;

            var order = customer.Orders.AddNew();

            Assert.True(space.IsNewObject(order));
            Assert.Equal("new", order.Label); // AfterConstruction ran, as for CreateObject
            Assert.Equal(7, order.Id.Version); // UUIDv7
            Assert.Same(customer, order.Customer);
            Assert.Contains(order, customer.Orders);
            order.Number = 5;
            space.CommitChanges();
            orderId = order.Id;
        }

        using var again = Open(model);
        var loaded = again.GetObjectByKey<AnOrder>(orderId)!;
        Assert.Equal((5, "new", customerId), (loaded.Number, loaded.Label, loaded.Customer!.Id));
        Assert.Single(loaded.Customer.Orders);
    }

    [ConformanceFact]
    public void AddNewOnAGeneratedAggregatedCollectionIsSavedAndDeletedWithItsOwner()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        Guid noteId;
        using (var space = Open(model))
        {
            var customer = space.GetObjectByKey<AnCustomer>(customerId)!;
            var note = customer.Notes.AddNew();
            note.Text = "hello";
            Assert.Same(customer, note.Customer);
            space.CommitChanges();
            noteId = note.Id;
        }

        using (var space = Open(model))
        {
            Assert.Equal("hello", space.GetObjectByKey<AnNote>(noteId)!.Text);
            space.Delete(space.GetObjectByKey<AnCustomer>(customerId)!);
            space.CommitChanges();
        }

        using var last = Open(model);
        Assert.Null(last.GetObjectByKey<AnNote>(noteId)); // the aggregated child went with its owner
    }

    [ConformanceFact]
    public void AddNewDoesNotLoadTheCollectionAndTheLoadShowsStoredRowsPlusTheNewOne()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        using (var space = Open(model))
        {
            space.GetObjectByKey<AnCustomer>(customerId)!.Orders.AddNew().Number = 1;
            space.CommitChanges();
        }

        using var again = Open(model);
        var customer = again.GetObjectByKey<AnCustomer>(customerId)!;
        var added = customer.Orders.AddNew();
        added.Number = 2;
        Assert.False(customer.Orders.IsLoaded);
        Assert.Equal([1, 2], customer.Orders.Select(o => o.Number).Order().ToArray());
        Assert.Contains(added, customer.Orders);
    }

    [ConformanceFact]
    public void AddNewOnAnOwnerWithoutAnObjectSpaceIsRefusedAndCreatesNothing()
    {
        var detached = new AnCustomer();

        var error = Assert.Throws<SpoObjectStateException>(() => detached.Orders.AddNew());

        Assert.Equal(SpoObjectStateException.NoObjectSpaceToCreate, error.Code);
        Assert.Equal("SPO1193", error.Code);
        Assert.Equal(nameof(AnCustomer), error.Entity);
        Assert.Empty(detached.Orders);
        Assert.Equal("SPO1193", Assert.Throws<SpoObjectStateException>(() => detached.Notes.AddNew()).Code);
    }

    [ConformanceFact]
    public void AddNewOnAReadOnlyOwnerIsRefusedAsReadOnly()
    {
        var model = Model();
        SeedCustomer(model);
        using var space = Open(model);
        var readOnly = space.Query<AnCustomer>().ReadOnly().ToList().Single();

        Assert.Equal(SpoObjectStateException.ReadOnly, Assert.Throws<SpoObjectStateException>(() => readOnly.Orders.AddNew()).Code);
    }

    [ConformanceFact]
    public void TheAccessorIsNullForADetachedAndAReadOnlyObjectAndIsTheOwningSpaceOtherwise()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        using var space = Open(model);

        Assert.Null(new AnCustomer().SpaceSeen);
        Assert.Null(new AnCustomer().StartOrder(1));
        Assert.Null(space.Query<AnCustomer>().ReadOnly().ToList().Single().SpaceSeen);
        var loaded = space.GetObjectByKey<AnCustomer>(customerId)!;
        Assert.Same(space, loaded.SpaceSeen);
        Assert.Same(space, space.CreateObject<AnCustomer>().SpaceSeen);
    }

    [ConformanceFact]
    public void ABusinessMethodCreatesAChildThroughTheAccessorAndItIsSaved()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        Guid orderId;
        using (var space = Open(model))
        {
            var customer = space.GetObjectByKey<AnCustomer>(customerId)!;
            var order = customer.StartOrder(9)!;
            Assert.Same(customer, order.Customer);
            Assert.Equal("new", order.Label);
            space.CommitChanges();
            orderId = order.Id;
        }

        using var again = Open(model);
        Assert.Equal(9, again.GetObjectByKey<AnOrder>(orderId)!.Number);
    }

    [ConformanceFact]
    public void ANestedObjectSpaceCreatesTheChildInItselfAndTheParentSeesNothing()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        using var parent = Open(model);
        var customer = parent.GetObjectByKey<AnCustomer>(customerId)!;
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(customer);

        Assert.Same(child, copy.SpaceSeen);
        var order = copy.Orders.AddNew();
        var started = copy.StartOrder(3)!;

        Assert.True(child.IsNewObject(order));
        Assert.Same(copy, order.Customer);
        Assert.Contains(started, copy.Orders);
        Assert.False(parent.IsModified);
        Assert.Same(parent, customer.SpaceSeen);
    }

    [ConformanceFact]
    public void ADisposedObjectSpaceRefusesAddNew()
    {
        var model = Model();
        var customerId = SeedCustomer(model);
        var space = Open(model);
        var customer = space.GetObjectByKey<AnCustomer>(customerId)!;
        space.Dispose();

        Assert.ThrowsAny<Exception>(() => customer.Orders.AddNew());
    }
}
