using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5b0d7e42-91c3-4f6a-8d2e-7a41c9e03b55")]
public partial class Product : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(3)] public int? Rating { get => field; set => SetPropertyValue(nameof(Rating), ref field, value); }
    [SpoField(4)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }
    [SpoField(5)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(6)] public Tier Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
    [SpoField(7)] public DateTime Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(8)] public double Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
    [SpoField(9)][SpoPrecision(18, 4)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(10)] public DateTimeOffset Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
    [SpoField(11)] public byte[]? Photo { get => field; set => SetPropertyValue(nameof(Photo), ref field, value); }
}

public sealed class QueryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Product.SpoMetadata];
}

public abstract class QueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Base = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    protected virtual bool HasNativeDecimalAndOffset => NewProvider().Name != "SQLite";

    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    // The seeded products, in key order: the objects of the seeding ObjectSpace, read as plain data by the expectations.
    private List<Product> _seed = [];

    private List<Product> Seed(ISpoObjectSpace space) =>
    [
        P(space, "alpha", 1, 5, true, "a%b", Tier.Basic, 0, 1.5),
        P(space, "beta", 2, null, false, "a_b", Tier.Gold, 1, 2.5),
        P(space, "Alpha", 3, 3, true, "back\\slash", Tier.Basic, 2, 3.5),
        P(space, "gamma", 4, 5, false, "it's", Tier.Gold, 3, 4.5),
        P(space, "O'Brien", 5, null, true, "' OR 1=1 --", Tier.Basic, 4, 5.5),
        P(space, "", 6, 1, false, null, Tier.Gold, 5, 6.5),
        P(space, "delta", 7, 3, true, "100%", Tier.Basic, 6, 7.5),
    ];

    private Product P(ISpoObjectSpace space, string name, int qty, int? rating, bool active, string? note, Tier level, int day, double weight)
    {
        _time.Now = _time.Now.AddSeconds(1); // one key per second, so the key order is the seed order
        var created = space.CreateObject<Product>();
        created.Name = name;
        created.Qty = qty;
        created.Rating = rating;
        created.Active = active;
        created.Note = note;
        created.Level = level;
        created.Stamp = Base.AddDays(day);
        created.Weight = weight;
        created.Price = qty;
        created.Seen = DateTimeOffset.UnixEpoch;
        return created;
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<QueryModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenSeeded()
    {
        var space = Open();
        _seed = Seed(space);
        space.CommitChanges();
        space.Dispose();
        return Open();
    }

    private static List<string> Names(IQueryable<Product> query) => [.. query.ToList().Select(p => p.Name)];

    public static TheoryData<Expression<Func<Product, bool>>> Predicates()
    {
        int min = 3;
        int? none = null;
        int? five = 5;
        var data = new TheoryData<Expression<Func<Product, bool>>>
        {
            x => x.Qty == 3, x => x.Qty != 3, x => x.Qty < 3, x => x.Qty <= 3, x => x.Qty > 3, x => x.Qty >= 3,
            x => 3 < x.Qty, x => x.Qty >= min, x => x.Qty > 2 && x.Qty < 6, x => x.Qty < 2 || x.Qty > 6, x => !(x.Qty == 3),
            x => x.Rating == 5, x => x.Rating != 5, x => x.Rating == null, x => x.Rating != null, x => x.Rating == none, x => x.Rating != none,
            x => x.Rating != five, x => !(x.Rating == five), x => x.Rating < 4, x => !(x.Rating < 4), x => x.Rating > 2,
            x => x.Rating.HasValue, x => !x.Rating.HasValue, x => x.Rating.HasValue && x.Rating.Value == 3,
            x => x.Active, x => !x.Active, x => x.Active == false, x => x.Active && x.Rating == 5,
            x => x.Level == Tier.Gold, x => x.Level != Tier.Gold, x => x.Level > Tier.Basic,
            x => x.Name == "alpha", x => x.Name != "alpha", x => x.Name == "", x => x.Name == "ALPHA",
            x => x.Note == null, x => x.Note != null, x => x.Note == "it's", x => x.Note != "it's",
            x => x.Stamp >= Base.AddDays(3), x => x.Stamp == Base.AddDays(2), x => x.Weight > 3.0,
            x => true, x => false,
            x => x.Name.StartsWith("a", StringComparison.Ordinal), x => x.Name.EndsWith("a"), x => x.Name.Contains("ph"),
            x => x.Name.StartsWith(""), x => x.Name.EndsWith(""), x => x.Name.Contains(""), x => !x.Name.Contains("a"),
            x => x.Name.Contains("ALPHA"), x => x.Name.EndsWith("longer than the value"),
        };
        return data;
    }

    [ConformanceTheory]
    [MemberData(nameof(Predicates))]
    public void WhereMatchesLinqToObjects(Expression<Func<Product, bool>> predicate)
    {
        using var space = OpenSeeded();
        var expected = _seed.Where(predicate.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal);
        var actual = space.Query<Product>().Where(predicate).ToList().Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    [ConformanceTheory]
    [InlineData(2.5)]
    [InlineData(3.5)]
    [InlineData(-0.5)]
    [InlineData(5_000_000_000.0)]
    [InlineData(-5_000_000_000.0)]
    [InlineData(2e19)]
    [InlineData(-2e19)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void PromotedIntegerComparisonsMatchLinqToObjects(double value)
    {
        using var space = OpenSeeded();
        _seed.Add(P(space, "negative", -1, -1, true, null, Tier.Basic, 7, 0));
        _seed.Add(P(space, "zero", 0, 0, true, null, Tier.Basic, 8, 0));
        space.CommitChanges();
        Expression<Func<Product, bool>>[] predicates =
        [
            x => x.Qty == value, x => x.Qty != value, x => x.Qty < value, x => x.Qty <= value, x => x.Qty > value, x => x.Qty >= value,
            x => value == x.Qty, x => value != x.Qty, x => value < x.Qty, x => value <= x.Qty, x => value > x.Qty, x => value >= x.Qty,
            x => x.Rating == value, x => x.Rating != value, x => x.Rating < value, x => x.Rating <= value, x => x.Rating > value, x => x.Rating >= value,
            x => value == x.Rating, x => value != x.Rating, x => value < x.Rating, x => value <= x.Rating, x => value > x.Rating, x => value >= x.Rating,
        ];
        foreach (var predicate in predicates)
        {
            var expected = _seed.Where(predicate.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal);
            var actual = space.Query<Product>().Where(predicate).ToList().Select(p => p.Name).Order(StringComparer.Ordinal);
            Assert.True(expected.SequenceEqual(actual), $"{predicate}, constant {value}: expected {string.Join(',', expected)}, got {string.Join(',', actual)}");
        }
    }

    [ConformanceFact]
    public void AnIntegerColumnComparedWithAnOutOfRangeLongConstantMatchesLinqToObjects()
    {
        using var space = OpenSeeded();
        long limit = 5_000_000_000L;
        Expression<Func<Product, bool>>[] predicates =
        [x => x.Qty < limit, x => x.Qty >= limit, x => limit == x.Qty, x => limit != x.Rating, x => x.Rating < limit];
        foreach (var predicate in predicates)
            Assert.Equal(_seed.Where(predicate.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal),
                space.Query<Product>().Where(predicate).ToList().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [ConformanceFact]
    public void ReusingAPromotedComparisonShapeDoesNotReuseTheRoundedValue()
    {
        using var space = OpenSeeded();
        double value = 3;
        Expression<Func<Product, bool>> predicate = x => x.Qty > value;
        foreach (var next in new[] { 3.0, 3.5, 3.0, 2.5, 3.0 })
        {
            value = next;
            Assert.Equal(_seed.Where(predicate.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal),
                space.Query<Product>().Where(predicate).ToList().Select(p => p.Name).Order(StringComparer.Ordinal));
        }
        Expression<Func<Product, bool>> equality = x => x.Qty == value;
        foreach (var next in new[] { 3.0, 3.5, 3.0 })
        {
            value = next;
            Assert.Equal(_seed.Where(equality.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal),
                space.Query<Product>().Where(equality).ToList().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(_seed.SingleOrDefault(equality.Compile())?.Id, space.FindObject<Product>(equality)?.Id);
        }
    }

    [ConformanceFact]
    public void PromotedIntegerSinglePrecisionRefusesTheAmbiguousRange()
    {
        using var space = OpenSeeded();
        float value = 3.5f;
        Expression<Func<Product, bool>> predicate = x => x.Qty > value;
        Assert.Equal(_seed.Where(predicate.Compile()).Select(p => p.Name).Order(StringComparer.Ordinal),
            space.Query<Product>().Where(predicate).ToList().Select(p => p.Name).Order(StringComparer.Ordinal));
        value = 16_777_216f;
        var queryError = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().Where(predicate).ToList());
        var filterError = Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda(predicate));
        Assert.Equal("SPO1013", queryError.Code);
        Assert.Equal(queryError.Code, filterError.Code);
    }

    [ConformanceFact]
    public void NarrowingTheColumnNeverSilentlyChangesTheComparison()
    {
        using var space = OpenSeeded();
        Expression<Func<Product, bool>> predicate = x => (int)x.Weight == 3;
        var queryError = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().Where(predicate).ToList());
        var filterError = Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda(predicate));
        Assert.Equal("SPO1013", queryError.Code);
        Assert.Equal(queryError.Code, filterError.Code);
        Assert.Contains(nameof(Product.Weight), filterError.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ChainedWhereCombinesWithAnd()
    {
        using var space = OpenSeeded();
        Assert.Equal(["alpha", "delta"], Names(space.Query<Product>().Where(x => x.Active).Where(x => x.Rating != null).Where(x => x.Qty != 3).OrderBy(x => x.Qty)));
    }

    [ConformanceFact]
    public void ThenByKeepsOrderStable()
    {
        using var space = OpenSeeded();
        Assert.Equal(["alpha", "Alpha", "O'Brien", "delta", "beta", "gamma", ""],
            Names(space.Query<Product>().OrderByDescending(x => x.Active).ThenBy(x => x.Qty)));
        Assert.Equal(["delta", "O'Brien", "Alpha", "alpha", "", "gamma", "beta"],
            Names(space.Query<Product>().OrderByDescending(x => x.Active).ThenByDescending(x => x.Qty)));
    }

    [ConformanceFact]
    public void OrderByAndThenByUseColumns()
    {
        using var space = OpenSeeded();
        Assert.Equal(["O'Brien", "beta", "", "delta", "Alpha", "gamma", "alpha"],
            Names(space.Query<Product>().OrderBy(x => x.Rating).ThenByDescending(x => x.Qty)));
        Assert.Equal(["Alpha", "alpha", "beta"], Names(space.Query<Product>().Where(x => x.Qty < 4).OrderBy(x => x.Name)));
        Assert.Equal(["", "Alpha", "O'Brien", "alpha", "beta", "delta", "gamma"], Names(space.Query<Product>().OrderBy(x => x.Name)));
        Assert.Equal(["gamma", "delta", "beta", "alpha", "O'Brien", "Alpha", ""], Names(space.Query<Product>().OrderByDescending(x => x.Name)));
    }

    [ConformanceFact]
    public void NullOrdersLikeLinqToObjects()
    {
        using var space = OpenSeeded();
        var seed = _seed;
        Assert.Contains(seed, p => p.Rating is null);
        Assert.Equal([.. seed.OrderBy(p => p.Rating).ThenBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name)],
            Names(space.Query<Product>().OrderBy(x => x.Rating).ThenBy(x => x.Name)));
        Assert.Equal([.. seed.OrderByDescending(p => p.Rating).ThenBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name)],
            Names(space.Query<Product>().OrderByDescending(x => x.Rating).ThenBy(x => x.Name)));
        Assert.Equal([.. seed.OrderBy(p => p.Note, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name)],
            Names(space.Query<Product>().OrderBy(x => x.Note).ThenBy(x => x.Name)));
        Assert.Equal([.. seed.OrderByDescending(p => p.Note, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name)],
            Names(space.Query<Product>().OrderByDescending(x => x.Note).ThenBy(x => x.Name)));
    }

    [ConformanceFact]
    public void OrderByIdIsInsertionOrderForUuidV7()
    {
        using var space = OpenSeeded();
        Assert.Equal(_seed.Select(p => p.Name), Names(space.Query<Product>().OrderBy(x => x.Id)));
        Assert.Equal(_seed.Select(p => p.Name).Reverse(), Names(space.Query<Product>().OrderByDescending(x => x.Id)));
    }

    [ConformanceFact]
    public void SkipAndTakePage()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>().OrderBy(x => x.Qty);
        Assert.Equal(["beta", "Alpha"], Names(q.Skip(1).Take(2)));
        Assert.Equal(["delta"], Names(q.Skip(6)));
        Assert.Equal(["alpha", "beta", "Alpha"], Names(q.Take(3)));
        Assert.Empty(q.Take(0).ToList());
        Assert.Empty(q.Skip(7).ToList());
        Assert.Equal(["Alpha", "gamma"], Names(q.Skip(1).Skip(1).Take(5).Take(2)));
        var skipped = 2;
        Assert.Equal(5, q.Skip(skipped).ToList().Count);
        Assert.Equal(7, q.Skip(-3).ToList().Count);
        Assert.Empty(q.Take(-1).ToList());
    }

    [ConformanceFact]
    public void StringsWithSpecialCharactersMatchLiterally()
    {
        using var space = OpenSeeded();
        Assert.Equal(["alpha"], Names(space.Query<Product>().Where(x => x.Note!.StartsWith("a%"))));
        Assert.Equal(["alpha", "delta"], Names(space.Query<Product>().Where(x => x.Note!.Contains("%")).OrderBy(x => x.Id)));
        Assert.Equal(["beta"], Names(space.Query<Product>().Where(x => x.Note!.Contains("_"))));
        Assert.Equal(["Alpha"], Names(space.Query<Product>().Where(x => x.Note!.Contains("\\"))));
        Assert.Equal(["gamma"], Names(space.Query<Product>().Where(x => x.Note!.EndsWith("'s"))));
        Assert.Equal(["O'Brien"], Names(space.Query<Product>().Where(x => x.Note == "' OR 1=1 --")));
        Assert.Equal(["O'Brien"], Names(space.Query<Product>().Where(x => x.Note!.StartsWith("' OR 1=1"))));
        Assert.Equal(["O'Brien"], Names(space.Query<Product>().Where(x => x.Name == "O'Brien")));
        var hostile = "'; DROP TABLE Product; --";
        Assert.Empty(space.Query<Product>().Where(x => x.Name == hostile).ToList());
        Assert.Empty(space.Query<Product>().Where(x => x.Name.Contains(hostile)).ToList());
        Assert.Empty(space.Query<Product>().Where(x => x.Name.StartsWith("%")).ToList());
        Assert.Empty(space.Query<Product>().Where(x => x.Name.StartsWith("_lpha")).ToList());
        Assert.Equal(7, space.Query<Product>().ToList().Count);
    }

    [ConformanceFact]
    public void MatchingIsCaseSensitiveAndEmptyTextMatchesNonNullValues()
    {
        using var space = OpenSeeded();
        Assert.Equal(["alpha"], Names(space.Query<Product>().Where(x => x.Name.StartsWith("alp"))));
        Assert.Equal(["Alpha"], Names(space.Query<Product>().Where(x => x.Name.StartsWith("Alp"))));
        Assert.Equal(7, space.Query<Product>().Where(x => x.Name.StartsWith("")).ToList().Count);
        Assert.Equal(7, space.Query<Product>().Where(x => x.Name.EndsWith("")).ToList().Count);
        Assert.Equal(7, space.Query<Product>().Where(x => x.Name.Contains("")).ToList().Count);
        var empty = "";
        Assert.Equal(6, space.Query<Product>().Where(x => x.Note!.Contains(empty)).ToList().Count); // the null note never matches
    }

    [ConformanceFact]
    public void OrdinalSearchMatchesUnicodeTextWithoutNormalization()
    {
        const string emoji = "\U0001F642";
        const string composed = "\u00e9";
        const string decomposed = "e\u0301";
        string[] texts =
        [
            emoji + composed, emoji + decomposed, composed + emoji, decomposed + emoji,
            "middle" + emoji + "marker", composed, decomposed, "plain",
        ];
        using (var write = Open())
        {
            for (var index = 0; index < texts.Length; index++)
                P(write, texts[index], index, null, true, null, Tier.Basic, 0, 0);
            write.CommitChanges();
        }

        using var read = Open();
        foreach (var pattern in new[] { emoji, composed, decomposed, "\u0301", emoji + decomposed })
        {
            Assert.Equal(texts.Where(text => text.Contains(pattern, StringComparison.Ordinal)),
                Names(read.Query<Product>().Where(product => product.Name.Contains(pattern, StringComparison.Ordinal)).OrderBy(product => product.Qty)));
            Assert.Equal(texts.Where(text => text.StartsWith(pattern, StringComparison.Ordinal)),
                Names(read.Query<Product>().Where(product => product.Name.StartsWith(pattern, StringComparison.Ordinal)).OrderBy(product => product.Qty)));
            Assert.Equal(texts.Where(text => text.EndsWith(pattern, StringComparison.Ordinal)),
                Names(read.Query<Product>().Where(product => product.Name.EndsWith(pattern, StringComparison.Ordinal)).OrderBy(product => product.Qty)));
        }
    }

    [ConformanceFact]
    public void NullCapturedValueFollowsCSharpSemantics()
    {
        using var space = OpenSeeded();
        int? none = null;
        Assert.Equal(["beta", "O'Brien"], Names(space.Query<Product>().Where(x => x.Rating == none).OrderBy(x => x.Qty)));
        Assert.Equal(5, space.Query<Product>().Where(x => x.Rating != none).ToList().Count);
        Assert.Empty(space.Query<Product>().Where(x => x.Rating > none).ToList());
    }

    [ConformanceFact]
    public void NotEqualOnNullableColumnIncludesNullRows()
    {
        using var space = OpenSeeded();
        Assert.Equal(["beta", "Alpha", "O'Brien", "", "delta"], Names(space.Query<Product>().Where(x => x.Rating != 5).OrderBy(x => x.Qty)));
    }

    [ConformanceFact]
    public void SoftDeletedRowsAreHiddenUnlessIncluded()
    {
        using (var space = OpenSeeded())
        {
            var alpha = space.Query<Product>().Where(x => x.Name == "alpha").ToList().Single();
            space.Delete(alpha);
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal(6, check.Query<Product>().ToList().Count);
        Assert.Equal(7, check.Query<Product>().IncludeDeleted().ToList().Count);
        Assert.Equal(["alpha"], Names(check.Query<Product>().IncludeDeleted().Where(x => x.IsDeleted)));
        Assert.Equal(["alpha"], Names(check.Query<Product>().Where(x => x.IsDeleted).IncludeDeleted()));
        Assert.Empty(check.Query<Product>().Where(x => x.IsDeleted).ToList());
    }

    [ConformanceFact]
    public void PendingDeleteIsLeftOutAndAddedEntitiesAreNotResults()
    {
        using var space = OpenSeeded();
        var beta = space.Query<Product>().Where(x => x.Name == "beta").ToList().Single();
        space.Delete(beta);
        var product = space.CreateObject<Product>();
        product.Name = "zeta";
        product.Seen = DateTimeOffset.UnixEpoch;
        var names = Names(space.Query<Product>().IncludeDeleted());
        Assert.DoesNotContain("beta", names);
        Assert.DoesNotContain("zeta", names);
        Assert.Equal(6, names.Count);
    }

    [ConformanceFact]
    public void TrackedInstanceWinsWithItsInMemoryValues()
    {
        using var space = OpenSeeded();
        var first = space.Query<Product>().Where(x => x.Name == "beta").ToList().Single();
        Assert.Same(first, space.GetObjectByKey<Product>(first.Id));
        first.Qty = 99;
        first.Name = "renamed";
        var again = space.Query<Product>().Where(x => x.Qty == 2).ToList().Single(); // matches the stored value
        Assert.Same(first, again);
        Assert.Equal("renamed", again.Name);
        Assert.Empty(space.Query<Product>().Where(x => x.Qty == 99).ToList()); // the filter runs on stored values
    }

    [ConformanceFact]
    public async Task ToListAsyncMatchesToList()
    {
        await using var space = OpenSeeded();
        var query = space.Query<Product>().Where(x => x.Active).OrderBy(x => x.Qty);
        Assert.Equal(Names(query), (await query.ToListAsync(CancellationToken.None)).Select(p => p.Name));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => query.ToListAsync(cancelled.Token));
        Assert.Equal(4, (await query.IncludeDeleted().ToListAsync(CancellationToken.None)).Count);
    }

    [ConformanceFact]
    public void UnsupportedCasesFailWithSpo1013()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>();
        var cases = new List<(string Name, Func<object> Run)>
        {
            ("ToUpper", () => q.Where(x => x.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture) == "ALPHA").ToList()),
            ("culture-insensitive comparison", () => q.Where(x => x.Name.StartsWith("a", StringComparison.OrdinalIgnoreCase)).ToList()),
            ("column comparison of two stored forms", () => q.Where(x => x.Qty < x.Weight).ToList()),
            ("arithmetic", () => q.Where(x => checked(x.Qty + 1) == 3).ToList()),
            ("GroupBy", () => q.GroupBy(x => x.Active).ToList()),
            ("Where after Take", () => q.Take(2).Where(x => x.Active).ToList()),
            ("OrderBy after Skip", () => q.Skip(1).OrderBy(x => x.Qty).ToList()),
            ("Skip after Take", () => q.Take(3).Skip(1).ToList()),
            ("Distinct after Take", () => q.Take(2).Select(o => o.Id).Distinct().ToList()),
            ("method on column", () => q.Where(x => x.Name.Substring(1) == "ha").ToList()),
            ("byte[] in a set", () => q.Where(x => new[] { new byte[] { 1 } }.Contains(x.Photo!)).ToList()),
            ("byte[] in OrderBy", () => q.OrderBy(x => x.Photo).ToList()),
            ("byte[] in OrderByDescending", () => q.OrderByDescending(x => x.Photo).ToList()),
        };
        if (!HasNativeDecimalAndOffset)
        {
            cases.AddRange([
                ("decimal in Where", () => q.Where(x => x.Price > 2m).ToList()),
                ("decimal equality", () => q.Where(x => x.Price == 2m).ToList()),
                ("DateTimeOffset in Where", () => q.Where(x => x.Seen == DateTimeOffset.UnixEpoch).ToList()),
                ("decimal in OrderBy", () => q.OrderBy(x => x.Price).ToList()),
                ("DateTimeOffset in OrderBy", () => q.OrderByDescending(x => x.Seen).ToList()),
            ]);
        }
        foreach (var (name, run) in cases)
        {
            var ex = Assert.Throws<SpoQueryNotSupportedException>(run);
            Assert.True(ex.Code == "SPO1013", name);
            Assert.False(string.IsNullOrEmpty(ex.Operator), name);
        }
    }

    [ConformanceFact]
    public void DecimalAndDateTimeOffsetAreQueryableWhenProviderAllows()
    {
        if (!HasNativeDecimalAndOffset)
            return;

        using var space = OpenSeeded();
        var q = space.Query<Product>();
        var all = q.ToList();

        Assert.Equal(all.Where(x => x.Price > 2m).Select(x => x.Id), q.Where(x => x.Price > 2m).Select(x => x.Id).ToList());
        Assert.Equal(all.Where(x => x.Price == 2.50m).Select(x => x.Id), q.Where(x => x.Price == 2.50m).Select(x => x.Id).ToList());
        Assert.Equal(all.Where(x => x.Seen == DateTimeOffset.UnixEpoch).Select(x => x.Id), q.Where(x => x.Seen == DateTimeOffset.UnixEpoch).Select(x => x.Id).ToList());
        Assert.Equal(all.OrderBy(x => x.Price).Select(x => x.Id), q.OrderBy(x => x.Price).Select(x => x.Id).ToList());
        Assert.Equal(all.OrderByDescending(x => x.Seen).Select(x => x.Id), q.OrderByDescending(x => x.Seen).Select(x => x.Id).ToList());
    }

    // Equality and inequality on byte[] (D-153, card P1.F10.14): bytes compare exactly on every provider; null follows D-46.
    [ConformanceFact]
    public void BytesCompareByEqualityAndInequalityOnly()
    {
        var hash = System.Security.Cryptography.SHA256.HashData("lookup"u8);
        byte[] near = [.. hash[..^1], (byte)(hash[^1] ^ 1)];
        byte[] hostile = "'; DROP TABLE Product; --"u8.ToArray();
        byte[] empty = [];
        byte[]? none = null;
        byte[]?[] photos = [hash, near, empty, null, hostile];
        using (var seed = Open())
        {
            for (var i = 0; i < photos.Length; i++)
            {
                _time.Now = _time.Now.AddSeconds(1);
                var product = seed.CreateObject<Product>();
                product.Name = "p" + i;
                product.Stamp = Base;
                product.Seen = DateTimeOffset.UnixEpoch;
                product.Photo = photos[i];
            }
            seed.CommitChanges();
        }
        using var space = Open();
        List<string> Where(Expression<Func<Product, bool>> predicate) => [.. space.Query<Product>().Where(predicate).OrderBy(x => x.Name).ToList().Select(p => p.Name)];

        Assert.Equal(["p0"], Where(x => x.Photo == hash)); // a 32-byte hash finds exactly its row, not the one that differs in the last byte
        Assert.Equal(["p1"], Where(x => x.Photo == near));
        Assert.Equal(["p2"], Where(x => x.Photo == empty)); // empty is a value, not null
        Assert.Equal(["p3"], Where(x => x.Photo == null));
        Assert.Equal(["p3"], Where(x => x.Photo == none));
        Assert.Equal(["p0", "p1", "p2", "p4"], Where(x => x.Photo != null));
        Assert.Equal(["p1", "p2", "p3", "p4"], Where(x => x.Photo != hash)); // != keeps the null row (D-46)
        Assert.Equal(["p0", "p1", "p3", "p4"], Where(x => x.Photo != empty));
        Assert.Equal(["p0", "p1"], Where(x => x.Photo == hash || x.Photo == near));
        Assert.Equal(["p0"], Where(x => hash == x.Photo));
        Assert.Equal(["p4"], Where(x => x.Photo == hostile)); // the bytes of an injection string stay a value
        Assert.Equal(5, space.Query<Product>().Count());
        // FindObject takes the same predicate through its own plan.
        Assert.Equal("p0", space.FindObject<Product>(x => x.Photo == hash)?.Name);
        Assert.Null(space.FindObject<Product>(x => x.Photo == new byte[] { 9 }));
    }

    [ConformanceFact]
    public void RejectedColumnMessageNamesColumnButNoValues()
    {
        using var space = OpenSeeded();
        if (NewProvider().Name != "SQLite")
        {
            var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().OrderBy(x => x.Photo).ToList());
            Assert.Contains("Photo", ex.Message);
            Assert.DoesNotContain("SELECT", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var secret = 12345.678m;
            var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().Where(x => x.Price == secret).ToList());
            Assert.Contains("Price", ex.Message);
            Assert.DoesNotContain("12345", ex.Message);
            Assert.DoesNotContain("SELECT", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [ConformanceFact]
    public void MessagesAreLocalized()
    {
        using var space = OpenSeeded();
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("de");
            var ex = NewProvider().Name != "SQLite"
                ? Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().OrderBy(x => x.Photo).ToList())
                : Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Product>().Where(x => x.Price > 1m).ToList());
            Assert.Contains("Spalte", ex.Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [ConformanceFact]
    public void QueryOfATypeOutsideTheModelFailsAndUseAfterDisposeThrows()
    {
        var space = OpenSeeded();
        Assert.Equal("SPO1088", Assert.Throws<SpoObjectSpaceException>(() => space.Query<Person>()).Code);
        space.Dispose();
        Assert.Throws<ObjectDisposedException>(() => space.Query<Product>());
    }

    [ConformanceFact]
    public void QueryingWhileAnotherCallRunsIsReportedAsConcurrentUse()
    {
        using var space = OpenSeeded();
        var gadgetSpace = space;
        var ex = Assert.Throws<SpoObjectSpaceException>(() =>
            gadgetSpace.Query<Product>().Where(x => x.Name == Probe(gadgetSpace)).ToList());
        Assert.Equal("SPO1010", ex.Code);
    }

    private static string Probe(ISpoObjectSpace space)
    {
        // Evaluated by the translator while the ObjectSpace is busy executing this very query.
        space.Query<Product>().ToList();
        return "x";
    }
}
