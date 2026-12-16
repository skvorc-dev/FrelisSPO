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
    private readonly bool remote = fixture.IsRemote;

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void ScalarFiltersAgreeWithLinqAndTheInMemoryPredicate(SpoDateTimeFormat dates)
    {
        var model = Seeded(dates);
        using var space = Open(model);
        var all = space.Query<EqRow>().ToList();
        // PostgreSQL folds with the database locale. Compare the three evaluation paths only for casing
        // that agrees with .NET across libc and ICU locales.
        (Expression<Func<EqRow, bool>> Predicate, int[] Tags)[] casingCases = model.Provider.Name == "PostgreSQL"
            ?
            [
                (r => r.Note!.ToUpper() == "B", [5]),
                (r => r.Note!.ToUpper().ToLower() == "b", [5]),
                (r => r.Note!.ToUpperInvariant().ToLowerInvariant() == "b", [5]),
                (r => r.Note!.ToUpperInvariant() == "B", [5]),
            ]
            :
            [
                (r => r.Note!.ToUpper() == "Ä", [2]),
                (r => r.Note!.ToLower() == "ß", [3]),
                (r => r.Note!.ToLowerInvariant() == "i", [6]),
                (r => r.Note!.ToUpperInvariant() == "ß", [3]),
            ];
        (Expression<Func<EqRow, bool>> Predicate, int[] Tags)[] cases =
        [
            .. casingCases,
            (r => r.Note!.Length == 4, [1]),
            (r => r.Note!.Trim() == Hostile, [4]),
            (r => r.Note!.Trim().Length == 2, [1]),
            (r => r.Note!.ToUpper() == null, [0]),
            (r => r.Moment!.Value.Year == 2026 && r.Moment.Value.Month == 12 && r.Moment.Value.Day == 5, [1]),
            (r => r.Moment!.Value.Hour == 23 && r.Moment.Value.Minute == 59 && r.Moment.Value.Second == 59, [1]),
            (r => r.Moment!.Value.Date == Day, [1]),
            (r => r.OnDay!.Value.Day == 5 && r.AtTime!.Value.Second == 59, [1]),
        ];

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

    [ConformanceFact]
    public void ArithmeticMatchesLinqSavedFiltersAndMemory()
    {
        var model = Seeded();
        using var space = Open(model);
        var all = space.Query<EqRow>().ToList();
        var cases = new (Expression<Func<EqRow, bool>> Predicate, int[] Tags)[]
        {
            (r => (r.Tag + 2) * 3 == 15, [3]),
            (r => (r.Tag - 4) / 3 == -1, [0, 1]),
            (r => (r.Tag - 4) % 3 == -1, [0, 3]),
        };
        foreach (var (predicate, tags) in cases)
        {
            var filter = SpoFilter.FromLambda(predicate);
            var saved = SpoFilter.FromJson<EqRow>(filter.ToJson());
            Assert.Equal(filter, saved);
            Assert.Equal(tags, space.Query<EqRow>().Where(predicate).ToList().Select(r => r.Tag).Order().ToArray());
            Assert.Equal(tags, space.Query<EqRow>().Where(saved).ToList().Select(r => r.Tag).Order().ToArray());
            Assert.Equal(tags, all.Where(saved.ToPredicate<EqRow>(model, space.Context)).Select(r => r.Tag).Order().ToArray());
        }
    }

    [ConformanceFact]
    public void ComputedProjectionsReadTypedServerValuesAndRebindCaptures()
    {
        using var space = Open(Seeded());
        var add = 10;
        var query = space.Query<EqRow>().Where(r => r.Tag == 4);
        var selected = query.Select(r => new { r.Tag, Trimmed = r.Note!.Trim(), Length = (int?)r.Note!.Trim().Length, Amount = r.Tag + add });
        var first = selected.ToList().Single();
        Assert.Equal((4, Hostile, (int?)Hostile.Length, 14), (first.Tag, first.Trimmed, first.Length, first.Amount));
        add = 20;
        Assert.Equal(24, selected.ToList().Single().Amount);
    }

    [ConformanceFact]
    public void ComputedGroupKeysWorkLocallyAndRemainRefusedRemotely()
    {
        var model = Seeded();
        using var space = Open(model);
        var groups = space.Query<EqRow>().GroupBy(r => (int?)r.Moment!.Value.Year).Select(g => new { g.Key, Count = g.Count() });
        if (remote)
        {
            var error = Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => groups.ToList());
            Assert.Equal("SPO1216", error.Code);
            return;
        }
        Assert.Equal([(null, 6), ((int?)2026, 1)], groups.ToList().Select(g => (g.Key, g.Count)).OrderBy(g => g.Key).ToArray());
    }

    [ConformanceFact]
    public void ArithmeticRefusesAConversionThatCouldDiscardBits()
    {
        using var space = Open(Seeded());
        Expression<Func<EqRow, bool>> narrows = r => (long)(int)r.Big!.Value + r.Big.Value == 4L;
        Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda(narrows));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(narrows).ToList());
    }

    [ConformanceFact]
    public void FloatingRemainderIsRefusedInSqlAndInMemory()
    {
        var model = Seeded();
        using var space = Open(model);
        var all = space.Query<EqRow>().ToList();
        var filter = SpoFilter.FromLambda<EqRow>(r => r.Ratio % 2d == 0d);
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(filter).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => all.Where(filter.ToPredicate<EqRow>(model, space.Context)).ToList());
    }

    [ConformanceFact]
    public void ZeroDivisionUsesTheDatabaseRuleAndAnObjectPredicateRefusesIt()
    {
        var model = Seeded();
        using var space = Open(model);
        var query = space.Query<EqRow>().Where(r => r.Tag == 1);
        var row = query.ToList().Single();
        var zero = 0;
        var filter = SpoFilter.FromLambda<EqRow>(r => r.Tag / zero > 0);
        Assert.Throws<SpoQueryNotSupportedException>(() => filter.ToPredicate<EqRow>(model, space.Context)(row));
        if (remote)
            return; // Local provider wrappers pin the database's rule; a remote connection does not identify its dialect.
        var divided = query.Select(r => (int?)(r.Tag / zero));
        if (string.Equals(NewProvider().Name, "SQLite", StringComparison.Ordinal))
            Assert.Null(divided.ToList().Single());
        else
            Assert.ThrowsAny<System.Data.Common.DbException>(() => divided.ToList());
    }

    [ConformanceFact]
    public void DecimalArithmeticRequiresAnArithmeticStorageFormat()
    {
        using var space = Open(Seeded());
        var filter = SpoFilter.FromLambda<EqRow>(r => r.Amount + r.Tag > 3m);
        var saved = SpoFilter.FromJson<EqRow>(filter.ToJson());
        Assert.Equal(filter, saved);
        var query = space.Query<EqRow>().Where(saved);
        if (string.Equals(NewProvider().Name, "SQLite", StringComparison.Ordinal))
            Assert.Throws<SpoQueryNotSupportedException>(() => query.ToList());
        else
            Assert.Equal([2, 3, 4, 5, 6], query.ToList().Select(r => r.Tag).Order().ToArray());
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
            row.Ratio = i + 0.5;
            row.Amount = i + 0.25m;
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
