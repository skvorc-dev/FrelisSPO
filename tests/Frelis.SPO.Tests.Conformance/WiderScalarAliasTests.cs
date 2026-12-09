using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0195f0a2-0000-7000-8000-000000000331")]
public partial class WiderAliasEntry : SPOLiteObject<int>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public string? Suffix { get => field; set => SetPropertyValue(nameof(Suffix), ref field, value); }
    [SpoField(3)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
    [SpoField(4)] public DateTime Moment { get => field; set => SetPropertyValue(nameof(Moment), ref field, value); }
    [SpoField(5)] public DateOnly Calendar { get => field; set => SetPropertyValue(nameof(Calendar), ref field, value); }
    [SpoField(6)] public TimeOnly Clock { get => field; set => SetPropertyValue(nameof(Clock), ref field, value); }

    [SpoAlias] public string Caption => Title.Trim() + Suffix;
    [SpoAlias] public int Width => Caption.Length;
    [SpoAlias] public int Third => Count / 3;
    [SpoAlias] public DateTime Day => Moment.Date;
    [SpoAlias] public int Year => Moment.Year;
    [SpoAlias] public int Month => Moment.Month;
    [SpoAlias] public int DayOfMonth => Moment.Day;
    [SpoAlias] public int Hour => Moment.Hour;
    [SpoAlias] public int Minute => Moment.Minute;
    [SpoAlias] public int Second => Moment.Second;
    [SpoAlias] public int CalendarYear => Calendar.Year;
    [SpoAlias] public int DatePart => Calendar.Month;
    [SpoAlias] public int CalendarDay => Calendar.Day;
    [SpoAlias] public int ClockHour => Clock.Hour;
    [SpoAlias] public int ClockMinute => Clock.Minute;
    [SpoAlias] public int TimePart => Clock.Second;
    [SpoAlias] public bool Wide => Width >= 3;
}

public sealed class WiderScalarAliasModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WiderAliasEntry.SpoMetadata];
}

public abstract class WiderScalarAliasTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void ScalarAliasesMatchTheirClrValuesAndSortInAServerCollection()
    {
        var model = new SpoModelBuilder().AddModule<WiderScalarAliasModule>().Build(NewProvider());
        using var space = Open(model);
        WiderAliasEntry Row(int id, string title, string? suffix, int count, DateTime moment)
        {
            var row = space.CreateObject<WiderAliasEntry>(id);
            (row.Title, row.Suffix, row.Count, row.Moment) = (title, suffix, count, moment);
            row.Calendar = DateOnly.FromDateTime(moment);
            row.Clock = TimeOnly.FromDateTime(moment);
            return row;
        }
        var now = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        var expected = new[]
        {
            Row(1, "\u00a0💡  ", null, int.MinValue, now),
            Row(2, "  A\t", "B ", -5, now.AddSeconds(1)),
            Row(3, "   ", null, 0, now.AddDays(-1)),
            Row(4, " X ", "yz", int.MaxValue, now),
        };
        space.CommitChanges();
        var query = space.Query<WiderAliasEntry>();
        void MatchValues<T>(System.Linq.Expressions.Expression<Func<WiderAliasEntry, T>> projection) =>
            Assert.Equal(expected.Select(projection.Compile()), query.OrderBy(row => row.Id).Select(projection));

        MatchValues(row => new
        {
            row.Caption, row.Width, row.Third, row.Day, row.Year, row.Month, row.DayOfMonth, row.Hour, row.Minute, row.Second,
            row.CalendarYear, row.DatePart, row.CalendarDay, row.ClockHour, row.ClockMinute, row.TimePart,
        });

        var parsed = SpoFilter.Parse<WiderAliasEntry>("Wide");
        var filter = SpoFilter.FromJson<WiderAliasEntry>(parsed.ToJson());
        var evaluate = filter.ToPredicate<WiderAliasEntry>(model, space.Context);
        var expectedWide = expected.Where(row => row.Wide).Select(row => row.Id).ToArray();
        Assert.Equal(expectedWide, expected.Where(evaluate).Select(row => row.Id).ToArray());
        Assert.Equal(expectedWide, query.Where(filter).OrderBy(row => row.Id).Select(row => row.Id).ToArray());

        using var rows = space.CreateServerCollection<WiderAliasEntry>(q => q.OrderBy(row => row.Third), pageSize: 2);
        Assert.Equal(expected.Length, rows.Count);
        Assert.Equal(expected.OrderBy(row => row.Third).Select(row => row.Id), rows.Select(row => row.Id));
        rows.Sort("Third desc");
        Assert.Equal(expected.OrderByDescending(row => row.Third).Select(row => row.Id), rows.Select(row => row.Id));
        var cursorFailure = Assert.Throws<SpoQueryNotSupportedException>(() => query.OrderBy(row => row.Third).ToPageAfter(null, 2));
        Assert.Equal("SPO1013", cursorFailure.Code);

        const string input = "x' OR 1=1; --";
        Assert.Throws<SpoFilterSyntaxException>(() => query.OrderBy("Caption; --").ToList());
        var filtered = query.Where(row => row.Caption == input);
        Assert.DoesNotContain(input, filtered.ToSqlString().Text, StringComparison.Ordinal);
        Assert.Empty(filtered);
    }
}
