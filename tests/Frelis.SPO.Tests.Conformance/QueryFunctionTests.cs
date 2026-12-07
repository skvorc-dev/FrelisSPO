using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class QueryFunctionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Day = new(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
    private const string Hostile = "x' OR 1=1; --";

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void ScalarFiltersAgreeWithLinqAndTheInMemoryPredicate(SpoDateTimeFormat dates)
    {
        var model = Seeded(dates);
        using var space = Open(model);
        var all = space.Query<EqRow>().ToList();
        var cases = new (Expression<Func<EqRow, bool>> Predicate, int[] Tags)[]
        {
            (r => r.Note!.ToUpper() == "Ä", [2]),
            (r => r.Note!.ToLower() == "ß", [3]),
            (r => r.Note!.ToLowerInvariant() == "i", [6]),
            (r => r.Note!.ToUpperInvariant() == "ß", [3]),
            (r => r.Note!.Length == 4, [1]),
            (r => r.Note!.Trim() == Hostile, [4]),
            (r => r.Note!.Trim().Length == 2, [1]),
            (r => r.Note!.ToUpper() == null, [0]),
            (r => r.Moment!.Value.Year == 2026 && r.Moment.Value.Month == 12 && r.Moment.Value.Day == 5, [1]),
            (r => r.Moment!.Value.Hour == 23 && r.Moment.Value.Minute == 59 && r.Moment.Value.Second == 59, [1]),
            (r => r.Moment!.Value.Date == Day, [1]),
            (r => r.OnDay!.Value.Day == 5 && r.AtTime!.Value.Second == 59, [1]),
        };

        foreach (var (predicate, tags) in cases)
        {
            var filter = SpoFilter.FromLambda(predicate);
            var roundTrip = SpoFilter.FromJson<EqRow>(filter.ToJson());
            Assert.Equal(filter, roundTrip);
            Assert.DoesNotContain(Hostile, filter.ToString(), StringComparison.Ordinal);
            Assert.Equal(tags, space.Query<EqRow>().Where(predicate).ToList().Select(r => r.Tag).Order().ToArray());
            Assert.Equal(tags, space.Query<EqRow>().Where(roundTrip).ToList().Select(r => r.Tag).Order().ToArray());
            Assert.Equal(tags, all.Where(roundTrip.ToPredicate<EqRow>(model, space.Context)).Select(r => r.Tag).Order().ToArray());
        }
    }

    [ConformanceFact]
    public void AFunctionCanOrderRowsAndBreakTiesWithASecondKey()
    {
        using var space = Open(Seeded());
        var tags = space.Query<EqRow>().OrderBy(r => r.Note!.Length).ThenByDescending(r => r.Tag)
            .Select(r => r.Tag).ToList();
        Assert.Equal([0, 6, 5, 3, 2, 1, 4], tags);
    }

    private SpoModel Seeded(SpoDateTimeFormat dates = SpoDateTimeFormat.Ticks)
    {
        var model = new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
            .UseStorageFormats(new SpoStorageFormats { DateTime = dates })
            .Build(NewProvider());
        using var space = Open(model);
        string?[] values = [null, "😀  ", "ä", "ß", "\t" + Hostile + "\u2003", "b", "I"];
        for (var i = 0; i < values.Length; i++)
        {
            var row = space.CreateObject<EqRow>();
            row.Tag = i;
            row.Title = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.Note = values[i];
            if (i != 1)
                continue;
            row.Moment = Day.AddDays(1).AddTicks(-10);
            row.OnDay = DateOnly.FromDateTime(Day);
            row.AtTime = TimeOnly.FromDateTime(row.Moment.Value);
        }
        space.CommitChanges();
        return model;
    }
}
