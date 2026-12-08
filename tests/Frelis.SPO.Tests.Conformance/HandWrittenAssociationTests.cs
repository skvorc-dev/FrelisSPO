using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A customer whose collection is written by hand next to a generated one (card P1.F5c.9).</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c01")]
public partial class HwCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("HwOrder-Customer")]
    public SpoCollection<HwOrder> Orders => GetCollection<HwOrder>(nameof(Orders));

    [SpoAssociation("HwNote-Customer"), SpoAggregated] public partial SpoCollection<HwNote> Notes { get; }
}

/// <summary>An order whose reference is written by hand, with a generated key view.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c02")]
public partial class HwOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("HwOrder-Customer")]
    public HwCustomer Customer
    {
        get => GetPropertyValue<HwCustomer>(nameof(Customer));
        set => SetPropertyValue(nameof(Customer), value);
    }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }
}

/// <summary>A note whose reference is generated, so one association has a generated end and a hand-written end.</summary>
[SpoEntity("8b4a5d23-6e0f-4a81-9c93-9e5f6a7b8c03")]
public partial class HwNote : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2), SpoAssociation("HwNote-Customer")] public partial HwCustomer? Customer { get; set; }
}

public sealed class HandWrittenModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HwCustomer.SpoMetadata, HwOrder.SpoMetadata, HwNote.SpoMetadata];
}

/// <summary>
/// Associations written by hand with <c>GetCollection</c>, <c>GetPropertyValue</c> and <c>SetPropertyValue</c> (card P1.F5c.9) behave as the
/// generated partial properties do: saved, lazily loaded, strict, kept in step on both ends.
/// </summary>
public abstract class HandWrittenAssociationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(bool explicitLoading = false)
    {
        var builder = new SpoModelBuilder().AddModule<HandWrittenModule>();
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        return builder.Build(NewProvider());
    }

    private (Guid Ann, Guid FirstOrder) Seed(SpoModel model)
    {
        using var space = Open(model);
        var ann = space.CreateObject<HwCustomer>();
        ann.Name = "Ann";
        HwOrder? first = null;
        foreach (var number in new[] { 1, 2 })
        {
            var order = space.CreateObject<HwOrder>();
            order.Number = number;
            ann.Orders.Add(order); // the same change as order.Customer = ann
            first ??= order;
        }
        var note = space.CreateObject<HwNote>();
        note.Text = "n";
        ann.Notes.Add(note);
        space.CommitChanges();
        return (ann.Id, first!.Id);
    }

    [ConformanceFact]
    public void ACollectionAndAReferenceWrittenByHandAreSavedAndLoadedLazily()
    {
        var model = Model();
        var (annId, firstId) = Seed(model);
        using var space = Open(model);

        var order = space.GetObjectByKey<HwOrder>(firstId)!;
        Assert.Equal(annId, order.CustomerId); // the key reads without loading the customer
        Assert.Equal("Ann", order.Customer.Name); // the first read loads
        Assert.Equal([1, 2], order.Customer.Orders.Select(o => o.Number).Order().ToArray());
        Assert.Same(order.Customer, order.Customer.Orders.First().Customer);
        Assert.Single(order.Customer.Notes);
        Assert.Same(order.Customer, order.Customer.Notes[0].Customer); // a generated end paired with a hand-written one
    }

    [ConformanceFact]
    public void AssigningAHandWrittenReferenceMovesTheObjectBetweenTheCollectionsAndTracksTheChange()
    {
        var model = Model();
        var (annId, firstId) = Seed(model);
        using var space = Open(model);
        var ann = space.GetObjectByKey<HwCustomer>(annId)!;
        var bob = space.CreateObject<HwCustomer>();
        bob.Name = "Bob";
        var order = space.GetObjectByKey<HwOrder>(firstId)!;
        var changed = new List<string>();
        order.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        order.Customer = bob;

        Assert.Equal(["Customer"], changed);
        Assert.Contains(order, bob.Orders);
        Assert.DoesNotContain(order, ann.Orders);
        space.CommitChanges();
        using var again = Open(model);
        Assert.Equal(bob.Id, again.GetObjectByKey<HwOrder>(firstId)!.CustomerId);
    }

    [ConformanceFact]
    public void ARequiredHandWrittenReferenceRefusesNullAndRemoveFromTheCollection()
    {
        var model = Model();
        var (annId, _) = Seed(model);
        using var space = Open(model);
        var ann = space.GetObjectByKey<HwCustomer>(annId)!;
        var order = ann.Orders.First();

        Assert.Equal("SPO1108", Assert.Throws<SpoObjectStateException>(() => ann.Orders.Remove(order)).Code);
        Assert.Throws<ArgumentNullException>(() => order.Customer = null!);
    }

    [ConformanceFact]
    public void UnderExplicitLoadingAHandWrittenNavigationThrowsUntilItIsLoaded()
    {
        var model = Model(explicitLoading: true);
        var (annId, firstId) = Seed(model);
        using var space = Open(model);
        var order = space.GetObjectByKey<HwOrder>(firstId)!;
        var ann = space.GetObjectByKey<HwCustomer>(annId)!;

        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer).Code);
        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => ann.Orders.Count).Code);
        Assert.Equal(annId, order.CustomerId);
        space.Load(ann, c => c.Orders);
        Assert.Equal(2, ann.Orders.Count);
        Assert.Same(ann, order.Customer);
    }

    [ConformanceFact]
    public void IncludeLoadsAHandWrittenReferenceAndRollbackRestoresIt()
    {
        var model = Model(explicitLoading: true);
        var (annId, _) = Seed(model);
        using var space = Open(model);
        var orders = space.Query<HwOrder>().Include(o => o.Customer).ToList();
        Assert.All(orders, o => Assert.Equal("Ann", o.Customer.Name));

        var bob = space.CreateObject<HwCustomer>();
        orders[0].Customer = bob;
        space.Rollback();
        Assert.Equal(annId, orders[0].CustomerId);
    }
}
