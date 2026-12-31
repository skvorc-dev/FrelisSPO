using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5dfa0be0-f528-42b9-8de4-8d9ea445e112")]
public partial class Visit : SPOBaseObject
{
    [SpoField(1)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(2)] public TimeOnly Start { get => field; set => SetPropertyValue(nameof(Start), ref field, value); }
    [SpoField(3)] public DateOnly? Planned { get => field; set => SetPropertyValue(nameof(Planned), ref field, value); }
    [SpoField(4)] public TimeOnly? Ends { get => field; set => SetPropertyValue(nameof(Ends), ref field, value); }
}

public sealed class VisitModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Visit.SpoMetadata];
}

/// <summary>DateOnly and TimeOnly as plain properties, nullable included, on every provider (D-65).</summary>
public abstract class DateOnlyTimeOnlyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // Whole microseconds, so PostgreSQL time and date can hold the value exactly.
    private static readonly TimeOnly Morning = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1_234_560));
    private static readonly TimeOnly LastMicrosecond = new TimeOnly(23, 59, 59, 999).Add(TimeSpan.FromTicks(9_990));

    private ISpoObjectSpace Open(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<VisitModule>().UseSchemaMode(mode).Build(NewProvider()).OpenObjectSpace(Db);

    private static Visit NewVisit(ISpoObjectSpace space, DateOnly day, TimeOnly start, DateOnly? planned = null, TimeOnly? ends = null)
    {
        var created = space.CreateObject<Visit>();
        created.Day = day;
        created.Start = start;
        created.Planned = planned;
        created.Ends = ends;
        return created;
    }

    private static List<Visit> Seed(ISpoObjectSpace space) =>
    [
        NewVisit(space, new DateOnly(2026, 1, 5), new TimeOnly(9, 0), new DateOnly(2026, 3, 1), new TimeOnly(10, 30)),
        NewVisit(space, new DateOnly(2026, 12, 31), Morning, null, null),
        NewVisit(space, new DateOnly(2025, 6, 15), new TimeOnly(0, 0), new DateOnly(2027, 2, 2), LastMicrosecond),
        NewVisit(space, new DateOnly(2026, 1, 5), new TimeOnly(8, 15, 30), null, new TimeOnly(8, 45)),
        NewVisit(space, DateOnly.MinValue, TimeOnly.MinValue, DateOnly.MaxValue, LastMicrosecond),
        NewVisit(space, DateOnly.MaxValue, LastMicrosecond, null, null),
    ];

    private static IReadOnlyList<(DateOnly Day, TimeOnly Start, DateOnly? Planned, TimeOnly? Ends)> Shape(IEnumerable<Visit> visits) =>
        visits.Select(v => (v.Day, v.Start, v.Planned, v.Ends)).ToList();

    [ConformanceFact]
    public void RoundTripsDateOnlyAndTimeOnlyIncludingNullsAndBoundaries()
    {
        List<Visit> seeded;
        using (var space = Open())
        {
            seeded = Seed(space);
            space.CommitChanges();
        }

        using var check = Open();
        var loaded = check.Query<Visit>().ToList();
        Assert.Equal(seeded.Count, loaded.Count);
        foreach (var visit in seeded)
        {
            var back = check.GetObjectByKey<Visit>(visit.Id)!;
            Assert.Equal(visit.Day, back.Day);
            Assert.Equal(visit.Start, back.Start);
            Assert.Equal(visit.Planned, back.Planned);
            Assert.Equal(visit.Ends, back.Ends);
        }
    }

    [ConformanceFact]
    public void QueriesOnDatesAndTimesMatchLinqToObjects()
    {
        List<Visit> seeded;
        using (var space = Open())
        {
            seeded = Seed(space);
            space.CommitChanges();
        }

        using var check = Open();
        var cutoff = new DateOnly(2026, 1, 5);
        var noon = new TimeOnly(12, 0);

        Assert.Equal(Shape(seeded.Where(v => v.Day >= cutoff).OrderBy(v => v.Day).ThenBy(v => v.Start)),
            Shape(check.Query<Visit>().Where(v => v.Day >= cutoff).OrderBy(v => v.Day).ThenBy(v => v.Start).ToList()));
        Assert.Equal(Shape(seeded.Where(v => v.Start < noon).OrderByDescending(v => v.Start).ThenBy(v => v.Day)),
            Shape(check.Query<Visit>().Where(v => v.Start < noon).OrderByDescending(v => v.Start).ThenBy(v => v.Day).ToList()));
        Assert.Equal(Shape(seeded.Where(v => v.Day == cutoff).OrderBy(v => v.Start)),
            Shape(check.Query<Visit>().Where(v => v.Day == cutoff).OrderBy(v => v.Start).ToList()));
        Assert.Equal(Shape(seeded.Where(v => v.Planned != null && v.Planned > cutoff).OrderBy(v => v.Planned)),
            Shape(check.Query<Visit>().Where(v => v.Planned != null && v.Planned > cutoff).OrderBy(v => v.Planned).ToList()));
        Assert.Equal(Shape(seeded.Where(v => v.Ends == null).OrderBy(v => v.Day).ThenBy(v => v.Start)),
            Shape(check.Query<Visit>().Where(v => v.Ends == null).OrderBy(v => v.Day).ThenBy(v => v.Start).ToList()));
    }

    [ConformanceFact]
    public void CalendarFiltersMatchAcrossLeapDayMonthAndYearBoundaries()
    {
        var yearStart = new DateOnly(2024, 1, 1);
        var februaryStart = new DateOnly(2024, 2, 1);
        var leapDay = new DateOnly(2024, 2, 29);
        var marchStart = new DateOnly(2024, 3, 1);
        var nextYearStart = new DateOnly(2025, 1, 1);
        var firstMicrosecond = new TimeOnly(10);
        Guid firstOfYear, firstOfFebruary, beforeLeapDay, leapAtMidnight, leapAtEndOfDay, firstOfMarch, lastOfYear;
        using (var seed = Open())
        {
            NewVisit(seed, yearStart.AddDays(-1), LastMicrosecond);
            firstOfYear = NewVisit(seed, yearStart, TimeOnly.MinValue).Id;
            firstOfFebruary = NewVisit(seed, februaryStart, TimeOnly.MinValue).Id;
            beforeLeapDay = NewVisit(seed, leapDay.AddDays(-1), LastMicrosecond).Id;
            leapAtMidnight = NewVisit(seed, leapDay, TimeOnly.MinValue).Id;
            leapAtEndOfDay = NewVisit(seed, leapDay, LastMicrosecond).Id;
            firstOfMarch = NewVisit(seed, marchStart, TimeOnly.MinValue).Id;
            lastOfYear = NewVisit(seed, nextYearStart.AddDays(-1), LastMicrosecond).Id;
            NewVisit(seed, nextYearStart, TimeOnly.MinValue);
            seed.CommitChanges();
        }

        using var check = Open();
        var visits = check.Query<Visit>().OrderBy(v => v.Day).ThenBy(v => v.Start);
        Assert.Equal([firstOfYear, firstOfFebruary, beforeLeapDay, leapAtMidnight, leapAtEndOfDay, firstOfMarch, lastOfYear],
            visits.Where(v => v.Day >= yearStart && v.Day < nextYearStart).Select(v => v.Id).ToList());
        Assert.Equal([firstOfFebruary, beforeLeapDay, leapAtMidnight, leapAtEndOfDay],
            visits.Where(v => v.Day.Year == 2024 && v.Day.Month == 2).Select(v => v.Id).ToList());
        Assert.Equal(leapAtMidnight, Assert.Single(visits
            .Where(v => v.Day == leapDay && v.Start < firstMicrosecond).Select(v => v.Id).ToList()));
        Assert.Equal(leapAtEndOfDay, Assert.Single(visits
            .Where(v => v.Day == leapDay && v.Start >= LastMicrosecond).Select(v => v.Id).ToList()));
    }

    [ConformanceFact]
    public void MinAndMaxOfDatesAndTimesMatchLinqToObjects()
    {
        List<Visit> seeded;
        using (var space = Open())
        {
            seeded = Seed(space);
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal(seeded.Min(v => v.Day), check.Query<Visit>().Min(v => v.Day));
        Assert.Equal(seeded.Max(v => v.Day), check.Query<Visit>().Max(v => v.Day));
        Assert.Equal(seeded.Min(v => v.Start), check.Query<Visit>().Min(v => v.Start));
        Assert.Equal(seeded.Max(v => v.Start), check.Query<Visit>().Max(v => v.Start));
        Assert.Equal(seeded.Where(v => v.Planned != null).Min(v => v.Planned), check.Query<Visit>().Where(v => v.Planned != null).Min(v => v.Planned));
        Assert.Equal(seeded.Where(v => v.Ends != null).Max(v => v.Ends), check.Query<Visit>().Where(v => v.Ends != null).Max(v => v.Ends));
    }

    [ConformanceFact]
    public void ReopeningInCheckOnlyModeAcceptsTheSchemaItCreated()
    {
        using (var space = Open())
        {
            NewVisit(space, new DateOnly(2026, 11, 6), new TimeOnly(7, 30));
            space.CommitChanges();
        }

        using var check = Open(SpoSchemaMode.CheckOnly);
        Assert.Single(check.Query<Visit>().ToList());
    }

    [ConformanceFact]
    public void SubMicrosecondTimeOnlyIsStoredExactlyOrRejectedNeverRounded()
    {
        var finer = new TimeOnly(10, 0, 0).Add(TimeSpan.FromTicks(1));
        using var space = Open();
        var visit = NewVisit(space, new DateOnly(2026, 11, 6), finer);

        if (Db.TimestampResolutionTicks == 1)
        {
            space.CommitChanges();
            using var check = Open();
            Assert.Equal(finer, check.GetObjectByKey<Visit>(visit.Id)!.Start);
            return;
        }

        var failure = ThrowsValueError(() => space.CommitChanges());
        Assert.Equal("SPO1037", failure.Code);
        Assert.Equal("Start", failure.Column);
    }
}
