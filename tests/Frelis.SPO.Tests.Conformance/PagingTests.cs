using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b1-6a20-7d3f-8e52-7c9b3a4d5e01")]
public partial class PgRow : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public int Bucket { get => field; set => SetPropertyValue(nameof(Bucket), ref field, value); }
}

public sealed class PagingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PgRow.SpoMetadata];
}

/// <summary>Card P1.F18.3: <c>ToPage</c> with a count or totals, the counting rules, the limits and the identity-map rule.</summary>
public abstract class PagingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model(int? maxPageSize = null)
    {
        var builder = new SpoModelBuilder().AddModule<PagingModule>().UseTrace(trace)
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger });
        if (maxPageSize is { } max)
            builder.UseMaxPageSize(max);
        return builder.Build(NewProvider());
    }

    private static decimal AmountOf(int i) => (i % 7) * 0.10m + 0.01m;

    // n001..nXXX, amounts that are not exact in binary floating point, buckets 0..4.
    private void Seed(SpoModel model, int rows)
    {
        using var space = Open(model);
        for (var i = 1; i <= rows; i++)
        {
            var row = space.CreateObject<PgRow>();
            (row.Name, row.Amount, row.Bucket) = ($"n{i:D3}", AmountOf(i), i % 5);
        }
        space.CommitChanges();
    }

    private int Statements() => trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart);

    private static string[] Names(Frelis.SPO.Abstractions.Query.SpoPage<PgRow> page) => [.. page.Items.Select(r => r.Name)];

    [ConformanceFact]
    public void PagesOfManyRowsCarryItemsFlagsAndCounts()
    {
        var model = Model();
        Seed(model, 125);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);

        var first = query.ToPage(1, 50);
        Assert.Equal(50, first.Items.Count);
        Assert.Equal("n001", first.Items[0].Name);
        Assert.Equal(125, first.TotalCount);
        Assert.Equal(3, first.TotalPages);
        Assert.True(first.HasNext);
        Assert.False(first.HasPrevious);
        Assert.Equal((1, 50), (first.PageNumber, first.PageSize));

        var second = query.ToPage(2, 50);
        Assert.Equal("n051", second.Items[0].Name);
        Assert.True(second.HasNext);
        Assert.True(second.HasPrevious);

        var last = query.ToPage(3, 50);
        Assert.Equal(25, last.Items.Count);
        Assert.Equal("n125", last.Items[^1].Name);
        Assert.False(last.HasNext);

        var beyond = query.ToPage(4, 50);
        Assert.Empty(beyond.Items);
        Assert.False(beyond.HasNext);
        Assert.Equal(125, beyond.TotalCount);
    }

    [ConformanceFact]
    public void AnEmptyTableGivesAnEmptyPage()
    {
        var model = Model();
        using var space = Open(model);

        var page = space.Query<PgRow>().OrderBy(r => r.Name).ToPage(1, 10);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
        Assert.Equal(0, page.TotalPages);
        Assert.False(page.HasNext);
        Assert.False(page.HasPrevious);
    }

    [ConformanceFact]
    public void AnExactMultipleOfTheSizeHasNoNextPage()
    {
        var model = Model();
        Seed(model, 100);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);

        Assert.True(query.ToPage(1, 50).HasNext);
        Assert.False(query.ToPage(2, 50).HasNext);
        Assert.False(query.ToPage(2, 50, count: false).HasNext);
    }

    [ConformanceFact]
    public void WithoutACountTheCountIsNullAndHasNextComesFromTheExtraRow()
    {
        var model = Model();
        Seed(model, 125);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);
        trace.Clear();

        var second = query.ToPage(2, 50, count: false);
        Assert.Null(second.TotalCount);
        Assert.Null(second.TotalPages);
        Assert.True(second.HasNext);
        Assert.False(query.ToPage(3, 50, count: false).HasNext);
        Assert.Equal(2, Statements()); // one statement per page, no count
    }

    [ConformanceFact]
    public void ACountIsOneMoreStatementAndSoftDeletedRowsAreNotCounted()
    {
        var model = Model();
        Seed(model, 30);
        using (var space = Open(model))
        {
            foreach (var row in space.Query<PgRow>().Where(r => r.Bucket == 0).ToList())
                space.Delete(row);
            space.CommitChanges();
        }
        using var reader = Open(model);
        trace.Clear();

        var page = reader.Query<PgRow>().OrderBy(r => r.Name).ToPage(1, 10);
        Assert.Equal(2, Statements());
        Assert.Equal(24, page.TotalCount);
        Assert.DoesNotContain(page.Items, r => r.Bucket == 0);
    }

    [ConformanceFact]
    public void TotalsAndCountComeFromOneStatementAndTheDecimalSumIsExact()
    {
        var model = Model();
        Seed(model, 125);
        using var space = Open(model);
        trace.Clear();

        var page = space.Query<PgRow>().Where(r => r.Bucket != 1).OrderBy(r => r.Name)
            .ToPage(2, 20, t => new { Sum = t.Sum(r => r.Amount), Count = t.Count(), Max = t.Max(r => r.Amount), Rows = t.LongCount() });

        Assert.Equal(2, Statements()); // the items, then the totals
        var all = Enumerable.Range(1, 125).Where(i => i % 5 != 1).ToList();
        Assert.Equal(all.Sum(AmountOf), page.Totals.Sum);
        Assert.Equal(all.Count, page.Totals.Count);
        Assert.Equal(all.Count, page.Totals.Rows);
        Assert.Equal(all.Max(AmountOf), page.Totals.Max);
        Assert.Equal(all.Count, page.TotalCount);
        Assert.Equal(20, page.Items.Count);
        Assert.True(page.HasNext);
    }

    [ConformanceFact]
    public void TotalsOfNoRowsAreZeroAndAnUnnullableMaxFailsAsLinqDoes()
    {
        var model = Model();
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);

        var page = query.ToPage(1, 10, t => new { Sum = t.Sum(r => r.Amount), Count = t.Count() });
        Assert.Equal((0m, 0), (page.Totals.Sum, page.Totals.Count));
        Assert.Equal(0, page.TotalCount);
        Assert.Throws<InvalidOperationException>(() => query.ToPage(1, 10, t => t.Max(r => r.Amount)));
    }

    [ConformanceFact]
    public void TotalsThatAreNotAggregatesAreRefused()
    {
        var model = Model();
        Seed(model, 5);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => query.ToPage(1, 10, t => t.Select(r => r.Name).First())).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => query.ToPage(1, 10, t => t.Sum(r => r.Amount * 2))).Code);
    }

    [ConformanceFact]
    public void AGroupedQueryIsCountedAsASubquery()
    {
        var model = Model();
        Seed(model, 25);
        using var space = Open(model);
        var groups = space.Query<PgRow>().GroupBy(r => r.Bucket).Select(g => new { Bucket = g.Key, Rows = g.Count() }).OrderBy(g => g.Bucket);

        var page = groups.ToPage(2, 2);
        Assert.Equal([2, 3], page.Items.Select(g => g.Bucket));
        Assert.All(page.Items, g => Assert.Equal(5, g.Rows));
        Assert.Equal(5, page.TotalCount); // five groups, not 25 rows
        Assert.True(page.HasNext);
        Assert.False(groups.ToPage(3, 2).HasNext);
    }

    [ConformanceFact]
    public void ARowMarkedForDeleteIsHiddenAndTheCountStaysTheDatabases()
    {
        var model = Model();
        Seed(model, 125);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);
        var first = query.ToPage(1, 50);
        space.Delete(first.Items[3]);

        var again = query.ToPage(1, 50);
        Assert.Equal(49, again.Items.Count);
        Assert.DoesNotContain(again.Items, r => r.Name == "n004");
        Assert.Equal(125, again.TotalCount);
        Assert.True(again.HasNext);
        // Without a count the extra row still shows that a row follows.
        Assert.True(query.ToPage(1, 50, count: false).HasNext);
        Assert.True(query.ToPage(2, 50, count: false).HasNext);
        Assert.False(query.ToPage(3, 50, count: false).HasNext);
    }

    [ConformanceFact]
    public void ATrackedInstanceWinsWithItsEditedValues()
    {
        var model = Model();
        Seed(model, 10);
        using var space = Open(model);
        var tracked = space.Query<PgRow>().Single(r => r.Name == "n002");
        tracked.Bucket = 99;

        var page = space.Query<PgRow>().OrderBy(r => r.Name).ToPage(1, 5);
        Assert.Same(tracked, page.Items[1]);
        Assert.Equal(99, page.Items[1].Bucket);
    }

    [ConformanceFact]
    public void TheLastSortKeyIsTheIdSoEqualKeysPageWithoutOverlap()
    {
        var model = Model();
        Seed(model, 40);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Bucket); // eight rows share each key

        var seen = new List<Guid>();
        for (var page = 1; page <= 4; page++)
            seen.AddRange(query.ToPage(page, 10).Items.Select(r => r.Id));
        Assert.Equal(40, seen.Distinct().Count());
    }

    [ConformanceFact]
    public void ASortTextOrdersAPage()
    {
        var model = Model();
        Seed(model, 20);
        using var space = Open(model);

        var page = space.Query<PgRow>().OrderBy("Name desc").ToPage(1, 3);
        Assert.Equal(["n020", "n019", "n018"], Names(page));
    }

    [ConformanceFact]
    public async Task TheAsyncFormGivesTheSamePage()
    {
        var model = Model();
        Seed(model, 25);
        using var space = Open(model);
        var query = space.Query<PgRow>().OrderBy(r => r.Name);

        var sync = query.ToPage(2, 10);
        var async = await query.ToPageAsync(2, 10);
        Assert.Equal(Names(sync), Names(async));
        Assert.Equal((sync.TotalCount, sync.HasNext), (async.TotalCount, async.HasNext));
        var withTotals = await query.ToPageAsync(1, 10, t => new { Rows = t.Count(), Sum = t.Sum(r => r.Amount) });
        Assert.Equal(25, withTotals.Totals.Rows);
        Assert.Equal(Enumerable.Range(1, 25).Sum(AmountOf), withTotals.Totals.Sum);
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.ToPageAsync(1, 10, cancellationToken: new CancellationToken(true)));
    }

    [ConformanceFact]
    public void BadArgumentsAndAMissingOrderAreTypedErrors()
    {
        var model = Model();
        Seed(model, 5);
        using var space = Open(model);
        var sorted = space.Query<PgRow>().OrderBy(r => r.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(1, 1001));
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(int.MaxValue, 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(1, 0, t => t.Count()));
        Assert.Equal(5, sorted.ToPage(1, 1000).Items.Count);

        var unordered = Assert.Throws<SpoPagingException>(() => space.Query<PgRow>().ToPage(1, 10));
        Assert.Equal("SPO1280", unordered.Code);
        Assert.Throws<SpoPagingException>(() => space.Query<PgRow>().Where(r => r.Bucket == 1).ToPage(1, 10, t => t.Count()));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => sorted.Take(3).ToPage(1, 10)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => sorted.Skip(1).ToPage(1, 10)).Code);
    }

    [ConformanceFact]
    public void TheModelsMaximumPageSizeIsEnforced()
    {
        var model = Model(maxPageSize: 10);
        Seed(model, 30);
        using var space = Open(model);
        var sorted = space.Query<PgRow>().OrderBy(r => r.Name);

        Assert.Equal(10, sorted.ToPage(1, 10).Items.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => sorted.ToPage(1, 11));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseMaxPageSize(0));
    }

    [ConformanceFact]
    public void HostileValuesInTheFilterAndTheSortStayDataOrAreRefused()
    {
        var model = Model();
        Seed(model, 10);
        using var space = Open(model);
        var all = space.Query<PgRow>();

        foreach (var hostile in new[] { "x' OR '1'='1", "'; DROP TABLE PgRow; --", "n001' --", "100%", "_", "a\\b" })
            Assert.Equal(0, all.Where(r => r.Name == hostile).OrderBy(r => r.Name).ToPage(1, 10).TotalCount);
        Assert.Equal(0, all.Where(r => r.Name.Contains("%")).OrderBy(r => r.Name).ToPage(1, 10).TotalCount);
        Assert.Throws<SpoFilterSyntaxException>(() => all.OrderBy("Name; DROP TABLE PgRow").ToPage(1, 10));
        Assert.Throws<SpoFilterSyntaxException>(() => all.OrderBy("Name desc, 1=1").ToPage(1, 10));
        Assert.Equal(10, all.OrderBy(r => r.Name).ToPage(1, 10).TotalCount); // the table is intact
    }
}
