using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <c>IN</c> lists (card P1.F5e.10): <c>list.Contains(x.Field)</c> in a LINQ query and the in-list form of <see cref="SpoFilter"/>, on every provider, with
/// the answer of LINQ to Objects as the expectation. Uses the <see cref="Product"/> rows of the query suite.
/// </summary>
public abstract class QueryInListTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Base = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private List<Product> _seed = [];

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<QueryModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenSeeded()
    {
        var space = Open();
        string[] names = ["alpha", "beta", "Alpha", "gamma", "O'Brien", "", "delta", "x'; DROP TABLE Product; --", "a%b", "/* c */ OR 1=1"];
        int?[] ratings = [5, null, 3, 5, null, 1, 3, 2, null, 4];
        string?[] notes = ["a%b", "a_b", "back\\slash", "it's", "' OR 1=1 --", null, "100%", null, "semi;colon", "-- c"];
        _seed = [];
        for (var i = 0; i < names.Length; i++)
        {
            _time.Now = _time.Now.AddSeconds(1);
            var product = space.CreateObject<Product>();
            product.Name = names[i];
            product.Qty = i + 1;
            product.Rating = ratings[i];
            product.Active = i % 2 == 0;
            product.Note = notes[i];
            product.Level = i % 3 == 0 ? Tier.Gold : Tier.Basic;
            product.Stamp = Base.AddDays(i);
            product.Weight = i + 0.5;
            product.Price = i + 1;
            product.Seen = DateTimeOffset.UnixEpoch;
            _seed.Add(product);
        }
        space.CommitChanges();
        space.Dispose();
        return Open();
    }

    private static List<string> Names(IEnumerable<Product> rows) => [.. rows.Select(p => p.Name).Order(StringComparer.Ordinal)];

    private void Matches(
        ISpoObjectSpace space,
        System.Linq.Expressions.Expression<Func<Product, bool>> predicate,
        Func<Product, bool>? inMemory = null)
    {
        var expected = Names(_seed.Where(inMemory ?? predicate.Compile()));
        Assert.Equal(expected, Names(space.Query<Product>().Where(predicate).ToList()));
        Assert.Equal(expected.Count, space.Query<Product>().Count(predicate));
        Assert.Equal(expected.Count > 0, space.Query<Product>().Any(predicate));
    }

    [ConformanceFact]
    public void AListOfPromotedNumbersDoesNotMatchRoundedIntegers()
    {
        using var space = OpenSeeded();
        double[] fractional = [3.5, 5.5, -0.5, 5_000_000_000.0];
        double[] mixed = [2, 3.5, 5];
        double?[] nullable = [null, 3.5, 5];
        Matches(space, x => fractional.Contains(x.Qty), x => fractional.Contains(x.Qty));
        Matches(space, x => mixed.Contains(x.Qty), x => mixed.Contains(x.Qty));
        Matches(space, x => nullable.Contains(x.Rating), x => nullable.Contains(x.Rating));
    }

    [ConformanceFact]
    public void ContainsOverLocalListsMatchesLinqToObjectsForEveryKindOfValue()
    {
        using var space = OpenSeeded();
        int[] quantities = [1, 3, 5, 99];
        List<int> noQuantities = [];
        List<int?> ratings = [5, null, 3];
        List<int?> onlyNull = [null];
        int?[] ratingsWithoutNull = [5, 3];
        Tier[] tiers = [Tier.Gold];
        List<Tier?> nullableTiers = [Tier.Basic, null];
        string[] names = ["alpha", "O'Brien", "", "nobody"];
        HashSet<string?> notes = ["it's", null, "100%"];
        var ids = _seed.Where(p => p.Qty is 2 or 4 or 6).Select(p => p.Id).Append(Guid.NewGuid()).ToArray();
        DateTime[] stamps = [Base.AddDays(1), Base.AddDays(3)];
        double[] weights = [0.5, 2.5, 100];
        bool[] flags = [true];

        // For span-based array expressions, use the same test as an ordinary C# delegate for the in-memory result.
        Matches(space, x => quantities.Contains(x.Qty), x => quantities.Contains(x.Qty));
        Matches(space, x => !quantities.Contains(x.Qty), x => !quantities.Contains(x.Qty));
        Matches(space, x => noQuantities.Contains(x.Qty));
        Matches(space, x => !noQuantities.Contains(x.Qty));
        Matches(space, x => ratings.Contains(x.Rating));
        Matches(space, x => !ratings.Contains(x.Rating));
        Matches(space, x => onlyNull.Contains(x.Rating));
        Matches(space, x => !onlyNull.Contains(x.Rating));
        Matches(space, x => ratingsWithoutNull.Contains(x.Rating), x => ratingsWithoutNull.Contains(x.Rating));
        Matches(space, x => !ratingsWithoutNull.Contains(x.Rating), x => !ratingsWithoutNull.Contains(x.Rating));
        Matches(space, x => tiers.Contains(x.Level), x => tiers.Contains(x.Level));
        Matches(space, x => nullableTiers.Contains(x.Level));
        Matches(space, x => names.Contains(x.Name), x => names.Contains(x.Name));
        Matches(space, x => !names.Contains(x.Name), x => !names.Contains(x.Name));
        Matches(space, x => notes.Contains(x.Note));
        Matches(space, x => !notes.Contains(x.Note));
        Matches(space, x => ids.Contains(x.Id), x => ids.Contains(x.Id));
        Matches(space, x => !ids.Contains(x.Id), x => !ids.Contains(x.Id));
        Matches(space, x => stamps.Contains(x.Stamp), x => stamps.Contains(x.Stamp));
        Matches(space, x => weights.Contains(x.Weight), x => weights.Contains(x.Weight));
        Matches(space, x => flags.Contains(x.Active), x => flags.Contains(x.Active));
        Matches(space, x => Enumerable.Contains(names, x.Name));
        Matches(space, x => quantities.ToList().Contains(x.Qty));
        Matches(space, x => (quantities.Contains(x.Qty) || x.Active) && !ratings.Contains(x.Rating), x => (quantities.Contains(x.Qty) || x.Active) && !ratings.Contains(x.Rating));
        Matches(space, x => quantities.Contains(x.Qty) && names.Contains(x.Name), x => quantities.Contains(x.Qty) && names.Contains(x.Name));
        Matches(space, x => quantities.Contains(x.Qty) || names.Contains(x.Name) || notes.Contains(x.Note), x => quantities.Contains(x.Qty) || names.Contains(x.Name) || notes.Contains(x.Note));
    }

    [ConformanceFact]
    public void ListValuesAreDataEvenWhenTheyLookLikeSql()
    {
        using var space = OpenSeeded();
        string[] hostile = ["x'; DROP TABLE Product; --", "' OR 1=1 --", "a%b", "a_b", "/* c */ OR 1=1", "\"; SELECT 1; --", "O'Brien"];
        Matches(space, x => hostile.Contains(x.Name), x => hostile.Contains(x.Name));
        Matches(space, x => hostile.Contains(x.Note), x => hostile.Contains(x.Note));
        Matches(space, x => !hostile.Contains(x.Name), x => !hostile.Contains(x.Name));
        Assert.Equal(["/* c */ OR 1=1", "O'Brien", "a%b", "x'; DROP TABLE Product; --"], Names(space.Query<Product>().Where(x => hostile.Contains(x.Name)).ToList()));
        // The table is still there and holds every row.
        Assert.Equal(_seed.Count, space.Query<Product>().Count());
    }

    [ConformanceFact]
    public void TheSameShapeWithAnotherListIsNeverServedFromAnEarlierOne()
    {
        using var space = OpenSeeded();
        foreach (var list in new[] { new[] { 1, 2 }, [3], [1, 2, 3, 4, 5, 6, 7], [], [99], [2, 2, 2] })
        {
            var values = list;
            Matches(space, x => values.Contains(x.Qty), x => values.Contains(x.Qty));
        }
    }

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2_000)]
    [InlineData(50_000)]
    public void KeyListsReturnExactRowsWithinTheParameterBudget(int size)
    {
        using var space = OpenSeeded();
        // These deterministic keys have version 0; the seeded Product keys have version 7.
        var keys = Enumerable.Range(1, size).Select(i => new Guid(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)).ToList();
        var expected = new[] { _seed[1].Id, _seed[6].Id }.Take(Math.Min(size, 2)).ToArray();
        if (expected.Length > 0)
            keys[0] = expected[0];
        if (expected.Length == 2)
            keys[^1] = expected[1];

        var query = space.Query<Product>().Where(product => keys.Contains(product.Id)).OrderBy(product => product.Qty);
        Assert.Equal(expected, query.ToList().Select(product => product.Id));

        var provider = NewProvider();
        var sql = query.ToSqlString();
        if (size == 0)
            Assert.Empty(sql.Parameters);
        else if (provider.Name == "PostgreSQL")
        {
            Assert.Single(sql.Parameters);
            Assert.Contains("ANY(", sql.Text, StringComparison.Ordinal);
        }
        else if (size > provider.MaxParameters)
        {
            Assert.Single(sql.Parameters);
            Assert.Contains(provider.Name == "SQLite" ? "json_each(" : "OPENJSON(", sql.Text, StringComparison.Ordinal);
        }
        else
            Assert.InRange(sql.Parameters.Count, size, provider.MaxParameters);
    }

    [ConformanceFact]
    public void TheInListFormOfSpoFilterMatchesLinqToObjects()
    {
        using var space = OpenSeeded();
        int[] quantities = [1, 3, 5];
        List<int?> ratings = [5, null];
        string[] names = ["alpha", "x'; DROP TABLE Product; --"];

        foreach (var (filter, predicate) in new (SpoFilter, Func<Product, bool>)[]
        {
            (SpoFilter.FromLambda<Product>(x => quantities.Contains(x.Qty)), x => quantities.Contains(x.Qty)),
            (SpoFilter.FromLambda<Product>(x => ratings.Contains(x.Rating)), x => ratings.Contains(x.Rating)),
            (SpoFilter.FromLambda<Product>(x => !names.Contains(x.Name)), x => !names.Contains(x.Name)),
            (SpoFilter.Parse<Product>("Qty in (1, 3, 5)"), x => quantities.Contains(x.Qty)),
            (SpoFilter.Parse<Product>("Name in ('alpha', 'x''; DROP TABLE Product; --')"), x => names.Contains(x.Name)),
            (SpoFilter.Parse<Product>("Rating in (5, null)"), x => ratings.Contains(x.Rating)),
            (SpoFilter.Parse<Product>("not Qty in (1, 3, 5)"), x => !quantities.Contains(x.Qty)),
        })
            Assert.Equal(Names(_seed.Where(predicate)), Names(space.Query<Product>().Where(filter).ToList()));
    }

    // Fillers that match no row, so that a list is longer than any provider's parameter limit (card P1.F5e.10b: it then goes as one parameter).
    private int Beyond() => NewProvider().MaxParameters + 10;

    private List<T> Long<T>(Func<int, T> filler, params T[] wanted) => [.. Enumerable.Range(1, Beyond()).Select(filler), .. wanted];

    [ConformanceFact]
    public void ALongListMatchesLinqToObjectsForEveryKindOfValue()
    {
        using var space = OpenSeeded();
        var quantities = Long(i => i + 1000, 1, 3, 5, 3);
        var ratings = Long<int?>(i => i + 1000, 5, null, 3);
        var names = Long(i => "filler " + i, "alpha", "O'Brien", "", "nobody", "alpha");
        var notes = Long<string?>(i => "filler " + i, "it's", null, "100%");
        var ids = Long(_ => Guid.CreateVersion7(), [.. _seed.Where(p => p.Qty is 2 or 4 or 6).Select(p => p.Id)]);
        var stamps = Long(i => Base.AddYears(5).AddSeconds(i), Base.AddDays(1), Base.AddDays(3));

        Matches(space, x => quantities.Contains(x.Qty));
        Matches(space, x => !quantities.Contains(x.Qty));
        Matches(space, x => ratings.Contains(x.Rating));
        Matches(space, x => !ratings.Contains(x.Rating));
        Matches(space, x => names.Contains(x.Name));
        Matches(space, x => !names.Contains(x.Name));
        Matches(space, x => notes.Contains(x.Note));
        Matches(space, x => !notes.Contains(x.Note));
        Matches(space, x => ids.Contains(x.Id));
        Matches(space, x => !ids.Contains(x.Id));
        Matches(space, x => stamps.Contains(x.Stamp));
        Matches(space, x => (quantities.Contains(x.Qty) || x.Active) && names.Contains(x.Name));
        Assert.Equal(9, space.Query<Product>().Where(x => quantities.Contains(x.Qty)).Sum(x => x.Qty));
    }

    [ConformanceFact]
    public void ListsThatOnlyTogetherPassTheLimitStillRun()
    {
        using var space = OpenSeeded();
        var count = NewProvider().MaxParameters / 2 + 5;
        List<int> quantities = [.. Enumerable.Range(1000, count), 1, 2, 3];
        List<string> names = [.. Enumerable.Range(0, count).Select(i => "filler " + i), "alpha", "beta"];
        List<int?> ratings = [.. Enumerable.Range(1000, count).Select(i => (int?)i), 5];

        Matches(space, x => quantities.Contains(x.Qty) && names.Contains(x.Name) && ratings.Contains(x.Rating));
        Matches(space, x => quantities.Contains(x.Qty) && !names.Contains(x.Name));
    }

    [ConformanceFact]
    public void AListOfAHundredThousandValuesReturnsTheRightRows()
    {
        using var space = OpenSeeded();
        List<int> quantities = [.. Enumerable.Range(1000, 100_000), 2, 7];
        List<string> names = [.. Enumerable.Range(0, 100_000).Select(i => "filler " + i), "gamma"];
        List<Guid> ids = [.. Enumerable.Range(0, 100_000).Select(_ => Guid.CreateVersion7()), _seed[6].Id];

        Matches(space, x => quantities.Contains(x.Qty));
        Matches(space, x => names.Contains(x.Name));
        Matches(space, x => ids.Contains(x.Id));
    }

    [ConformanceFact]
    public void ValuesOfALongListStayDataAlsoWhenTheyBreakJsonOrSql()
    {
        using var space = OpenSeeded();
        string[] hostile =
        [
            "x'; DROP TABLE Product; --", "' OR 1=1 --", "/* c */ OR 1=1", "O'Brien", "a%b", "\"", "\\", "]", "[\"alpha\"]", "alpha\",\"beta", "}{",
            "alpha ", "ALPHA ", "\u2028", "\u010d\u017e\U0001F600", "$.x", new string('z', 20_000),
        ];
        var names = Long(i => "filler " + i, hostile);

        Matches(space, x => names.Contains(x.Name));
        Matches(space, x => !names.Contains(x.Name));
        Matches(space, x => names.Contains(x.Note!));
        Assert.Equal(["/* c */ OR 1=1", "O'Brien", "a%b", "x'; DROP TABLE Product; --"], Names(space.Query<Product>().Where(x => names.Contains(x.Name)).ToList()));
        Assert.Equal(_seed.Count, space.Query<Product>().Count());

        // Every one of them round-trips: a row that holds it is found by the long list.
        foreach (var value in hostile)
        {
            var added = space.CreateObject<Product>();
            (added.Name, added.Note, added.Seen, added.Stamp) = (value, "round-trip", DateTimeOffset.UnixEpoch, Base);
        }
        space.CommitChanges();
        Assert.Equal(hostile.Order(StringComparer.Ordinal), space.Query<Product>().Where(x => x.Note == "round-trip" && names.Contains(x.Name)).ToList().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [ConformanceFact]
    public void ANulInALongListBehavesAsInAShortOne()
    {
        using var space = OpenSeeded();
        var longList = Long(i => "filler " + i, "al\0pha", "alpha");
        if (NulRefused)
        {
            ThrowsValueError(() => space.Query<Product>().Where(x => longList.Contains(x.Name)).ToList());
            return;
        }
        var added = space.CreateObject<Product>();
        (added.Name, added.Seen, added.Stamp) = ("al\0pha", DateTimeOffset.UnixEpoch, Base);
        space.CommitChanges();
        Assert.Equal(["al\0pha", "alpha"], Names(space.Query<Product>().Where(x => longList.Contains(x.Name)).ToList()));
    }

    [ConformanceFact]
    public void DecimalsOfALongListAreExact()
    {
        using var space = new SpoModelBuilder().AddModule<QueryModule>().UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })
            .Build(NewProvider()).OpenObjectSpace(Db);
        foreach (var (name, price) in new[] { ("exact", 12345678901234.5678m), ("next", 12345678901234.5679m), ("small", 0.0001m), ("negative", -0.0001m) })
        {
            var product = space.CreateObject<Product>();
            (product.Name, product.Price, product.Seen, product.Stamp) = (name, price, DateTimeOffset.UnixEpoch, Base);
        }
        space.CommitChanges();
        var prices = Long(i => 1000m + i, 12345678901234.5678m, -0.0001m);

        Assert.Equal(["exact", "negative"], Names(space.Query<Product>().Where(x => prices.Contains(x.Price)).ToList()));
        Assert.Equal(["next", "small"], Names(space.Query<Product>().Where(x => !prices.Contains(x.Price)).ToList()));
    }

    [ConformanceFact]
    public void ABulkDeleteTakesALongList()
    {
        using var space = OpenSeeded();
        var quantities = Long(i => i + 1000, 2, 4);

        Assert.Equal(2, space.Query<Product>().Where(x => quantities.Contains(x.Qty)).ExecuteDelete());
        Assert.Equal(_seed.Count - 2, space.Query<Product>().Count());
    }

    [ConformanceFact]
    public void ALongListOfAFloatingPointColumnRunsAsAnArrayOrIsRefused()
    {
        using var space = OpenSeeded();
        var weights = Long(i => i + 1000.5, 0.5, 2.5);
        if (NewProvider().Name == "PostgreSQL")
        {
            Matches(space, x => weights.Contains(x.Weight));
            return;
        }
        // The text form of a float is not promised to read back to the same bits: refused, nothing is sent, nothing is evaluated on the client.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().Where(x => weights.Contains(x.Weight)).ToList());
        Assert.Equal(_seed.Count, space.Query<Product>().Count());
    }

    [ConformanceFact]
    public void WhatAListCannotDoIsRefusedAndNeverRunsInMemory()
    {
        using var space = OpenSeeded();
        byte[][] photos = [[1]];
        int[] quantities = [1];
        string[] alpha = ["alpha"];

        foreach (var (label, run) in new (string, Func<object>)[]
        {
            ("bytes", () => space.Query<Product>().Where(x => photos.Contains(x.Photo!)).ToList()),
            // A list that depends on the row is not a local list.
            ("row-dependent list", () => space.Query<Product>().Where(x => new[] { x.Qty, 2 }.Contains(x.Qty)).ToList()),
            // A comparer cannot go to the database.
            ("comparer", () => space.Query<Product>().Where(x => alpha.Contains(x.Name, StringComparer.OrdinalIgnoreCase)).ToList()),
            ("arithmetic on the item", () => space.Query<Product>().Where(x => quantities.Contains(x.Qty + 1)).ToList()),
            // A text is not a list of characters.
            ("text", () => space.Query<Product>().Where(x => "abc".Contains(x.Name)).ToList()),
        })
        {
            var failure = Record.Exception(() => run());
            Assert.True(failure is SpoQueryNotSupportedException, $"{label}: {failure?.GetType().Name ?? "no exception"}");
        }
    }
}
