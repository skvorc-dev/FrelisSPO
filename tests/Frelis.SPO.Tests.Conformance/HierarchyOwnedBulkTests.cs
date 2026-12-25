using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("baac0c75-62f7-4b7b-9d64-056ed2b27ef0")]
public partial class ObPaper : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A class below the base that owns a collection.</summary>
[SpoEntity("2037ac0e-34a0-47f6-8876-dddff25b3677"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class ObOrder : ObPaper
{
    [SpoAssociation("ObItem-Order"), SpoAggregated] public partial SpoCollection<ObItem> Items { get; }
}

/// <summary>A class two levels down that owns nothing of its own.</summary>
[SpoEntity("8db82188-b4de-4798-a555-1c7e1636204a"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class ObRushOrder : ObOrder
{
    [SpoField(10)] public int Priority { get => field; set => SetPropertyValue(nameof(Priority), ref field, value); }
}

/// <summary>A sibling that owns nothing.</summary>
[SpoEntity("2876b3e4-48cf-40c4-810b-ba25a1a14243"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class ObMemo : ObPaper
{
    [SpoField(20)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }
}

[SpoEntity("093a9cbb-cb33-40dc-a135-8e8e81bc6d0d")]
public partial class ObItem : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ObItem-Order")] public partial ObOrder? Order { get; set; }
}

[SpoEntity("4b76a8eb-b7a0-40bd-a12f-ca6969b32fb3")]
public partial class ObSheet : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A class below the base that owns through a reference.</summary>
[SpoEntity("0cea7101-366a-459c-9c6a-466d890c00e9"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class ObSealedSheet : ObSheet
{
    [SpoField(2), SpoAssociation("ObSealedSheet-Seal"), SpoAggregated] public partial ObSeal? Seal { get; set; }
}

[SpoEntity("3362379f-7625-40ef-bc22-1cc7aa475148")]
public partial class ObSeal : SPOBaseObject
{
    [SpoAssociation("ObSealedSheet-Seal")] public partial SpoCollection<ObSealedSheet> Sheets { get; }
}

public sealed class ObModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [ObPaper.SpoMetadata, ObOrder.SpoMetadata, ObRushOrder.SpoMetadata, ObMemo.SpoMetadata, ObItem.SpoMetadata,
            ObSheet.SpoMetadata, ObSealedSheet.SpoMetadata, ObSeal.SpoMetadata];
}

/// <summary>
/// A bulk delete or purge on a class of a hierarchy reaches the rows of the classes below it: when one of them owns objects, the call is
/// refused and nothing changes (D-137).
/// </summary>
public abstract class HierarchyOwnedBulkTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Seeded()
    {
        var model = new SpoModelBuilder().AddModule<ObModule>().Build(NewProvider());
        using var space = Open(model);
        var order = space.CreateObject<ObOrder>();
        order.Number = "O-1";
        order.Items.Add(space.CreateObject<ObItem>());
        var rush = space.CreateObject<ObRushOrder>();
        rush.Number = "O-2";
        rush.Items.Add(space.CreateObject<ObItem>());
        space.CreateObject<ObMemo>().Number = "M-1";
        var sheet = space.CreateObject<ObSealedSheet>();
        sheet.Number = "S-1";
        sheet.Seal = space.CreateObject<ObSeal>();
        space.CommitChanges();
        return model;
    }

    private (int Papers, int Items, int Sheets, int Seals) Live(SpoModel model)
    {
        using var space = Open(model);
        return (space.Query<ObPaper>().Count(), space.Query<ObItem>().Count(), space.Query<ObSheet>().Count(), space.Query<ObSeal>().Count());
    }

    private static void Refused(Func<int> call) => Assert.Equal("SPO1177", Assert.Throws<SpoObjectSpaceException>(() => call()).Code);

    [ConformanceFact]
    public void ADeleteOnAClassWithAnOwningClassBelowItIsRefusedAndTheOwnedRowsStay()
    {
        var model = Seeded();
        using var space = Open(model);

        Refused(() => space.Query<ObPaper>().ExecuteDelete());
        Refused(() => space.Query<ObPaper>().WithoutHooks().ExecuteDelete());
        Refused(() => space.Query<ObPaper>().Where(p => p.Number == "M-1").ExecuteDelete());
        Refused(() => space.Query<ObOrder>().ExecuteDelete());
        Refused(() => space.Query<ObRushOrder>().ExecuteDelete());
        Refused(() => space.Query<ObSheet>().ExecuteDelete());
        Refused(() => space.Query<ObSealedSheet>().ExecuteDelete());

        Assert.Equal((3, 2, 1, 1), Live(model));
    }

    [ConformanceFact]
    public void APurgeIsRefusedTheSameWay()
    {
        var model = Seeded();
        using (var space = Open(model))
        {
            space.Delete(space.Query<ObPaper>().Single(p => p.Number == "O-1"));
            space.CommitChanges();
        }
        using var purge = Open(model);

        Refused(() => purge.Query<ObPaper>().OnlyDeleted().ExecuteDelete(purge: true));

        Assert.Equal(1, purge.Query<ObPaper>().OnlyDeleted().Count());
        Assert.Equal(1, purge.Query<ObItem>().OnlyDeleted().Count());
    }

    [ConformanceFact]
    public void ASiblingThatOwnsNothingAndAnUpdateOfTheBaseStillRun()
    {
        var model = Seeded();
        using var space = Open(model);

        Assert.Equal(1, space.Query<ObMemo>().ExecuteDelete());
        Assert.Equal(2, space.Query<ObPaper>().ExecuteUpdate(s => s.Set(p => p.Number, "kept")));

        Assert.Equal((2, 2, 1, 1), Live(model));
    }
}
