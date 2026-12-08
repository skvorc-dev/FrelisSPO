using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoBaseClass]
public abstract partial class BcAudited : SPOBaseObject
{
    [SpoField(900001), SpoMaxLength(40)] public string? Remark { get => field; set => SetPropertyValue(nameof(Remark), ref field, value); }
}

[SpoBaseClass]
public abstract partial class BcOwned : BcAudited
{
    [SpoField(900002)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

[SpoEntity("5c8d9e21-3e4f-4a61-9b72-c3d4e5f6a701")]
public partial class BcOrder : BcOwned
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

public sealed class BaseClassModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BcOrder.SpoMetadata];
}

/// <summary>A root under two [SpoBaseClass] levels is stored and read like any entity: the shared fields are columns of its table (card P1.F2b.1b, D-84).</summary>
public abstract class BaseClassTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<BaseClassModule>().Build(NewProvider());

    [ConformanceFact]
    public void TheFieldsOfTheBaseClassesAreSavedAndReadWithTheRootsOwn()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var order = space.CreateObject<BcOrder>();
            (order.Number, order.Remark, order.Rank) = ("A-1", "first", 7);
            space.CommitChanges();
            id = order.Id;
        }

        using (var space = Open(model))
        {
            var read = space.GetObjectByKey<BcOrder>(id)!;
            Assert.Equal(("A-1", "first", 7), (read.Number, read.Remark, read.Rank));
            read.Remark = "changed"; // an update writes only the changed column, of a base class
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var again = space.Query<BcOrder>().Single(o => o.Rank == 7);
            Assert.Equal(("A-1", "changed"), (again.Number, again.Remark));
        }
    }

    [ConformanceFact]
    public void TheMetadataListsTheSharedFieldsAndTheClassIsARoot()
    {
        Assert.Null(BcOrder.SpoMetadata.Hierarchy);
        var names = BcOrder.SpoMetadata.Properties.Where(p => p.Number < 1_000_000).Select(p => p.ClrName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Number", "Rank", "Remark"], names);
    }
}
