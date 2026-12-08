using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum Grade : byte { Low = 1, High = 2 }

[SpoEntity("7e3b9d24-4c1a-4f8b-9d62-0a5e8c1f3b71")]
public partial class Sale : SPOBaseObject
{
    [SpoField(1)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(2)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(3)] public double Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(4)] public int? Discount { get => field; set => SetPropertyValue(nameof(Discount), ref field, value); }
    [SpoField(5)][SpoPrecision(18, 4)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(6)] public DateTime Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(7)] public DateTimeOffset Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
    [SpoField(8)] public string Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); } = "";
    [SpoField(9)] public Grade Tier { get => field; set => SetPropertyValue(nameof(Tier), ref field, value); }
}

public sealed class SaleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Sale.SpoMetadata];
}

// Aggregates in SQL, with LINQ semantics: compared with LINQ-to-objects over the same rows (S-05b1).
public abstract class AggregateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Start = new(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);

    private ISpoObjectSpace Open(SpoDateTimeOffsetFormat seen = SpoDateTimeOffsetFormat.TextRoundTrip) =>
        new SpoModelBuilder().AddModule<SaleModule>().UseStorageFormats(new SpoStorageFormats { DateTimeOffset = seen })
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static Sale Row(ISpoObjectSpace space, int qty, long big, double price, int? discount, decimal total, int days, string region, Grade tier)
    {
        var created = space.CreateObject<Sale>();
        created.Qty = qty;
        created.Big = big;
        created.Price = price;
        created.Discount = discount;
        created.Total = total;
        created.Due = Start.AddDays(days);
        created.Seen = new DateTimeOffset(Start.AddDays(days), TimeSpan.Zero);
        created.Region = region;
        created.Tier = tier;
        return created;
    }

    // Five rows with distinct quantities, some nulls, and one soft-deleted row added by the caller where needed.
    private static Sale[] Rows(ISpoObjectSpace space) =>
    [
        Row(space, 3, 10, 1.5, 5, 9.9m, 0, "north", Grade.Low),
        Row(space, 1, 20, 2.25, null, 1.1m, 2, "south", Grade.High),
        Row(space, 7, 30, 4.0, 10, 14m, -1, "north", Grade.Low),
        Row(space, 5, 40, 0.5, null, 3m, 4, "east", Grade.High),
        Row(space, 9, 50, 8.75, 2, 2.2m, 1, "south", Grade.Low),
    ];

    // The rows are created through the ObjectSpace by the caller's Rows(space) or Row(space, ...); this commits them.
    private static void Seed(ISpoObjectSpace space, IEnumerable<Sale> rows)
    {
        Assert.NotEmpty(rows);
        space.CommitChanges();
    }

    [ConformanceFact]
    public async Task EvaluateRunsTheTypedAndRuntimeAggregatesOverVisibleMatches()
    {
        await using var space = Open();
        Seed(space, Rows(space));
        var deleted = Row(space, 25, 50, 1, 25, 1m, 0, "north", Grade.Low);
        await space.CommitChangesAsync();
        space.Delete(deleted);
        await space.CommitChangesAsync();
        var north = SpoFilter.FromLambda<Sale>(s => s.Region == "north");

        Assert.Equal(2, space.Evaluate<Sale, int>(north, q => q.Count()));
        Assert.Equal(2L, space.Evaluate<Sale, long>(north, q => q.LongCount()));
        Assert.True(await space.EvaluateAsync<Sale, bool>(north, q => q.Any()));
        Assert.Equal(10, await space.EvaluateAsync<Sale, int>(north, q => q.Sum(s => s.Qty)));
        Assert.Equal(3, space.Evaluate<Sale, int>(north, q => q.Min(s => s.Qty)));
        Assert.Equal(7, space.Evaluate<Sale, int>(north, q => q.Max(s => s.Qty)));
        Assert.Equal(5d, space.Evaluate<Sale, double>(north, q => q.Average(s => s.Qty)));

        var type = typeof(Sale);
        Assert.Equal(2, Assert.IsType<int>(space.Evaluate(type, SpoAggregate.Count, null, north)));
        Assert.True(Assert.IsType<bool>(await space.EvaluateAsync(type, SpoAggregate.Exists, null, north, default)));
        Assert.Equal(10, Assert.IsType<int>(await space.EvaluateAsync(type, SpoAggregate.Sum, nameof(Sale.Qty), north, default)));
        Assert.Equal(3, Assert.IsType<int>(space.Evaluate(type, SpoAggregate.Min, nameof(Sale.Qty), north)));
        Assert.Equal(7, Assert.IsType<int>(space.Evaluate(type, SpoAggregate.Max, nameof(Sale.Qty), north)));
        Assert.Equal(5d, Assert.IsType<double>(space.Evaluate(type, SpoAggregate.Average, nameof(Sale.Qty), north)));
    }

    [ConformanceFact]
    public async Task EvaluateUsesLinqEmptySetAndCancellationRules()
    {
        await using var space = Open();
        Seed(space, Rows(space));
        var none = SpoFilter.FromLambda<Sale>(s => s.Qty > 1000);

        Assert.Equal(0, space.Evaluate<Sale, int>(none, q => q.Sum(s => s.Qty)));
        Assert.Null(await space.EvaluateAsync<Sale, double?>(none, q => q.Average(s => s.Discount)));
        Assert.Throws<InvalidOperationException>(() => space.Evaluate<Sale, int>(none, q => q.Min(s => s.Qty)));
        Assert.Equal(0, Assert.IsType<int>(space.Evaluate(typeof(Sale), SpoAggregate.Sum, nameof(Sale.Discount), none)));
        Assert.Null(space.Evaluate(typeof(Sale), SpoAggregate.Min, nameof(Sale.Discount), none));
        Assert.Null(space.Evaluate(typeof(Sale), SpoAggregate.Max, nameof(Sale.Discount), none));
        Assert.Null(await space.EvaluateAsync(typeof(Sale), SpoAggregate.Average, nameof(Sale.Discount), none, default));
        Assert.Throws<InvalidOperationException>(() => space.Evaluate(typeof(Sale), SpoAggregate.Max, nameof(Sale.Qty), none));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.EvaluateAsync<Sale, int>(none, q => q.Count(), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.EvaluateAsync(typeof(Sale), SpoAggregate.Count, null, none, cancelled.Token));
    }

    [ConformanceFact]
    public void EvaluateRefusesUnsupportedShapesAndUnmappedFieldNames()
    {
        using var space = Open();
        var filter = SpoFilter.FromLambda<Sale>(s => s.Qty > 0);
        Assert.Equal("SPO1013",
            Assert.Throws<SpoQueryNotSupportedException>(() => space.Evaluate<Sale, int>(filter, q => q.Where(s => s.Price > 0).Count())).Code);
        Assert.Equal("SPO1013",
            Assert.Throws<SpoQueryNotSupportedException>(() => space.Evaluate<Sale, int>(filter, q => q.Count(s => s.Price > 0))).Code);
        Assert.Equal("SPO1013",
            Assert.Throws<SpoQueryNotSupportedException>(() => space.Evaluate<Sale, Sale>(filter, q => q.First())).Code);

        foreach (var field in new string?[] { null, "unknown", "\"Qty\"", "Sale.Qty", "Qty --", "__tenant_id", nameof(Sale.Region) })
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Evaluate(typeof(Sale), SpoAggregate.Sum, field, filter)).Code);
        foreach (var aggregate in new[] { SpoAggregate.Count, SpoAggregate.Exists })
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Evaluate(typeof(Sale), aggregate, nameof(Sale.Qty), filter)).Code);
    }

    [ConformanceFact]
    public void SumMinMaxAndAverageOverIntegersMatchLinq()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();

        Assert.Equal(all.Sum(x => x.Qty), space.Query<Sale>().Sum(x => x.Qty));
        Assert.Equal(all.Min(x => x.Qty), space.Query<Sale>().Min(x => x.Qty));
        Assert.Equal(all.Max(x => x.Qty), space.Query<Sale>().Max(x => x.Qty));
        Assert.Equal(all.Average(x => x.Qty), space.Query<Sale>().Average(x => x.Qty), 9);
        Assert.Equal(all.Sum(x => x.Big), space.Query<Sale>().Sum(x => x.Big));
        Assert.Equal(all.Min(x => x.Big), space.Query<Sale>().Min(x => x.Big));
    }

    [ConformanceFact]
    public void SumMinMaxAndAverageOverDoublesMatchLinq()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();

        Assert.Equal(all.Sum(x => x.Price), space.Query<Sale>().Sum(x => x.Price), 9);
        Assert.Equal(all.Min(x => x.Price), space.Query<Sale>().Min(x => x.Price));
        Assert.Equal(all.Max(x => x.Price), space.Query<Sale>().Max(x => x.Price));
        Assert.Equal(all.Average(x => x.Price), space.Query<Sale>().Average(x => x.Price), 9);
    }

    [ConformanceFact]
    public void NullableColumnsSkipNullsAndMatchLinq()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();

        Assert.Equal(all.Sum(x => x.Discount), space.Query<Sale>().Sum(x => x.Discount));
        Assert.Equal(all.Min(x => x.Discount), space.Query<Sale>().Min(x => x.Discount));
        Assert.Equal(all.Max(x => x.Discount), space.Query<Sale>().Max(x => x.Discount));
        Assert.Equal(all.Average(x => x.Discount), space.Query<Sale>().Average(x => x.Discount));
    }

    [ConformanceFact]
    public void DateTimeMinAndMaxMatchLinqAndKeepTheKind()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();

        var min = space.Query<Sale>().Min(x => x.Due);
        var max = space.Query<Sale>().Max(x => x.Due);
        Assert.Equal(all.Min(x => x.Due), min);
        Assert.Equal(all.Max(x => x.Due), max);
        Assert.Equal(DateTimeKind.Utc, min.Kind);
    }

    [ConformanceFact]
    public void DateTimeOffsetMinAndMaxWorkWithTextUtcOnly()
    {
        using (var seed = Open(SpoDateTimeOffsetFormat.TextUtc))
        {
            Seed(seed, Rows(seed));
        }

        using var space = Open(SpoDateTimeOffsetFormat.TextUtc);
        var all = space.Query<Sale>().ToList();
        Assert.Equal(all.Min(x => x.Seen), space.Query<Sale>().Min(x => x.Seen));
        Assert.Equal(all.Max(x => x.Seen), space.Query<Sale>().Max(x => x.Seen));
    }

    [ConformanceFact]
    public void DateTimeOffsetMinIsRefusedWithTheRoundTripText()
    {
        if (NewProvider().Name != "SQLite")
            return; // PostgreSQL and SQL Server store a DateTimeOffset in a native time type (D-61), which is always queryable

        using (var seed = Open())
        {
            Seed(seed, Rows(seed));
        }

        using var space = Open();
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().Min(x => x.Seen)).Code);
    }

    [ConformanceFact]
    public void WhereIsAppliedBeforeTheAggregate()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();
        var pick = "north";

        Assert.Equal(
            all.Where(x => x.Region == pick).Sum(x => x.Qty),
            space.Query<Sale>().Where(x => x.Region == pick).Sum(x => x.Qty));
        Assert.Equal(
            all.Where(x => x.Qty > 2).Max(x => x.Big),
            space.Query<Sale>().Where(x => x.Qty > 2).Max(x => x.Big));
    }

    [ConformanceFact]
    public void AnAggregateOverNothingFollowsLinq()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var none = space.Query<Sale>().Where(x => x.Qty > 1000);

        Assert.Equal(0, none.Sum(x => x.Qty));
        Assert.Equal(0L, none.Sum(x => x.Big));
        Assert.Equal(0d, none.Sum(x => x.Price));
        Assert.Equal(0, none.Sum(x => x.Discount));
        Assert.Throws<InvalidOperationException>(() => none.Min(x => x.Qty));
        Assert.Throws<InvalidOperationException>(() => none.Max(x => x.Big));
        Assert.Throws<InvalidOperationException>(() => none.Average(x => x.Qty));
        Assert.Throws<InvalidOperationException>(() => none.Min(x => x.Due));
        Assert.Null(none.Min(x => x.Discount));
        Assert.Null(none.Max(x => x.Discount));
        Assert.Null(none.Average(x => x.Discount));
    }

    [ConformanceFact]
    public void ANullableColumnWithOnlyNullValuesIsNullForMinMaxAverage()
    {
        using var space = Open();
        Seed(space, [Row(space, 1, 1, 1, null, 1m, 0, "a", Grade.Low), Row(space, 2, 2, 2, null, 2m, 0, "b", Grade.Low)]);

        Assert.Equal(0, space.Query<Sale>().Sum(x => x.Discount));
        Assert.Null(space.Query<Sale>().Min(x => x.Discount));
        Assert.Null(space.Query<Sale>().Average(x => x.Discount));
    }

    [ConformanceFact]
    public void AnIntegerSumThatOverflowsAnInt32ThrowsOverflowExceptionAsLinqDoes()
    {
        using var space = Open();
        Seed(space, [Row(space, int.MaxValue, 1, 1, null, 1m, 0, "a", Grade.Low), Row(space, 1, 1, 1, null, 1m, 0, "b", Grade.Low)]);

        Assert.Throws<OverflowException>(() => space.Query<Sale>().Sum(x => x.Qty));
        Assert.Throws<OverflowException>(() => new[] { int.MaxValue, 1 }.Sum());
    }

    [ConformanceFact]
    public void AnIntegerSumThatOverflowsAnInt64ThrowsOverflowExceptionAsLinqDoes()
    {
        using var space = Open();
        Seed(space, [Row(space, 1, long.MaxValue, 1, null, 1m, 0, "a", Grade.Low), Row(space, 1, 1, 1, null, 1m, 0, "b", Grade.Low)]);

        Assert.Throws<OverflowException>(() => space.Query<Sale>().Sum(x => x.Big));
    }

    [ConformanceTheory]
    [InlineData("decimal")]
    [InlineData("string")]
    [InlineData("enum")]
    public void ColumnsOutsideTheRulesAreRefusedWithSpo1013(string kind)
    {
        if (kind == "decimal" && NewProvider().Name != "SQLite")
            return; // a native decimal (PostgreSQL numeric, SQL Server decimal) is exact and queryable (D-61, D-67); the SQLite text decimal is what is refused

        using var space = Open();
        var query = space.Query<Sale>();
        var code = kind switch
        {
            "decimal" => Assert.Throws<SpoQueryNotSupportedException>(() => query.Sum(x => x.Total)).Code,
            "string" => Assert.Throws<SpoQueryNotSupportedException>(() => query.Min(x => x.Region)).Code,
            _ => Assert.Throws<SpoQueryNotSupportedException>(() => query.Max(x => x.Tier)).Code,
        };
        Assert.Equal("SPO1013", code);
    }

    [ConformanceFact]
    public void ADecimalMinIsRefusedToo()
    {
        if (NewProvider().Name != "SQLite")
            return; // a native decimal is allowed in Min/Max (D-61); tested below with LINQ-to-objects

        using var space = Open();
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().Min(x => x.Total)).Code);
    }

    [ConformanceFact]
    public void DecimalMinAndMaxMatchLinqWhereTheDecimalIsNative()
    {
        if (NewProvider().Name == "SQLite")
            return;

        using var space = Open();
        Seed(space, Rows(space));
        var all = space.Query<Sale>().ToList();

        Assert.Equal(all.Min(x => x.Total), space.Query<Sale>().Min(x => x.Total));
        Assert.Equal(all.Max(x => x.Total), space.Query<Sale>().Max(x => x.Total));
    }

    [ConformanceFact]
    public void ConvertedSelectorIsRefusedBecauseItWouldChangeTheResultType()
    {
        using var space = Open();
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().Min(x => (long)x.Qty)).Code);
    }

    [ConformanceFact]
    public void AggregateAfterSkipAndTakeAggregatesThePage()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var ordered = space.Query<Sale>().OrderBy(x => x.Qty);
        var all = space.Query<Sale>().ToList().OrderBy(x => x.Qty).ToList();

        Assert.Equal(all.Skip(1).Take(3).Sum(x => x.Qty), ordered.Skip(1).Take(3).Sum(x => x.Qty));
        Assert.Equal(all.Skip(1).Take(3).Max(x => x.Big), ordered.Skip(1).Take(3).Max(x => x.Big));
    }

    [ConformanceFact]
    public void AggregateAfterSelectIsRefused()
    {
        using var space = Open();
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Sale>().Select(x => x.Qty).Sum()).Code);
    }

    [ConformanceFact]
    public void SoftDeletedRowsAreLeftOutUnlessIncluded()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var victim = space.Query<Sale>().Where(x => x.Qty == 9).Single();
        space.Delete(victim);
        space.CommitChanges();

        Assert.Equal(3 + 1 + 7 + 5, space.Query<Sale>().Sum(x => x.Qty));
        Assert.Equal(9 + 3 + 1 + 7 + 5, space.Query<Sale>().IncludeDeleted().Sum(x => x.Qty));
    }

    [ConformanceFact]
    public async Task AsyncTwinsGiveTheSameResultsAsTheSyncAggregates()
    {
        using var space = Open();
        Seed(space, Rows(space));
        var query = space.Query<Sale>();

        Assert.Equal(query.Sum(x => x.Qty), await query.SumAsync(x => x.Qty, CancellationToken.None));
        Assert.Equal(query.Min(x => x.Big), await query.MinAsync(x => x.Big, CancellationToken.None));
        Assert.Equal(query.Max(x => x.Due), await query.MaxAsync(x => x.Due, CancellationToken.None));
        Assert.Equal(query.Average(x => x.Qty), await query.AverageAsync(x => x.Qty, CancellationToken.None), 9);
        Assert.Equal(query.Min(x => x.Discount), await query.MinAsync(x => x.Discount, CancellationToken.None));
        Assert.Equal(query.Average(x => x.Discount), await query.AverageAsync(x => x.Discount, CancellationToken.None));
    }

    [ConformanceFact]
    public async Task AsyncTwinsRefuseTheSameColumnsAsTheSyncAggregates()
    {
        using var space = Open();
        var query = space.Query<Sale>();
        var exception = await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() => query.MinAsync(x => x.Region, CancellationToken.None));
        Assert.Equal("SPO1013", exception.Code);
    }
}
