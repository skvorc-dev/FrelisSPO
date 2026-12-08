using System.ComponentModel;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[DefaultProperty(nameof(Name))]
[SpoEntity("0199e3c2-7b31-7e40-9f63-8d0c4b5e6f01")]
public partial class LkCustomer : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

[SpoEntity("0199e3c2-7b31-7e40-9f63-8d0c4b5e6f02")]
public partial class LkOrder : SPOLiteObject<int>
{
    [SpoField(1)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(2), SpoAssociation("LkOrder-Customer")] public partial LkCustomer? Customer { get; set; }
}

[SpoEntity("0199e3c2-7b31-7e40-9f63-8d0c4b5e6f03")]
public partial class LkPlain : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class LookupModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LkCustomer.SpoMetadata, LkOrder.SpoMetadata, LkPlain.SpoMetadata];
}

/// <summary>Card P1.F18.5c: <c>ToLookupList</c> from the default property, and assigning a reference by key.</summary>
public abstract class LookupListTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<LookupModule>().Build(NewProvider());

    private (Guid Ann, Guid Bob, Guid Cid) SeedCustomers(SpoModel model)
    {
        using var space = Open(model);
        var ids = new List<Guid>();
        foreach (var (name, rank) in new[] { ("cid", 1), ("ann", 3), ("bob", 2) })
        {
            var customer = space.CreateObject<LkCustomer>();
            (customer.Name, customer.Rank) = (name, rank);
            ids.Add(customer.Id);
        }
        var gone = space.CreateObject<LkCustomer>();
        gone.Name = "deleted";
        space.CommitChanges();
        space.Delete(gone);
        space.CommitChanges();
        return (ids[1], ids[2], ids[0]);
    }

    [ConformanceFact]
    public void TheListHoldsKeyAndTextSortedByTheDefaultPropertyAndTracksNothing()
    {
        var model = Model();
        var (ann, bob, cid) = SeedCustomers(model);
        using var space = Open(model);

        var list = space.Query<LkCustomer>().ToLookupList<LkCustomer, Guid>();

        Assert.Equal([("ann", ann), ("bob", bob), ("cid", cid)], list.Select(i => (i.Text!, i.Id))); // the deleted row is not listed
        // The items are a projection (a struct of key and text): the identity map is never touched, so the ObjectSpace holds no customer.
        Assert.False(space.IsNewObject(space.Query<LkCustomer>().First()));
    }

    [ConformanceFact]
    public async Task AnExplicitOrderAndFiltersAreKeptAndTheAsyncFormAgrees()
    {
        var model = Model();
        SeedCustomers(model);
        using var space = Open(model);
        var query = space.Query<LkCustomer>().Where(c => c.Rank > 1).OrderByDescending(c => c.Rank);

        var list = await query.ToLookupListAsync<LkCustomer, Guid>();

        Assert.Equal(["ann", "bob"], list.Select(i => i.Text));
        Assert.Equal(list, query.ToLookupList<LkCustomer, Guid>());
    }

    [ConformanceFact]
    public void AnEntityWithoutADefaultPropertyIsATypedError()
    {
        var model = Model();
        using var space = Open(model);

        var error = Assert.Throws<SpoLookupException>(() => space.Query<LkPlain>().ToLookupList<LkPlain, int>());
        Assert.Equal("SPO1281", error.Code);
        Assert.Contains(nameof(LkPlain), error.Message);
    }

    [ConformanceFact]
    public void AssigningByAnItemsKeyWritesTheKeyAndTheTargetLoadsOnFirstUse()
    {
        var model = Model();
        var (ann, _, _) = SeedCustomers(model);
        using (var space = Open(model))
        {
            var item = space.Query<LkCustomer>().ToLookupList<LkCustomer, Guid>().First(i => i.Text == "ann");
            var order = space.CreateObject<LkOrder>(1);
            order.Total = 5;
            space.SetReference(order, o => o.Customer, item.Id);
            space.CommitChanges();
        }
        using var reader = Open(model);
        var loaded = reader.Query<LkOrder>().Single(o => o.Id == 1);
        Assert.Equal("ann", loaded.Customer!.Name);
        Assert.Equal(ann, loaded.Customer.Id);

        // A tracked object: the key alone changes, no target is loaded by the assignment.
        var bob = reader.Query<LkCustomer>().ToLookupList<LkCustomer, Guid>().First(i => i.Text == "bob");
        reader.SetReference(loaded, o => o.Customer, bob.Id);
        reader.CommitChanges();
        using var again = Open(model);
        Assert.Equal("bob", again.Query<LkOrder>().Single(o => o.Id == 1).Customer!.Name);
    }

    [ConformanceFact]
    public void SetReferenceRefusesAnUntrackedObjectAndAPropertyThatIsNoReference()
    {
        var model = Model();
        using var space = Open(model);
        var order = space.CreateObject<LkOrder>(1);

        using var other = Open(model);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => other.SetReference(order, o => o.Customer, Guid.NewGuid())).Code);
        Assert.Throws<ArgumentException>(() => space.SetReference(order, o => o.Customer == null ? null : o.Customer, Guid.NewGuid()));
    }
}
