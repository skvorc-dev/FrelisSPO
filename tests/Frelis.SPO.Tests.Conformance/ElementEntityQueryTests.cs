using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A query that compares the element itself with an entity (card P1.F5c.11, D-179 (3)): <c>r == entity</c> and <c>r != entity</c> are the key
/// column compared with the entity's key, the same statement as <c>r.Id == key</c>. The element is never null, so <c>r == null</c> is false and
/// <c>r != null</c> true. An entity of another class is SPO1013; a class of the same hierarchy compares by key.
/// </summary>
public abstract class ElementEntityQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Hostile = "x'; DROP TABLE \"RqRegion\"; --";
    private readonly List<SpoQuery> _statements = [];

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<ReferenceModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add)).OpenObjectSpace(Db);

    private void Seed()
    {
        using var space = Open();
        var north = space.CreateObject<RqRegion>("north");
        north.Label = "North";
        var hostile = space.CreateObject<RqRegion>(Hostile);
        hostile.Label = "hostile";
        space.CommitChanges();
        _statements.Clear();
    }

    [ConformanceFact]
    public void TheElementComparedWithAnEntityIsTheKeyComparison()
    {
        Seed();
        using var space = Open();
        var north = space.GetObjectByKey<RqRegion>("north")!;
        _statements.Clear();

        // The three forms are one comparison on the key column; the element itself is compared with the entity's key.
        Assert.Equal(["north"], [.. space.Query<RqRegion>().Where(r => r == north).Select(r => r.Id)]);
        Assert.Equal(["north"], [.. space.Query<RqRegion>().Where(r => r.Id == "north").Select(r => r.Id)]);
        Assert.Equal([Hostile], [.. space.Query<RqRegion>().Where(r => r.Id != "north").Select(r => r.Id)]);

        Assert.Equal(3, _statements.Count);
        Assert.All(_statements, s => Assert.Equal("RqRegion", s.Table.Name));
        Assert.All(_statements, s => Assert.Null(s.Join));
        Assert.Equal(_statements[0].Where, _statements[1].Where);
        var comparison = Assert.IsType<SpoComparisonPredicate>(_statements[0].Where);
        Assert.Equal("Id", comparison.Column);
        Assert.Equal("north", comparison.Value);
        Assert.Equal(SpoComparisonOperator.Equal, comparison.Operator);
    }

    [ConformanceFact]
    public void TheFormsWorkOnEitherSideAndWithNotEqual()
    {
        Seed();
        using var space = Open();
        var north = space.GetObjectByKey<RqRegion>("north")!;

        Assert.Equal(["north"], [.. space.Query<RqRegion>().Where(r => north == r).Select(r => r.Id)]);
        Assert.Equal([Hostile], [.. space.Query<RqRegion>().Where(r => r != north).Select(r => r.Id)]);
        Assert.Equal([Hostile], [.. space.Query<RqRegion>().Where(r => north != r).Select(r => r.Id)]);
        Assert.Equal([Hostile], [.. space.Query<RqRegion>().Where(r => r.Id != "north").Select(r => r.Id)]);
    }

    [ConformanceFact]
    public void TheElementIsNeverNull()
    {
        Seed();
        using var space = Open();

        Assert.Empty(space.Query<RqRegion>().Where(r => r == null).ToList());
        Assert.Equal(2, space.Query<RqRegion>().Where(r => r != null).Count());
        Assert.True(space.Query<RqRegion>().Any(r => r != null));
        Assert.False(space.Query<RqRegion>().Any(r => r == null));
    }

    [ConformanceFact]
    public void ACapturedNullEntityMatchesNothingAndNotEqualMatchesEveryRow()
    {
        Seed();
        using var space = Open();
        RqRegion? unit = null;

        Assert.Empty(space.Query<RqRegion>().Where(r => r == unit).ToList());
        Assert.Equal(2, space.Query<RqRegion>().Where(r => r != unit).Count());
    }

    [ConformanceFact]
    public void AnEntityOfAnotherClassIsRefused()
    {
        Seed();
        using var space = Open();
        var rank = space.CreateObject<RqRank>(1);
        var customer = space.CreateObject<RqCustomer>();

        // A class that is not the element's class nor in its hierarchy is refused, never compared by an unrelated key.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RqRegion>().Where(r => r == (object)rank).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RqRegion>().Where(r => r == (object)customer).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RqRegion>().Where(r => (object)rank == r).ToList());
    }

    [ConformanceFact]
    public void AClassOfTheSameHierarchyComparesByKey()
    {
        using var space = new SpoModelBuilder().AddModule<HierarchyQueryModule>().Build(NewProvider()).OpenObjectSpace(Db);
        var invoice = space.CreateObject<HqInvoice>();
        (invoice.Number, invoice.Total) = ("A-1", 120);
        var other = space.CreateObject<HqInvoice>();
        (other.Number, other.Total) = ("A-2", 99);
        space.CommitChanges();

        // A derived class held as its base class still compares by the key of the hierarchy.
        HqDocument doc = invoice;
        Assert.Equal(["A-1"], [.. space.Query<HqDocument>().Where(d => d == doc).Select(d => d.Number)]);
        Assert.Equal(["A-1"], [.. space.Query<HqInvoice>().Where(i => i == invoice).Select(i => i.Number)]);
        Assert.Equal(["A-2"], [.. space.Query<HqInvoice>().Where(i => i == other).Select(i => i.Number)]);
    }

    [ConformanceFact]
    public void ANewUnsavedEntityComparesByItsId()
    {
        Seed();
        using var space = Open();
        var fresh = space.CreateObject<RqRegion>("fresh");
        _statements.Clear();

        // The key is assigned at creation, so a new object compares by that Id; no saved row has it, so the query matches nothing.
        Assert.Empty(space.Query<RqRegion>().Where(r => r == fresh).ToList());
        Assert.Single(_statements);
        var comparison = Assert.IsType<SpoComparisonPredicate>(_statements[0].Where);
        Assert.Equal("Id", comparison.Column);
        Assert.Equal("fresh", comparison.Value);
    }

    [ConformanceFact]
    public void AHostileStringKeyStaysAParameter()
    {
        Seed();
        using var space = Open();
        var hostile = space.GetObjectByKey<RqRegion>(Hostile)!;
        _statements.Clear();

        Assert.Equal([Hostile], [.. space.Query<RqRegion>().Where(r => r == hostile).Select(r => r.Id)]);
        Assert.Equal(Hostile, Assert.IsType<SpoComparisonPredicate>(_statements[0].Where).Value);
        Assert.Equal(2, space.Query<RqRegion>().Count());
    }

    [ConformanceFact]
    public void TheFormWorksInWhereAnyCountAndFirst()
    {
        Seed();
        using var space = Open();
        var north = space.GetObjectByKey<RqRegion>("north")!;

        Assert.Equal(["north"], [.. space.Query<RqRegion>().Where(r => r == north).Select(r => r.Id)]);
        Assert.True(space.Query<RqRegion>().Any(r => r == north));
        Assert.Equal(1, space.Query<RqRegion>().Count(r => r == north));
        Assert.Equal("north", space.Query<RqRegion>().First(r => r == north).Id);
        Assert.Equal("north", space.Query<RqRegion>().First(r => r != null && r == north).Id);
    }

    [ConformanceFact]
    public void TheSameQueryRunTwiceWithTwoEntitiesGetsEachOnesRow()
    {
        Seed();
        using var space = Open();
        var north = space.GetObjectByKey<RqRegion>("north")!;
        var hostile = space.GetObjectByKey<RqRegion>(Hostile)!;

        // The element comparison is translated each time (its shape is not cached), so each entity's own row comes back.
        foreach (var (region, expected) in new[] { (north, "north"), (hostile, Hostile), (north, "north") })
        {
            var found = space.FindObject<RqRegion>(r => r == region);
            Assert.Equal(expected, found!.Id);
        }
        Assert.Equal("north", space.Query<RqRegion>().First(r => r == north).Id);
        Assert.Equal(Hostile, space.Query<RqRegion>().First(r => r == hostile).Id);
    }
}
