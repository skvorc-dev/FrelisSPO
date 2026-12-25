using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a10")]
public partial class OvfHead : SPOLiteObject<int>
{
    [SpoField(1)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoAssociation("OvfLine-Head")] public partial SpoCollection<OvfLine> Lines { get; }
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a11")]
public partial class OvfLine : SPOLiteObject<int>
{
    [SpoField(1)] public long Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
    [SpoField(2), SpoAssociation("OvfLine-Head")] public partial OvfHead? Head { get; set; }
}

public sealed class OvfModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [OvfHead.SpoMetadata, OvfLine.SpoMetadata];
}

/// <summary>
/// Integer arithmetic of a query that leaves 64 bits fails with <c>SPO1262</c> on every provider (#557), and never continues with an
/// approximate number. Calculations that fit, and NULL, are not affected.
/// </summary>
public abstract class QueryOverflowTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(params (int I, int? NI, long L)[] rows)
    {
        var model = new SpoModelBuilder().AddModule<BstSumModule>().Build(NewProvider());
        using var space = Open(model);
        for (var i = 0; i < rows.Length; i++)
        {
            var sum = space.CreateObject<BstSum>(i + 1);
            (sum.I, sum.NI, sum.L) = rows[i];
            sum.Utc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
        space.CommitChanges();
        return model;
    }

    // Two rows that fit any of the calculations below and, last, the row at the limit of long.
    private SpoModel AtTheLimit(long limit = long.MaxValue) => Model((1, 1, 1), (2, null, 2), (3, 3, limit));

    private static void Overflows(Action statement) => Assert.Equal("SPO1262", Assert.Throws<SpoValueException>(statement).Code);

    private static async Task OverflowsAsync(Func<Task> statement) => Assert.Equal("SPO1262", (await Assert.ThrowsAsync<SpoValueException>(statement)).Code);

    [ConformanceFact]
    public void AFilterThatLeaves64BitsFailsAndTheObjectSpaceGoesOn()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.Where(x => x.L + 1 > 0).ToList());
        Overflows(() => rows.Where(x => x.L * 2 > 0).ToList());
        Overflows(() => rows.Where(x => (x.L + 1) - 1 == x.L).ToList());
        Overflows(() => rows.Where(x => x.L * 2 / 2 == x.L).ToList());
        Overflows(() => rows.Where(x => x.L * 2 % 5 == 1).ToList());
        Overflows(() => rows.Where(x => x.L * x.L - x.L * x.L == 0).ToList());
        Overflows(() => rows.FirstOrDefault(x => x.L + 1 < 0));
        Overflows(() => rows.Count(x => x.L + 1 > 0));
        Overflows(() => rows.Where(x => x.L + 1 < 0).Any());
        Overflows(() => rows.Where(x => x.L + 1 > 0).Max(x => x.I));
        Assert.Equal(3, rows.Count());
        Assert.Equal([1, 2], rows.Where(x => x.Id < 3 && x.L + 1 > 0).OrderBy(x => x.Id).ToList().Select(x => x.Id).ToList());
    }

    [ConformanceFact]
    public async Task TheAsyncReadsFailTheSame()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        await OverflowsAsync(() => rows.Where(x => x.L + 1 > 0).ToListAsync());
        await OverflowsAsync(() => rows.FirstOrDefaultAsync(x => x.L + 1 < 0));
        await OverflowsAsync(() => rows.CountAsync(x => x.L + 1 > 0));
        await OverflowsAsync(() => rows.Where(x => x.L + 1 < 0).AnyAsync());
        await OverflowsAsync(() => rows.Where(x => x.L + 1 > 0).MaxAsync(x => x.I));
        await OverflowsAsync(() => rows.Select(x => new { V = x.L + 1 }).ToListAsync());
        Assert.Equal(3, await rows.CountAsync());
    }

    // A server reports an overflow of SUM and of a calculation with the same error: where a statement has both, it is what LINQ's Sum
    // throws. SQLite marks the calculation, so there it is named.
    [ConformanceFact]
    public async Task ASumBesideACalculationThatOverflows()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        var named = NewProvider().Name is not ("PostgreSQL" or "SQL Server");
        void Fails(Action statement)
        {
            if (named)
                Overflows(statement);
            else
                Assert.Throws<OverflowException>(statement);
        }
        Fails(() => rows.Where(x => x.L + 1 > 0).Sum(x => x.I));
        if (named)
            await OverflowsAsync(() => rows.Where(x => x.L + 1 > 0).SumAsync(x => x.I));
        else
            await Assert.ThrowsAsync<OverflowException>(() => rows.Where(x => x.L + 1 > 0).SumAsync(x => x.I));
    }

    [ConformanceFact]
    public void ASelectionFailsTheSame()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        Overflows(() => space.Query<BstSum>().Select(x => new { V = x.L + 1 }).ToList());
        Overflows(() => space.Query<BstSum>().Select(x => new { V = x.L * x.L * 0 }).ToList());
    }

    [ConformanceFact]
    public async Task AnOrderFailsTheSame()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.OrderBy(x => x.L + 1).ToList());
        Overflows(() => rows.OrderByDescending(x => x.L * 2).Select(x => new { x.Id }).ToList());
        await OverflowsAsync(() => rows.OrderBy(x => x.L + 1).ToListAsync());
    }

    [ConformanceFact]
    public void AGroupKeyFailsTheSame()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.GroupBy(x => x.L + 1).Select(g => new { g.Key, Count = g.Count() }).ToList());
        Overflows(() => rows.GroupBy(x => x.L * 2).OrderBy(g => g.Key).Select(g => new { g.Key }).ToList());
        var summed = Record.Exception(() => rows.GroupBy(x => x.L + 1).Select(g => new { g.Key, Total = g.Sum(x => x.I) }).ToList());
        if (NewProvider().Name is "PostgreSQL" or "SQL Server")
            Assert.IsType<OverflowException>(summed); // the server cannot tell the calculation from the SUM
        else
            Assert.Equal("SPO1262", Assert.IsType<SpoValueException>(summed).Code);
        Assert.Equal([2L, 3L], rows.Where(x => x.Id < 3).GroupBy(x => x.L + 1).OrderBy(g => g.Key).Select(g => new { g.Key }).ToList().Select(g => g.Key).ToList());
    }

    [ConformanceFact]
    public void ASavedFilterFailsTheSameAndTheFilterInMemoryAcceptsNoSuchRow()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var filter = SpoFilter.FromJson<BstSum>(SpoFilter.FromLambda<BstSum>(x => x.L + 1 > 0).ToJson());
        Overflows(() => space.Query<BstSum>().Where(filter).ToList());
        var row = space.GetObjectByKey<BstSum>(3)!;
        var matches = filter.ToPredicate<BstSum>(model, SpoExecutionContext.Create(static _ => { }));
        Assert.Throws<OverflowException>(() => matches(row));
    }

    [ConformanceFact]
    public void TheSmallestLongFails()
    {
        var model = AtTheLimit(long.MinValue);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.Where(x => x.L - 1 < 0).ToList());
        Overflows(() => rows.Select(x => new { V = x.L / -1L }).ToList());
        Overflows(() => rows.Select(x => new { V = x.L * -1L }).ToList());
        Overflows(() => rows.Select(x => new { V = 0L - x.L }).ToList());
    }

    // The result alone does not always show a step that left 64 bits; these are the shapes that decide how it is tested.
    [ConformanceFact]
    public void AStepThatTheResultWouldHideStillFails()
    {
        var model = Model((1, 1, 1), (2, null, long.MaxValue));
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.Where(x => (x.L + 1) - 1 == x.L).ToList());
        Overflows(() => rows.Where(x => (x.L + 1) * 0 == 0).ToList());
        Overflows(() => rows.Where(x => x.L * 2 + x.NI == 3).ToList()); // the row that overflows has NULL beside it
        Overflows(() => rows.Where(x => (x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L * x.L) * 0L == 0L).ToList());
    }

    [ConformanceFact]
    public void ARequiredFieldReachedThroughAnEmptyReferenceDoesNotHideAStep()
    {
        var model = new SpoModelBuilder().AddModule<OvfModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var head = seed.CreateObject<OvfHead>(1);
            head.Big = 1;
            seed.CreateObject<OvfLine>(1).Head = head;
            seed.CreateObject<OvfLine>(2).Value = long.MaxValue;
            seed.CommitChanges();
        }
        using var space = Open(model);
        Overflows(() => space.Query<OvfLine>().Where(x => x.Head!.Big == 5 || x.Value * 2 < 0).ToList()); // the row that overflows has no head
        // A field read through a reference cannot take part in a calculation, so it never is an operand beside an overflowing step.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<OvfLine>().Where(x => x.Value * 2 + x.Head!.Big > 0).ToList());
    }

    [ConformanceFact]
    public void ACalculationThatFitsReachesTheLimitsAndKeepsNull()
    {
        var model = Model((1, 1, long.MaxValue - 1), (2, null, long.MinValue + 1), (int.MaxValue, null, 5));
        using var space = Open(model);
        var rows = space.Query<BstSum>().OrderBy(x => x.Id);
        Assert.Equal([long.MaxValue, long.MinValue + 2, 6L], rows.Select(x => new { V = x.L + 1 }).ToList().Select(a => a.V).ToList());
        Assert.Equal([1, 3], rows.Where(x => x.L + 1 > 0).ToList().Select(x => x.Id).ToList());
        Assert.Equal([2], rows.Where(x => x.NI * 2 + 1 == null).ToList().Select(x => x.Id).Where(id => id == 2).ToList());
        Assert.Equal([3], rows.Where(x => x.L / 2L * 2L == 4).ToList().Select(x => x.Id).ToList());
    }

    [ConformanceFact]
    public void ManyCalculationsInOneFilterAreNotNestedTooDeep()
    {
        var model = Model((1, 1, 1), (2, null, 20), (3, 3, 30));
        using var space = Open(model);
        IQueryable<BstSum> rows = space.Query<BstSum>().Where(x => x.I < 3);
        for (var i = 0; i < 15; i++)
        {
            var step = i;
            rows = rows.Where(x => x.L + step > 10);
        }
        Assert.Equal([2], rows.ToList().Select(x => x.Id).ToList());
    }

    [ConformanceFact]
    public void ABulkStatementChangesNoRowWhenItsFilterLeaves64Bits()
    {
        var model = AtTheLimit();
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Overflows(() => rows.Where(x => x.L + 1 > 0).ExecuteDelete());
        Overflows(() => rows.Where(x => (x.L + 1) - 1 != x.L).ExecuteDelete());
        Overflows(() => rows.Where(x => x.L * 2 > 0).ExecuteUpdate(s => s.Set(x => x.I, 100)));
        using var read = Open(model);
        Assert.Equal([1, 2, 3], read.Query<BstSum>().OrderBy(x => x.Id).ToList().Select(x => x.I).ToList());
    }

    [ConformanceFact]
    public async Task AStreamFailsInTheMiddle()
    {
        var model = Model([.. Enumerable.Range(1, 600).Select(i => (i, (int?)i, i == 600 ? long.MaxValue : i))]);
        using var space = Open(model);
        var query = space.Query<BstSum>().OrderBy(x => x.Id).Where(x => x.L + 1 > 0);
        var seen = 0;
        Overflows(() =>
        {
            foreach (var _ in query.AsEnumerable())
                seen++;
        });
        Assert.InRange(seen, 0, 599);
        await OverflowsAsync(async () =>
        {
            await foreach (var _ in query.AsAsyncEnumerable())
            {
            }
        });
        Assert.Equal(600, space.Query<BstSum>().Count());
    }

    [ConformanceFact]
    public void AnIntCalculationPast32BitsIsTheSameInAFilterThatOnlyWidens()
    {
        var model = Model((2_000_000_000, null, 2_000_000_000));
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().Count(x => (long)x.I * 2 == 4_000_000_000L));
        Assert.Equal(1, space.Query<BstSum>().Count(x => x.L * 2 > int.MaxValue));
    }
}
