using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f01")]
public partial class RqCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("RqOrder-Customer")] public partial SpoCollection<RqOrder> Orders { get; }
}

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f02")]
public partial class RqRegion : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("RqOrder-Region")] public partial SpoCollection<RqOrder> Orders { get; }
}

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f03")]
public partial class RqRank : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("RqOrder-Rank")] public partial SpoCollection<RqOrder> Orders { get; }
}

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f04")]
public partial class RqLedger : SPOLiteObject<long>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("RqOrder-Ledger")] public partial SpoCollection<RqOrder> Orders { get; }
}

/// <summary>An order with a reference to a target of each key type; each reference is one column.</summary>
[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f05")]
public partial class RqOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("RqOrder-Customer")] public partial RqCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    [SpoField(3), SpoAssociation("RqOrder-Region")] public partial RqRegion? Region { get; set; }

    [SpoKeyOf(nameof(Region))] public partial string? RegionCode { get; }

    [SpoField(4), SpoAssociation("RqOrder-Rank")] public partial RqRank? Rank { get; set; }

    [SpoKeyOf(nameof(Rank))] public partial int? RankId { get; }

    [SpoField(5), SpoAssociation("RqOrder-Ledger")] public partial RqLedger? Ledger { get; set; }

    [SpoKeyOf(nameof(Ledger))] public partial long? LedgerId { get; }
}

/// <summary>One-to-one: at most one passport per customer.</summary>
[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f06")]
public partial class RqPassport : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("RqPassport-Customer", Unique = true)] public partial RqCustomer Customer { get; set; }
}

public sealed class ReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RqCustomer.SpoMetadata, RqRegion.SpoMetadata, RqRank.SpoMetadata, RqLedger.SpoMetadata, RqOrder.SpoMetadata, RqPassport.SpoMetadata];
}

public sealed record RqLine(int Number, Guid CustomerId, string? Region);

public sealed record RqRegionCount(string? Region, int Orders);

/// <summary>
/// Queries over a reference (D-83, card P1.F5c.1b): <c>x.Reference == entity</c>, <c>x.Reference.Id == key</c> and <c>x.KeyProperty == key</c>
/// are one comparison on the reference's own column; nothing is joined and nothing is loaded.
/// </summary>
public abstract class ReferenceQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Hostile = "x'; DROP TABLE \"RqOrder\"; --";
    private readonly List<SpoQuery> _statements = [];

    private ISpoObjectSpace Open() =>
        // Wrap keeps the provider's timestamp precision, so the audit times are stamped as the provider stores them.
        new SpoModelBuilder().AddModule<ReferenceModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add)).OpenObjectSpace(Db);

    private sealed record Seeded(Guid Ann, Guid Bob);

    // Ann has orders 1 (north, rank 1, ledger 10) and 2 (north); Bob has order 3 (the hostile region) and 4 (no region).
    private Seeded Seed()
    {
        using var space = Open();
        var ann = space.CreateObject<RqCustomer>();
        ann.Name = "Ann";
        var bob = space.CreateObject<RqCustomer>();
        bob.Name = "Bob";
        var north = space.CreateObject<RqRegion>("north");
        north.Label = "North";
        var hostile = space.CreateObject<RqRegion>(Hostile);
        hostile.Label = "hostile";
        var rank = space.CreateObject<RqRank>(1);
        rank.Label = "first";
        var ledger = space.CreateObject<RqLedger>(10L);
        ledger.Label = "main";

        var one = space.CreateObject<RqOrder>();
        (one.Number, one.Customer, one.Region, one.Rank, one.Ledger) = (1, ann, north, rank, ledger);
        var two = space.CreateObject<RqOrder>();
        (two.Number, two.Customer, two.Region) = (2, ann, north);
        var three = space.CreateObject<RqOrder>();
        (three.Number, three.Customer, three.Region) = (3, bob, hostile);
        var four = space.CreateObject<RqOrder>();
        (four.Number, four.Customer) = (4, bob);
        space.CommitChanges();
        _statements.Clear();
        return new(ann.Id, bob.Id);
    }

    private static int[] Numbers(IEnumerable<RqOrder> orders) => [.. orders.Select(o => o.Number).Order()];

    [ConformanceFact]
    public void TheThreeFormsCompareTheSameColumnWithTheSameStatement()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        _statements.Clear();

        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.Customer == ann).ToList()));
        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.Customer.Id == data.Ann).ToList()));
        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.CustomerId == data.Ann).ToList()));

        Assert.Equal(3, _statements.Count);
        Assert.All(_statements, s => Assert.Equal("RqOrder", s.Table.Name)); // no statement on the customer table
        Assert.All(_statements, s => Assert.Null(s.Join));
        Assert.Equal(_statements[0].Where, _statements[1].Where);
        Assert.Equal(_statements[0].Where, _statements[2].Where);
        var comparison = Assert.IsType<SpoComparisonPredicate>(Assert.IsType<SpoAndPredicate>(_statements[0].Where).Left);
        Assert.Equal("Customer", comparison.Column);
        Assert.Equal(data.Ann, comparison.Value);
    }

    [ConformanceFact]
    public void TheFormsWorkOnEitherSideAndWithNotEqual()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;

        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => ann == o.Customer).ToList()));
        Assert.Equal([3, 4], Numbers(space.Query<RqOrder>().Where(o => o.Customer != ann).ToList()));
        Assert.Equal([3, 4], Numbers(space.Query<RqOrder>().Where(o => o.Customer.Id != data.Ann).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.Customer == ann && o.Number < 2).ToList()));
    }

    [ConformanceFact]
    public void EveryKeyTypeComparesThroughEachForm()
    {
        Seed();
        using var space = Open();
        var north = space.GetObjectByKey<RqRegion>("north")!;
        var rank = space.GetObjectByKey<RqRank>(1)!;
        var ledger = space.GetObjectByKey<RqLedger>(10L)!;

        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.Region == north).ToList()));
        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.Region!.Id == "north").ToList()));
        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.RegionCode == "north").ToList()));

        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.Rank == rank).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.Rank!.Id == 1).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.RankId == 1).ToList()));

        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.Ledger == ledger).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.Ledger!.Id == 10L).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.LedgerId == 10L).ToList()));
    }

    [ConformanceFact]
    public void AnEmptyReferenceIsAnIsNullCheck()
    {
        Seed();
        using var space = Open();

        Assert.Equal([4], Numbers(space.Query<RqOrder>().Where(o => o.Region == null).ToList()));
        Assert.Equal([1, 2, 3], Numbers(space.Query<RqOrder>().Where(o => o.Region != null).ToList()));
        Assert.Equal([4], Numbers(space.Query<RqOrder>().Where(o => o.RegionCode == null).ToList()));
        Assert.Equal([2, 3, 4], Numbers(space.Query<RqOrder>().Where(o => o.RankId == null).ToList()));
        Assert.Equal([1], Numbers(space.Query<RqOrder>().Where(o => o.RankId.HasValue).ToList()));

        var isNull = Assert.IsType<SpoNullCheckPredicate>(Assert.IsType<SpoAndPredicate>(_statements[0].Where).Left);
        Assert.Equal("Region", isNull.Column);
        Assert.Equal(_statements[0].Where, _statements[2].Where);
    }

    [ConformanceFact]
    public void AFieldOfTheTargetIsReadThroughAJoinInOneStatement()
    {
        Seed();
        using var space = Open();
        // Card P1.F18.2: x.Customer.Name is a column of the joined customer; the query stays one statement.
        var expected = space.Query<RqOrder>().ToList().Where(o => o.Customer.Name == "Ann").Select(o => o.Id).Order().ToList();
        _statements.Clear();

        var byName = space.Query<RqOrder>().Where(o => o.Customer.Name == "Ann").ToList().Select(o => o.Id).Order().ToList();
        Assert.Single(_statements);
        Assert.Equal(expected, byName);
        Assert.NotEmpty(byName);
        Assert.Equal(space.Query<RqOrder>().Count(), space.Query<RqOrder>().OrderBy(o => o.Customer.Name).ToList().Count);
        _ = space.Query<RqOrder>().Where(o => o.Region!.Label.StartsWith("N")).ToList();
    }

    [ConformanceFact]
    public void AnEntityIsAValueOnlyForAReferenceAndOnlyForEquality()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        object boxed = ann;

        // The compiler allows comparing object-typed sides; an entity against a column that is not a reference is refused, never sent.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RqOrder>().Where(o => (object)o.Number == boxed).ToList());
    }

    [ConformanceFact]
    public void OrderingUsesTheReferenceColumnInEachForm()
    {
        Seed();
        using var space = Open();
        _statements.Clear();

        var byKeyProperty = space.Query<RqOrder>().Where(o => o.RegionCode != null).OrderByDescending(o => o.RegionCode).ThenBy(o => o.Number).Select(o => o.Number).ToList();
        var byId = space.Query<RqOrder>().Where(o => o.RegionCode != null).OrderByDescending(o => o.Region!.Id).ThenBy(o => o.Number).Select(o => o.Number).ToList();
        var byReference = space.Query<RqOrder>().Where(o => o.RegionCode != null).OrderByDescending(o => o.Region).ThenBy(o => o.Number).Select(o => o.Number).ToList();

        Assert.Equal([3, 1, 2], byKeyProperty); // "x…" sorts after "north", ordinally
        Assert.Equal(byKeyProperty, byId);
        Assert.Equal(byKeyProperty, byReference);
        Assert.All(_statements, s => Assert.Equal("Region", s.OrderBy[0].Column));
    }

    [ConformanceFact]
    public void GroupingUsesTheReferenceColumn()
    {
        Seed();
        using var space = Open();
        _statements.Clear();

        var byKeyProperty = space.Query<RqOrder>().GroupBy(o => o.RegionCode).Select(g => new RqRegionCount(g.Key, g.Count())).ToList();
        var byId = space.Query<RqOrder>().Where(o => o.Region != null).GroupBy(o => o.Region!.Id).Select(g => new RqRegionCount(g.Key, g.Count())).ToList();

        Assert.Equal([(null, 1), ("north", 2), (Hostile, 1)], byKeyProperty.Select(c => (c.Region, c.Orders)).OrderBy(c => c.Region, StringComparer.Ordinal));
        Assert.Equal([("north", 2), (Hostile, 1)], byId.Select(c => (c.Region, c.Orders)).OrderBy(c => c.Region, StringComparer.Ordinal));
        Assert.Equal(2, _statements.Count); // one GROUP BY statement each, grouped in SQL
        Assert.All(_statements, s => Assert.Null(s.Join));
    }

    [ConformanceFact]
    public void SelectingTheKeyReadsTheColumnWithoutAJoinAndWithoutLoading()
    {
        var data = Seed();
        using var space = Open();
        _statements.Clear();

        Assert.Equal([data.Ann, data.Ann, data.Bob, data.Bob], space.Query<RqOrder>().OrderBy(o => o.Number).Select(o => o.CustomerId).ToList());
        var lines = space.Query<RqOrder>().OrderBy(o => o.Number).Select(o => new RqLine(o.Number, o.Customer.Id, o.RegionCode)).ToList();
        Assert.Equal(new RqLine(1, data.Ann, "north"), lines[0]);
        Assert.Equal(new RqLine(4, data.Bob, null), lines[3]);

        Assert.Equal(2, _statements.Count);
        Assert.All(_statements, s => Assert.Equal("RqOrder", s.Table.Name));
        Assert.All(_statements, s => Assert.Null(s.Join));
    }

    [ConformanceFact]
    public void SelectingTheReferenceItselfIsNotSupported()
    {
        Seed();
        using var space = Open();
        // The target object would have to be loaded: that is Include, not Select.
        Assert.Equal("Customer", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RqOrder>().Select(o => new { o.Number, o.Customer }).ToList()).Operator);
    }

    [ConformanceFact]
    public void FindObjectTakesAReferenceComparisonAndItsCachedPlanTakesTheNextEntity()
    {
        var data = Seed();
        using var space = Open();
        var ann = space.GetObjectByKey<RqCustomer>(data.Ann)!;
        var bob = space.GetObjectByKey<RqCustomer>(data.Bob)!;

        foreach (var (customer, expected) in new[] { (ann, new[] { 1, 2 }), (bob, [3, 4]), (ann, [1, 2]) })
        {
            var found = space.FindObject<RqOrder>(o => o.Customer == customer);
            Assert.Contains(found!.Number, expected);
            Assert.Equal(customer.Id, found.CustomerId);
        }
        Assert.Null(space.FindObject<RqOrder>(o => o.Region == null && o.Customer == ann));
    }

    [ConformanceFact]
    public void AHostileStringKeyStaysAParameterInEachForm()
    {
        Seed();
        using var space = Open();
        var hostile = space.GetObjectByKey<RqRegion>(Hostile)!;
        _statements.Clear();

        Assert.Equal([3], Numbers(space.Query<RqOrder>().Where(o => o.Region == hostile).ToList()));
        Assert.Equal([3], Numbers(space.Query<RqOrder>().Where(o => o.Region!.Id == Hostile).ToList()));
        Assert.Equal([3], Numbers(space.Query<RqOrder>().Where(o => o.RegionCode == Hostile).ToList()));
        Assert.Equal([1, 2], Numbers(space.Query<RqOrder>().Where(o => o.RegionCode != Hostile && o.RegionCode != null).ToList()));
        Assert.Empty(space.Query<RqOrder>().Where(o => o.RegionCode == "north' OR '1'='1").ToList());
        Assert.Empty(space.Query<RqOrder>().Where(o => o.RegionCode == "north'--").ToList());

        // The value travelled as data: the statement holds it as a value of the comparison, and the table is still there with its rows.
        Assert.Equal(Hostile, Assert.IsType<SpoComparisonPredicate>(Assert.IsType<SpoAndPredicate>(_statements[0].Where).Left).Value);
        Assert.Equal(4, space.Query<RqOrder>().Count());
        Assert.Contains("RqOrder", Db.TableNames());
    }
}
