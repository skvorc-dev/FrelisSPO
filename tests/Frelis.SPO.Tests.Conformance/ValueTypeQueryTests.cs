using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Queries on complex value types (card P1.F2b.12, D-131): a member is its column in filter, sort, group and projection, a whole value
/// compares all its members, a null value is all member columns null, and hostile text in a member stays a parameter.
/// </summary>
public abstract class ValueTypeQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly VtAddress Zagreb = new("1 Main St", "Zagreb", "gate");
    private static readonly VtAddress Split = new("2 Side St", "Split", null);
    private static readonly VtAddress Hill = new("3 Hill Rd", "Zagreb", null);

    private SpoModel Model() => new SpoModelBuilder().AddModule<ValueTypeModule>().Build(NewProvider());

    // Names a, b, c, d: a ships to Zagreb and bills nobody; b ships to Split and bills Split; c ships to Hill (Zagreb); d has a hostile address.
    private void Seed(VtAddress? hostile = null)
    {
        using var space = Open(Model());
        foreach (var (name, ship, bill, place) in new (string, VtAddress, VtAddress?, VtGeo?)[]
        {
            ("a", Zagreb, null, null),
            ("b", Split, new VtAddress("9 Bill St", "Split", "x"), new VtGeo { Lat = 1.5, Lon = 2.5 }),
            ("c", Hill, null, new VtGeo { Lat = 3, Lon = 4 }),
            ("d", hostile ?? new VtAddress("1 Main St", "Rijeka", null), null, null),
        })
        {
            var customer = space.CreateObject<VtCustomer>();
            (customer.Name, customer.ShipTo, customer.BillTo, customer.Place) = (name, ship, bill, place);
        }
        space.CommitChanges();
    }

    private static string[] Names(IQueryable<VtCustomer> query) => [.. query.OrderBy(c => c.Name).Select(c => c.Name)];

    [ConformanceFact]
    public void AMemberFiltersSortsAndComparesLikeItsColumn()
    {
        Seed();
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>();

        Assert.Equal(["a", "c"], Names(customers.Where(c => c.ShipTo.City == "Zagreb")));
        Assert.Equal(["b", "c", "d"], Names(customers.Where(c => c.ShipTo.City != "Zagreb" || c.ShipTo.Street == "3 Hill Rd")));
        Assert.Equal(["a", "d"], Names(customers.Where(c => c.ShipTo.Street.StartsWith("1 Main"))));
        Assert.Equal(["a", "b"], Names(customers.Where(c => c.ShipTo.Note != null && c.ShipTo.Note == "gate" || c.BillTo!.Value.City == "Split")));
    }

    [ConformanceFact]
    public void AMemberIsSortedByItsColumn()
    {
        Seed();
        using var space = Open(Model());

        Assert.Equal(["Rijeka", "Split", "Zagreb", "Zagreb"], space.Query<VtCustomer>().OrderBy(c => c.ShipTo.City).ThenBy(c => c.Name).Select(c => c.ShipTo.City).ToArray());
        Assert.Equal(["Zagreb", "Zagreb", "Split", "Rijeka"], space.Query<VtCustomer>().OrderByDescending(c => c.ShipTo.City).ThenBy(c => c.Name).Select(c => c.ShipTo.City).ToArray());
    }

    [ConformanceFact]
    public void AMemberOfANullableValueIsNullWhenTheValueIsNull()
    {
        Seed();
        using var space = Open(Model());

        Assert.Equal(["b"], Names(space.Query<VtCustomer>().Where(c => c.BillTo!.Value.City == "Split")));
        Assert.Equal(["b", "c"], Names(space.Query<VtCustomer>().Where(c => c.Place!.Lat > 1)));
    }

    [ConformanceFact]
    public void AFilterNamesAMemberInEveryInputForm()
    {
        Seed();
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>();

        var filter = SpoFilter.FromLambda<VtCustomer>(c => c.ShipTo.City == "Zagreb" && c.ShipTo.Street != "3 Hill Rd");
        Assert.Equal(["a"], Names(customers.Where(filter)));
        Assert.Equal(["a"], Names(customers.Where(SpoFilter.Parse<VtCustomer>("ShipTo.City eq 'Zagreb' and ShipTo.Street ne '3 Hill Rd'"))));
        Assert.Equal(["a"], Names(customers.Where(SpoFilter.FromJson<VtCustomer>(filter.ToJson()))));
        Assert.Equal(["c"], Names(customers.Where(SpoFilter.Parse<VtCustomer>("ShipTo.City eq ? and ShipTo.Note eq null", ["Zagreb"]))));
        Assert.Equal(["Rijeka", "Split", "Zagreb", "Zagreb"], customers.OrderBy("ShipTo.City, Name").Select(c => c.ShipTo.City).ToArray());
        Assert.Equal("a", space.FindObject<VtCustomer>(SpoFilter.Parse<VtCustomer>("ShipTo.City eq 'Zagreb' and ShipTo.Street eq '1 Main St'"))?.Name);
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<VtCustomer>("ShipTo.Length eq 1"));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<VtCustomer>("ShipTo.City.Length eq 1"));
    }

    [ConformanceFact]
    public void AWholeValueComparesAllItsMembers()
    {
        Seed();
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>();
        var zagreb = new VtAddress("1 Main St", "Zagreb", "gate");

        Assert.Equal(["a"], Names(customers.Where(c => c.ShipTo == zagreb)));
        Assert.Equal(["b", "c", "d"], Names(customers.Where(c => c.ShipTo != zagreb)));
        // A member that is null in the value matches a null column, never a missing row.
        Assert.Equal(["c"], Names(customers.Where(c => c.ShipTo == new VtAddress("3 Hill Rd", "Zagreb", null))));
        Assert.Equal(["b"], Names(customers.Where(c => c.BillTo == new VtAddress("9 Bill St", "Split", "x"))));
        Assert.Equal(["a", "b", "c", "d"], Names(customers.Where(c => c.ShipTo == zagreb || c.ShipTo != zagreb)));
    }

    [ConformanceFact]
    public void ANullTestLooksAtAllMemberColumns()
    {
        Seed();
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>();

        Assert.Equal(["a", "c", "d"], Names(customers.Where(c => c.BillTo == null)));
        Assert.Equal(["b"], Names(customers.Where(c => c.BillTo != null)));
        Assert.Equal(["b"], Names(customers.Where(c => c.BillTo.HasValue)));
        Assert.Equal(["a", "d"], Names(customers.Where(c => c.Place == null)));
        Assert.Equal(["b", "c"], Names(customers.Where(c => c.Place != null)));
    }

    [ConformanceFact]
    public void GroupingByAMemberGroupsByItsColumn()
    {
        Seed();
        using var space = Open(Model());

        var groups = space.Query<VtCustomer>().GroupBy(c => c.ShipTo.City).Select(g => new { City = g.Key, Count = g.Count() }).OrderBy(g => g.City).ToList();

        Assert.Equal([("Rijeka", 1), ("Split", 1), ("Zagreb", 2)], groups.Select(g => (g.City, g.Count)));
    }

    [ConformanceFact]
    public void AMemberAndAWholeValueAreProjected()
    {
        Seed();
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>().OrderBy(c => c.Name);

        Assert.Equal(["Zagreb", "Split", "Zagreb", "Rijeka"], customers.Select(c => c.ShipTo.City).ToArray());
        Assert.Equal([Zagreb, Split, Hill, new VtAddress("1 Main St", "Rijeka", null)], customers.Select(c => c.ShipTo).ToArray());
        Assert.Equal([null, new VtAddress("9 Bill St", "Split", "x"), null, null], customers.Select(c => c.BillTo).ToArray());
        Assert.Equal(new object?[] { null, new VtGeo { Lat = 1.5, Lon = 2.5 }, new VtGeo { Lat = 3, Lon = 4 }, null }, customers.Select(c => c.Place).ToArray());
        var pair = customers.Select(c => new { c.Name, c.ShipTo.Street, Bill = c.BillTo!.Value.Note }).ToList();
        Assert.Equal([("a", "1 Main St", null), ("b", "2 Side St", "x"), ("c", "3 Hill Rd", null), ("d", "1 Main St", null)], pair.Select(p => (p.Name, p.Street, p.Bill)));
    }

    [ConformanceFact]
    public void HostileTextInAMemberStaysAParameterInEveryPosition()
    {
        var hostile = new VtAddress("x'); DROP TABLE \"VtCustomer\"; --", "' OR '1'='1", "/* c */ 100%_\\");
        Seed(hostile);
        using var space = Open(Model());
        var customers = space.Query<VtCustomer>();

        Assert.Equal(["d"], Names(customers.Where(c => c.ShipTo.Street == hostile.Street)));
        Assert.Equal(["d"], Names(customers.Where(c => c.ShipTo == hostile)));
        // A tautology compares as text: it matches the row that holds exactly that text and no other.
        Assert.Equal(["d"], Names(customers.Where(c => c.ShipTo.City == "' OR '1'='1")));
        Assert.Empty(customers.Where(c => c.ShipTo.City == "x' OR '1'='1' --").ToList());
        // LIKE metacharacters in a pattern are matched literally.
        Assert.Equal(["d"], Names(customers.Where(c => c.ShipTo.Note!.Contains("100%_\\"))));
        Assert.Empty(customers.Where(c => c.ShipTo.Note!.StartsWith("%")).ToList());
        Assert.Empty(customers.Where(c => c.ShipTo.Street.Contains("_")).ToList());
        Assert.Equal(["d"], Names(customers.Where(c => c.ShipTo.Note!.EndsWith("_\\"))));
        Assert.Equal(4, customers.Count());
    }

    [ConformanceFact]
    public void ANulCharacterInAMemberIsStoredOrRefusedButNeverChangesTheStatement()
    {
        Seed();
        using var space = Open(Model());
        var withNul = "a\0b";

        if (NewProvider().Name == "SQLite")
            Assert.Empty(space.Query<VtCustomer>().Where(c => c.ShipTo.City == withNul).ToList());
        else
            Assert.ThrowsAny<Exception>(() => space.Query<VtCustomer>().Where(c => c.ShipTo.City == withNul).ToList());
    }
}
