using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed record RegionTotals(string Region, int Orders, long Counted, int Qty, long Big, double Price, int MinQty, DateTime LastDue, double AvgQty, double AvgPrice,
    int? Discount, int? MinDiscount, double? AvgDiscount);

public sealed record RegionTier(string Region, Grade Tier, int Orders);

public sealed record DiscountGroup(int? Discount, int Orders, int Qty);

public sealed record NoteTotals(string Note, int Lines, decimal Amount, decimal MinAmount, decimal MaxAmount, decimal AverageAmount, decimal? Rate, decimal? AverageRate);

public sealed class RegionCount
{
    public string Region { get; set; } = "";
    public int Orders { get; set; }
}

/// <summary>GroupBy with aggregates in one SQL statement, compared with LINQ-to-objects over the same rows (G-01, D-66).</summary>
public abstract class GroupByTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Start = new(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);

    private ISpoObjectSpace Open() => new SpoModelBuilder().AddModule<SaleModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenScaled() =>
        new SpoModelBuilder().AddModule<PricedLineModule>().UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static Sale Row(ISpoObjectSpace space, int qty, long big, double price, int? discount, int days, string region, Grade tier)
    {
        var created = space.CreateObject<Sale>();
        created.Qty = qty;
        created.Big = big;
        created.Price = price;
        created.Discount = discount;
        created.Total = qty * 1.5m;
        created.Due = Start.AddDays(days);
        created.Seen = new DateTimeOffset(Start.AddDays(days), TimeSpan.Zero);
        created.Region = region;
        created.Tier = tier;
        return created;
    }

    private static List<Sale> Rows(ISpoObjectSpace space) =>
    [
        Row(space, 3, 10, 1.5, 5, 0, "north", Grade.Low),
        Row(space, 7, 30, 4.0, 10, -1, "north", Grade.High),
        Row(space, 2, 5, 0.25, null, 3, "north", Grade.Low),
        Row(space, 4, 15, 2.0, null, 5, "north", Grade.Low),
        Row(space, 1, 20, 2.25, null, 2, "south", Grade.High),
        Row(space, 9, 50, 8.75, 2, 1, "south", Grade.Low),
        Row(space, 5, 40, 0.5, null, 4, "east", Grade.High),
        Row(space, 6, 60, 1.25, 3, 6, "west", Grade.Low),
        Row(space, 8, 80, 2.5, 3, 7, "west", Grade.High),
        Row(space, 10, 100, 5.0, null, 8, "west", Grade.High),
    ];

    // The rows the last Seeded call created: the same objects the queries return, so every expectation runs LINQ over them in memory.
    private List<Sale> _all = [];

    private ISpoObjectSpace Seeded(Func<ISpoObjectSpace, IEnumerable<Sale>>? rows = null)
    {
        var space = Open();
        _all = [.. (rows ?? Rows)(space)];
        space.CommitChanges();
        return space;
    }

    private static List<T> InOrder<T>(IEnumerable<T> rows, Func<T, string> key) => [.. rows.OrderBy(key, StringComparer.Ordinal)];

    [ConformanceFact]
    public void CountSumMinMaxAndAverageOfOneKeyMatchLinqToObjects()
    {
        using var space = Seeded();
        var all = _all;

        var expected = all.GroupBy(x => x.Region).Select(g => new RegionTotals(g.Key, g.Count(), g.LongCount(), g.Sum(x => x.Qty), g.Sum(x => x.Big), g.Sum(x => x.Price),
            g.Min(x => x.Qty), g.Max(x => x.Due), g.Average(x => x.Qty), g.Average(x => x.Price), g.Sum(x => x.Discount), g.Min(x => x.Discount), g.Average(x => x.Discount))).ToList();
        var actual = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionTotals(g.Key, g.Count(), g.LongCount(), g.Sum(x => x.Qty), g.Sum(x => x.Big), g.Sum(x => x.Price),
            g.Min(x => x.Qty), g.Max(x => x.Due), g.Average(x => x.Qty), g.Average(x => x.Price), g.Sum(x => x.Discount), g.Min(x => x.Discount), g.Average(x => x.Discount))).ToList();

        Assert.Equal(InOrder(expected, r => r.Region), InOrder(actual, r => r.Region));
    }

    [ConformanceFact]
    public void AnAllNullGroupSumsToZeroAndHasNoMinOrAverage()
    {
        using var space = Seeded();

        var east = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionTotals(g.Key, g.Count(), g.LongCount(), g.Sum(x => x.Qty), g.Sum(x => x.Big), g.Sum(x => x.Price),
            g.Min(x => x.Qty), g.Max(x => x.Due), g.Average(x => x.Qty), g.Average(x => x.Price), g.Sum(x => x.Discount), g.Min(x => x.Discount), g.Average(x => x.Discount)))
            .Where(r => r.Region == "east").Single();
        Assert.Equal(0, east.Discount);
        Assert.Null(east.MinDiscount);
        Assert.Null(east.AvgDiscount);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrderingByANullableAggregateMatchesLinqToObjects(bool descending)
    {
        using var space = Seeded();
        var inMemory = _all.GroupBy(x => x.Region);
        var query = space.Query<Sale>().GroupBy(x => x.Region);
        var expectedOrder = descending
            ? inMemory.OrderByDescending(g => g.Min(x => x.Discount))
            : inMemory.OrderBy(g => g.Min(x => x.Discount));
        var actualOrder = descending
            ? query.OrderByDescending(g => g.Min(x => x.Discount))
            : query.OrderBy(g => g.Min(x => x.Discount));

        var expected = expectedOrder.ThenBy(g => g.Key)
            .Select(g => new { g.Key, Count = g.Count(), Sum = g.Sum(x => x.Discount), Min = g.Min(x => x.Discount),
                Max = g.Max(x => x.Discount), Average = g.Average(x => x.Discount) }).ToList();
        var actual = actualOrder.ThenBy(g => g.Key)
            .Select(g => new { g.Key, Count = g.Count(), Sum = g.Sum(x => x.Discount), Min = g.Min(x => x.Discount),
                Max = g.Max(x => x.Discount), Average = g.Average(x => x.Discount) }).ToList();

        Assert.Equal(expected, actual);
        Assert.Empty(space.Query<Sale>().Where(x => x.Qty < 0).GroupBy(x => x.Region).Select(g => g.Key).ToList());
    }

    [ConformanceFact]
    public void ACompositeKeyMatchesLinqToObjects()
    {
        using var space = Seeded();
        var all = _all;

        var expected = all.GroupBy(x => new { x.Region, x.Tier }).Select(g => new RegionTier(g.Key.Region, g.Key.Tier, g.Count())).ToList();
        var actual = space.Query<Sale>().GroupBy(x => new { x.Region, x.Tier }).Select(g => new RegionTier(g.Key.Region, g.Key.Tier, g.Count())).ToList();

        Assert.Equal(expected.OrderBy(r => r.Region, StringComparer.Ordinal).ThenBy(r => r.Tier), actual.OrderBy(r => r.Region, StringComparer.Ordinal).ThenBy(r => r.Tier));
    }

    [ConformanceFact]
    public void NullKeysFormOneGroupAsInLinq()
    {
        using var space = Seeded();

        var expected = _all.GroupBy(x => x.Discount).Select(g => new DiscountGroup(g.Key, g.Count(), g.Sum(x => x.Qty))).ToList();
        var actual = space.Query<Sale>().GroupBy(x => x.Discount).Select(g => new DiscountGroup(g.Key, g.Count(), g.Sum(x => x.Qty))).ToList();

        Assert.Equal(expected.OrderBy(r => r.Discount), actual.OrderBy(r => r.Discount));
        Assert.Contains(actual, r => r.Discount is null && r.Orders == 5);
    }

    [ConformanceFact]
    public void ResultsAreTheGroupKeysWhenNoOrderIsGiven()
    {
        using var space = Seeded();

        // No ORDER BY is sent without OrderBy: the groups come in database order, so the keys are compared as sets.
        var regions = space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Key).ToList();
        Assert.Equal(["east", "north", "south", "west"], regions.Order());
        var discounts = space.Query<Sale>().GroupBy(x => x.Discount).Select(g => g.Key).ToList();
        Assert.Equal(5, discounts.Count);
        Assert.Equal([null, 2, 3, 5, 10], discounts.OrderBy(d => d)); // NULL first, as ascending order does in C# (D-61)
    }

    [ConformanceFact]
    public void AnOrderByOverTheGroupKeyGivesAscendingOrder()
    {
        using var space = Seeded();

        Assert.Equal(["east", "north", "south", "west"], space.Query<Sale>().GroupBy(x => x.Region).OrderBy(g => g.Key).Select(g => g.Key).ToList());
        Assert.Equal([null, 2, 3, 5, 10], space.Query<Sale>().GroupBy(x => x.Discount).OrderBy(g => g.Key).Select(g => g.Key).ToList());
    }

    [ConformanceFact]
    public void ObjectInitializerAndAnonymousResultsWork()
    {
        using var space = Seeded();

        var viaInitializer = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).OrderBy(r => r.Region).ToList();
        Assert.Equal(["east", "north", "south", "west"], viaInitializer.Select(r => r.Region));
        Assert.Equal([1, 4, 2, 3], viaInitializer.Select(r => r.Orders));

        var anonymous = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new { g.Key, Total = g.Sum(x => x.Qty) }).OrderByDescending(r => r.Total).ToList();
        Assert.Equal(["west", "north", "south", "east"], anonymous.Select(r => r.Key));
        Assert.Equal([24, 16, 10, 5], anonymous.Select(r => r.Total));

        var scalar = space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Sum(x => x.Qty)).OrderBy(x => x).ToList();
        Assert.Equal([5, 10, 16, 24], scalar);
    }

    [ConformanceFact]
    public void WhereBeforeTheGroupFiltersRowsAndWhereAfterItFiltersGroups()
    {
        using var space = Seeded();
        var all = _all;
        var minimum = 3;

        var expected = all.Where(x => x.Qty >= minimum).GroupBy(x => x.Region).Where(g => g.Count() > 1 && g.Sum(x => x.Qty) >= 10)
            .Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();
        var actual = space.Query<Sale>().Where(x => x.Qty >= minimum).GroupBy(x => x.Region).Where(g => g.Count() > 1 && g.Sum(x => x.Qty) >= 10)
            .Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();

        Assert.Equal(InOrder(expected, r => r.Region).Select(r => (r.Region, r.Orders)), InOrder(actual, r => r.Region).Select(r => (r.Region, r.Orders)));
        Assert.NotEmpty(actual);
    }

    [ConformanceFact]
    public void GroupFiltersOverKeysAggregatesNullsAndNegationsMatchLinq()
    {
        using var space = Seeded();
        var all = _all;

        void Same(Func<IQueryable<Sale>, IQueryable<string>> run, Func<IEnumerable<Sale>, IEnumerable<string>> expect) =>
            Assert.Equal(expect(all).OrderBy(x => x, StringComparer.Ordinal), run(space.Query<Sale>()).ToList().OrderBy(x => x, StringComparer.Ordinal));

        Same(q => q.GroupBy(x => x.Region).Where(g => g.Key == "north" || g.Key == "west").Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Key == "north" || g.Key == "west").Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => !(g.Count() == 1)).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => !(g.Count() == 1)).Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => g.Min(x => x.Discount) == null).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Min(x => x.Discount) == null).Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => g.Max(x => x.Due) > Start.AddDays(5)).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Max(x => x.Due) > Start.AddDays(5)).Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => g.Average(x => x.Qty) > 4.5 && g.Sum(x => x.Price) < 20).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Average(x => x.Qty) > 4.5 && g.Sum(x => x.Price) < 20).Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => g.Sum(x => x.Discount) > 5).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Sum(x => x.Discount) > 5).Select(g => g.Key));
        Same(q => q.GroupBy(x => x.Region).Where(g => g.Key.StartsWith("n", StringComparison.Ordinal)).Select(g => g.Key),
            q => q.GroupBy(x => x.Region).Where(g => g.Key.StartsWith("n", StringComparison.Ordinal)).Select(g => g.Key));
        Assert.Equal(all.GroupBy(x => x.Discount).Where(g => g.Key == null).Select(g => g.Count()), space.Query<Sale>().GroupBy(x => x.Discount).Where(g => g.Key == null).Select(g => g.Count()).ToList());
    }

    [ConformanceFact]
    public void FiltersAndOrderAfterTheSelectUseTheResultMembers()
    {
        using var space = Seeded();
        var all = _all;

        var expected = all.GroupBy(x => x.Region).Select(g => new { g.Key, Orders = g.Count(), Qty = g.Sum(x => x.Qty) }).Where(r => r.Qty > 10)
            .OrderByDescending(r => r.Orders).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
        var actual = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new { g.Key, Orders = g.Count(), Qty = g.Sum(x => x.Qty) }).Where(r => r.Qty > 10)
            .OrderByDescending(r => r.Orders).ThenBy(r => r.Key).ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(2, actual.Count);
    }

    [ConformanceFact]
    public void OrderByKeysAndAggregatesWithSkipAndTakeMatchLinq()
    {
        using var space = Seeded();
        var all = _all;

        var expected = all.GroupBy(x => x.Region).OrderByDescending(g => g.Sum(x => x.Qty)).ThenBy(g => g.Key, StringComparer.Ordinal).Skip(1).Take(2)
            .Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();
        var actual = space.Query<Sale>().GroupBy(x => x.Region).OrderByDescending(g => g.Sum(x => x.Qty)).ThenBy(g => g.Key).Skip(1).Take(2)
            .Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();
        Assert.Equal(expected.Select(r => (r.Region, r.Orders)), actual.Select(r => (r.Region, r.Orders)));
        Assert.Equal(["north", "south"], actual.Select(r => r.Region));

        var byAverage = space.Query<Sale>().GroupBy(x => x.Region).OrderBy(g => g.Average(x => x.Price)).Select(g => g.Key).ToList();
        Assert.Equal(all.GroupBy(x => x.Region).OrderBy(g => g.Average(x => x.Price)).Select(g => g.Key), byAverage);

        var paged = space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Key).Skip(1).Take(2).ToList();
        Assert.Equal(["north", "south"], paged);
    }

    [ConformanceFact]
    public void SoftDeletedRowsAreNotGroupedUnlessIncluded()
    {
        using var space = Seeded();
        var gone = space.Query<Sale>().First(x => x.Region == "east");
        space.Delete(gone);
        space.CommitChanges();

        Assert.DoesNotContain("east", space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Key).ToList());
        Assert.Contains("east", space.Query<Sale>().IncludeDeleted().GroupBy(x => x.Region).Select(g => g.Key).ToList());
    }

    [ConformanceFact]
    public void GroupedResultsAreNeverTrackedAndSavingWritesNothing()
    {
        using var space = Seeded();
        var results = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();
        results[0].Orders = 99;

        space.CommitChanges();
        Assert.Equal(10, space.Query<Sale>().Count());
        Assert.Equal(1, space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).OrderBy(r => r.Region).First().Orders);
    }

    [ConformanceFact]
    public void FirstSingleAnyAndCountOverGroups()
    {
        using var space = Seeded();
        var byRegion = space.Query<Sale>().GroupBy(x => x.Region);

        Assert.Equal("east", byRegion.OrderBy(g => g.Key).Select(g => g.Key).First());
        Assert.Equal("west", byRegion.OrderByDescending(g => g.Key).Select(g => g.Key).First());
        Assert.Null(byRegion.Where(g => g.Count() > 100).Select(g => g.Key).FirstOrDefault());
        Assert.Equal("west", byRegion.Where(g => g.Sum(x => x.Qty) > 20).Select(g => g.Key).Single());
        Assert.Equal(4, byRegion.Count());
        Assert.Equal(2L, byRegion.Where(g => g.Count() >= 3).LongCount());
        Assert.True(byRegion.Any());
        Assert.False(byRegion.Where(g => g.Count() > 100).Any());
        Assert.Equal(2, byRegion.Select(g => g.Key).Skip(2).Count());
        Assert.Throws<InvalidOperationException>(() => byRegion.Where(g => g.Count() > 100).Select(g => g.Key).First());
    }

    [ConformanceFact]
    public async Task AsyncTerminalsAgreeWithSync()
    {
        using var space = Seeded();
        var query = space.Query<Sale>().GroupBy(x => x.Region).Select(g => new RegionCount { Region = g.Key, Orders = g.Count() });

        var list = await query.OrderBy(r => r.Region).ToListAsync(CancellationToken.None);
        Assert.Equal(["east", "north", "south", "west"], list.Select(r => r.Region));
        Assert.Equal("east", (await query.OrderBy(r => r.Region).FirstAsync(CancellationToken.None)).Region);
        Assert.Equal(4, await space.Query<Sale>().GroupBy(x => x.Region).CountAsync(CancellationToken.None));
        Assert.True(await space.Query<Sale>().GroupBy(x => x.Region).AnyAsync(CancellationToken.None));
    }

    [ConformanceFact]
    public void HostileKeyValuesStayDataInKeysFiltersAndOrders()
    {
        var hostile = "x'; DROP TABLE \"Sale\"; -- \" OR 1=1 /*";
        using var space = Seeded(s =>
        {
            var rows = Rows(s);
            rows.Add(Row(s, 1, 1, 1.0, 1, 0, hostile, Grade.Low));
            rows.Add(Row(s, 2, 2, 2.0, 1, 0, hostile, Grade.High));
            rows.Add(Row(s, 3, 3, 3.0, 1, 0, "%_\\", Grade.Low));
            return rows;
        });

        var found = space.Query<Sale>().Where(x => x.Region != "%").GroupBy(x => x.Region).Where(g => g.Key == hostile).Select(g => new RegionCount { Region = g.Key, Orders = g.Count() }).ToList();
        Assert.Equal(hostile, Assert.Single(found).Region);
        Assert.Equal(2, found[0].Orders);

        var groups = space.Query<Sale>().GroupBy(x => x.Region).OrderBy(g => g.Key).Select(g => g.Key).ToList();
        Assert.Equal(_all.Select(r => r.Region).Distinct().OrderBy(x => x, StringComparer.Ordinal), groups);
        Assert.Equal(1, space.Query<Sale>().Where(x => x.Region == "%_\\").GroupBy(x => x.Region).Count());
        Assert.Equal(13, space.Query<Sale>().Count()); // the table survived
    }

    [ConformanceFact]
    public void ScaledDecimalGroupsAreExactAndMatchLinq()
    {
        using var space = OpenScaled();
        PricedLine Line(string note, decimal amount, decimal? rate)
        {
            var line = space.CreateObject<PricedLine>();
            line.Note = note;
            line.Amount = amount;
            line.Rate = rate;
            return line;
        }

        var lines = new List<PricedLine>
        {
            Line("a", 0.10m, 1.5m), Line("a", 0.20m, null), Line("a", 0.30m, 0.5m),
            Line("b", -14m, null), Line("b", 3.33m, null),
            Line("c", 9_999_999_999_999_999.99m, 2m),
        };
        space.CommitChanges();

        var expected = lines.GroupBy(x => x.Note).Select(g => new NoteTotals(g.Key, g.Count(), g.Sum(x => x.Amount), g.Min(x => x.Amount), g.Max(x => x.Amount), g.Average(x => x.Amount),
            g.Sum(x => x.Rate), g.Average(x => x.Rate))).ToList();
        var actual = space.Query<PricedLine>().GroupBy(x => x.Note).Select(g => new NoteTotals(g.Key, g.Count(), g.Sum(x => x.Amount), g.Min(x => x.Amount), g.Max(x => x.Amount),
            g.Average(x => x.Amount), g.Sum(x => x.Rate), g.Average(x => x.Rate))).ToList();

        Assert.Equal(InOrder(expected, r => r.Note), InOrder(actual, r => r.Note));
        Assert.Equal(0.2m, actual.Single(r => r.Note == "a").AverageAmount);

        var filtered = space.Query<PricedLine>().GroupBy(x => x.Note).Where(g => g.Sum(x => x.Amount) > 0.5m).OrderByDescending(g => g.Sum(x => x.Amount)).Select(g => g.Key).ToList();
        Assert.Equal(["c", "a"], filtered);
    }

    [ConformanceFact]
    public void TheMeanOfADecimalCannotBeFilteredOrOrderedInSql()
    {
        using var space = OpenScaled();

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() =>
            space.Query<PricedLine>().GroupBy(x => x.Note).Where(g => g.Average(x => x.Amount) > 1m).Select(g => g.Key).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() =>
            space.Query<PricedLine>().GroupBy(x => x.Note).OrderBy(g => g.Average(x => x.Amount)).Select(g => g.Key).ToList()).Code);
    }

    [ConformanceTheory]
    [InlineData("elements")]
    [InlineData("toList")]
    [InlineData("first")]
    [InlineData("selectInside")]
    [InlineData("nested")]
    [InlineData("countWithPredicate")]
    [InlineData("arithmetic")]
    [InlineData("wholeKeyOfComposite")]
    [InlineData("sumOfString")]
    [InlineData("minOfString")]
    [InlineData("afterSelect")]
    [InlineData("afterOrderBy")]
    [InlineData("afterTake")]
    [InlineData("afterJoin")]
    [InlineData("afterInclude")]
    [InlineData("keyIsComputed")]
    [InlineData("withElementSelector")]
    [InlineData("withResultSelector")]
    [InlineData("filterAfterPaging")]
    [InlineData("sumAfterGroup")]
    [InlineData("groupedColumnComparedWithColumn")]
    [InlineData("whereOnUngroupedColumn")]
    public void EveryOtherShapeIsRefusedWithSpo1013(string shape)
    {
        using var space = Seeded();
        var query = space.Query<Sale>();

        Action run = shape switch
        {
            "elements" => () => query.GroupBy(x => x.Region).ToList(),
            "toList" => () => query.GroupBy(x => x.Region).Select(g => g.ToList()).ToList(),
            "first" => () => query.GroupBy(x => x.Region).Select(g => g.First().Qty).ToList(),
            "selectInside" => () => query.GroupBy(x => x.Region).Select(g => g.Select(x => x.Qty).Count()).ToList(),
            "nested" => () => query.GroupBy(x => x.Region).Select(g => g.GroupBy(x => x.Tier).Count()).ToList(),
            "countWithPredicate" => () => query.GroupBy(x => x.Region).Select(g => g.Count(x => x.Qty > 3)).ToList(),
            "arithmetic" => () => query.GroupBy(x => x.Region).Select(g => g.Sum(x => x.Qty) * 2).ToList(),
            "wholeKeyOfComposite" => () => query.GroupBy(x => new { x.Region, x.Tier }).Select(g => g.Key).ToList(),
            "sumOfString" => () => query.GroupBy(x => x.Region).Select(g => g.Sum(x => x.Region.Length)).ToList(),
            "minOfString" => () => query.GroupBy(x => x.Region).Select(g => g.Min(x => x.Region)).ToList(),
            "afterSelect" => () => query.Select(x => new { x.Region, x.Qty }).GroupBy(x => x.Region).Select(g => g.Key).ToList(),
            "afterOrderBy" => () => query.OrderBy(x => x.Qty).GroupBy(x => x.Region).Select(g => g.Key).ToList(),
            "afterTake" => () => query.Take(3).GroupBy(x => x.Region).Select(g => g.Key).ToList(),
            "afterJoin" => () => query.Join(space.Query<Sale>(), a => a.Qty, b => b.Qty, (a, b) => new RegionCount { Region = a.Region, Orders = b.Qty })
                .GroupBy(x => x.Region).Select(g => g.Key).ToList(),
            "afterInclude" => () => query.Include(x => x.Region).GroupBy(x => x.Region).Select(g => g.Key).ToList(),
            "keyIsComputed" => () => query.GroupBy(x => checked(x.Qty + 1)).Select(g => g.Key).ToList(),
            "withElementSelector" => () => query.GroupBy(x => x.Region, x => x.Qty).Select(g => g.Key).ToList(),
            "withResultSelector" => () => query.GroupBy(x => x.Region, (key, rows) => key).ToList(),
            "filterAfterPaging" => () => query.GroupBy(x => x.Region).Skip(1).Where(g => g.Count() > 1).Select(g => g.Key).ToList(),
            "sumAfterGroup" => () => query.GroupBy(x => x.Region).Select(g => g.Sum(x => x.Qty)).Sum(),
            "groupedColumnComparedWithColumn" => () => query.GroupBy(x => x.Region).Where(g => g.Sum(x => x.Qty) > g.Count()).Select(g => g.Key).ToList(),
            _ => () => query.GroupBy(x => x.Region).Where(g => g.Key.Length > 3 && g.Count() > 0).Select(g => g.Key).ToList(),
        };

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(run).Code);
    }

    [ConformanceFact]
    public void AKeyThatSqlCannotCompareExactlyIsRefused()
    {
        using var space = Seeded();
        // A decimal with the default Text storage is not comparable on SQLite (D-46); a native decimal is (D-61).
        if (NewProvider().Name != "SQLite")
        {
            Assert.Equal(10, space.Query<Sale>().GroupBy(x => x.Total).Select(g => g.Count()).ToList().Sum());
            return;
        }

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().GroupBy(x => x.Total).Select(g => g.Count()).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Sum(x => x.Total)).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Max(x => x.Total)).ToList()).Code);
    }

    [ConformanceFact]
    public void AnIntegerSumThatOverflowsAnInt32ThrowsOverflowExceptionAsLinqDoes()
    {
        using var space = Seeded(s => [Row(s, int.MaxValue, 1, 1, null, 0, "a", Grade.Low), Row(s, 1, 1, 1, null, 0, "a", Grade.Low)]);

        Assert.Throws<OverflowException>(() => space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Sum(x => x.Qty)).ToList());
    }

    [ConformanceFact]
    public void AnIntegerSumThatOverflowsAnInt64ThrowsOverflowExceptionAsLinqDoes()
    {
        using var space = Seeded(s => [Row(s, 1, long.MaxValue, 1, null, 0, "a", Grade.Low), Row(s, 1, 1, 1, null, 0, "a", Grade.Low)]);

        Assert.Throws<OverflowException>(() => space.Query<Sale>().GroupBy(x => x.Region).Select(g => g.Sum(x => x.Big)).ToList());
    }
}
