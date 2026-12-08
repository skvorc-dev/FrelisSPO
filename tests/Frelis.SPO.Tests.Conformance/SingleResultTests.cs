using System.Linq.Expressions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class SingleResultTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private Product P(ISpoObjectSpace space, string name, int qty, int? rating, bool active)
    {
        _time.Now = _time.Now.AddSeconds(1); // one key per second, so the key order is the seed order
        var created = space.CreateObject<Product>();
        created.Name = name;
        created.Qty = qty;
        created.Rating = rating;
        created.Active = active;
        created.Stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        created.Seen = DateTimeOffset.UnixEpoch;
        return created;
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<QueryModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenSeeded()
    {
        var space = Open();
        P(space, "alpha", 1, 5, true);
        P(space, "beta", 2, null, false);
        P(space, "gamma", 3, 5, true);
        P(space, "delta", 4, 1, false);
        P(space, "eps", 5, 3, true);
        space.CommitChanges();
        space.Dispose();
        return Open();
    }

    private static readonly (string Name, Func<IQueryable<Product>, IQueryable<Product>> Shape)[] Shapes =
    [
        ("plain", q => q),
        ("where", q => q.Where(x => x.Active)),
        ("where+order", q => q.Where(x => x.Qty > 1).OrderByDescending(x => x.Qty)),
        ("order+skip", q => q.OrderBy(x => x.Name).Skip(1)),
        ("order+skip+take", q => q.OrderBy(x => x.Name).Skip(1).Take(2)),
        ("take", q => q.Take(1)),
        ("take zero", q => q.Take(0)),
        ("skip past end", q => q.Skip(10)),
        ("nothing matches", q => q.Where(x => x.Qty > 100)),
        ("one match", q => q.Where(x => x.Qty == 3)),
    ];

    private static Expression<Func<Product, bool>> Pred => x => x.Qty >= 3;

    private static object? Try(Func<object?> run)
    {
        try
        {
            return run();
        }
        catch (InvalidOperationException)
        {
            return typeof(InvalidOperationException);
        }
    }

    [ConformanceFact]
    public void SyncOperatorsMatchLinqToObjects()
    {
        using var space = OpenSeeded();
        var all = space.Query<Product>().ToList(); // key order, the order of an unordered query
        foreach (var (name, shape) in Shapes)
        {
            var db = shape(space.Query<Product>());
            var mem = shape(all.AsQueryable());
            var cases = new (string Op, Func<IQueryable<Product>, object?> Run)[]
            {
                ("First", q => q.First()?.Id),
                ("First(pred)", q => q.First(Pred).Id),
                ("FirstOrDefault", q => q.FirstOrDefault()?.Id),
                ("FirstOrDefault(pred)", q => q.FirstOrDefault(Pred)?.Id),
                ("Single", q => q.Single().Id),
                ("Single(pred)", q => q.Single(Pred).Id),
                ("SingleOrDefault", q => q.SingleOrDefault()?.Id),
                ("SingleOrDefault(pred)", q => q.SingleOrDefault(Pred)?.Id),
                ("Count", q => q.Count()),
                ("Count(pred)", q => q.Count(Pred)),
                ("LongCount", q => q.LongCount()),
                ("LongCount(pred)", q => q.LongCount(Pred)),
                ("Any", q => q.Any()),
                ("Any(pred)", q => q.Any(Pred)),
            };
            foreach (var (op, run) in cases)
            {
                // A predicate after Skip/Take is rejected (SQL filters before paging, LINQ after).
                var paged = name.Contains("skip", StringComparison.Ordinal) || name.Contains("take", StringComparison.Ordinal);
                if (paged && op.EndsWith("(pred)", StringComparison.Ordinal))
                {
                    Assert.Throws<SpoQueryNotSupportedException>(() => run(db));
                    continue;
                }
                Assert.True(Equals(Try(() => run(mem)), Try(() => run(db))), $"{op} after {name}");
            }
        }
    }

    [ConformanceFact]
    public async Task AsyncOperatorsMatchSyncOnes()
    {
        using var space = OpenSeeded();
        var ct = CancellationToken.None;
        var q = space.Query<Product>().Where(x => x.Active).OrderBy(x => x.Qty);
        Assert.Equal(q.First().Id, (await q.FirstAsync(ct)).Id);
        Assert.Equal(q.First(Pred).Id, (await q.FirstAsync(Pred, ct)).Id);
        Assert.Equal(q.FirstOrDefault()?.Id, (await q.FirstOrDefaultAsync(ct))?.Id);
        Assert.Null(await q.FirstOrDefaultAsync(x => x.Qty > 100, ct));
        Assert.Equal(q.Single(x => x.Qty == 3).Id, (await q.SingleAsync(x => x.Qty == 3, ct)).Id);
        Assert.Null(await q.SingleOrDefaultAsync(x => x.Qty > 100, ct));
        Assert.Equal(3, await q.CountAsync(ct));
        Assert.Equal(2, await q.CountAsync(Pred, ct));
        Assert.Equal(3L, await q.LongCountAsync(ct));
        Assert.Equal(2L, await q.LongCountAsync(Pred, ct));
        Assert.True(await q.AnyAsync(ct));
        Assert.False(await q.AnyAsync(x => x.Qty > 100, ct));
        Assert.True(await q.AnyAsync(Pred, ct));
        Assert.Equal(1, (await space.Query<Product>().Where(x => x.Qty == 2).SingleAsync(ct)).Qty - 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => q.Where(x => x.Qty > 100).FirstAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => q.Where(x => x.Qty > 100).SingleAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => q.SingleAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => q.SingleOrDefaultAsync(ct));
    }

    [ConformanceFact]
    public async Task CancelledTokenStopsAsyncOperators()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.FirstAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.CountAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.AnyAsync(cts.Token));
    }

    [ConformanceFact]
    public void FirstWithOrderByKeyIsTheFirstInserted()
    {
        using var space = OpenSeeded();
        Assert.Equal("alpha", space.Query<Product>().OrderBy(x => x.Id).First().Name);
        Assert.Equal("eps", space.Query<Product>().OrderByDescending(x => x.Id).First().Name);
    }

    [ConformanceFact]
    public void ErrorsAreInvalidOperationExceptionsWithoutSql()
    {
        using var space = OpenSeeded();
        var empty = Assert.Throws<InvalidOperationException>(() => space.Query<Product>().Where(x => x.Qty > 100).First());
        var many = Assert.Throws<InvalidOperationException>(() => space.Query<Product>().Single());
        Assert.NotEqual(empty.Message, many.Message);
        Assert.DoesNotContain("SELECT", empty.Message + many.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ErrorMessagesAreTranslated()
    {
        var saved = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var seen = new HashSet<string>();
            foreach (var culture in new[] { "en", "de", "hr", "es" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                using var space = OpenSeeded();
                seen.Add(Assert.Throws<InvalidOperationException>(() => space.Query<Product>().Where(x => x.Qty > 100).First()).Message);
                seen.Add(Assert.Throws<InvalidOperationException>(() => space.Query<Product>().Single()).Message);
            }
            Assert.Equal(8, seen.Count);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = saved;
        }
    }

    [ConformanceFact]
    public void SoftDeletedRowsAreHiddenUnlessIncluded()
    {
        using (var space = OpenSeeded())
        {
            space.Delete(space.Query<Product>().First(x => x.Name == "alpha"));
            space.CommitChanges();
        }
        using var check = Open();
        var q = check.Query<Product>();
        Assert.Equal(4, q.Count());
        Assert.Equal(5, q.IncludeDeleted().Count());
        Assert.Equal("beta", q.OrderBy(x => x.Name).First().Name);
        Assert.Equal("alpha", q.IncludeDeleted().OrderBy(x => x.Name).First().Name);
        Assert.Null(q.FirstOrDefault(x => x.Name == "alpha"));
        Assert.True(q.IncludeDeleted().Any(x => x.IsDeleted));
        Assert.False(q.Any(x => x.IsDeleted));
    }

    [ConformanceFact]
    public void TrackedInstanceIsReturnedAsIs()
    {
        using var space = OpenSeeded();
        var tracked = space.Query<Product>().First(x => x.Name == "gamma");
        tracked.Name = "changed";
        Assert.Same(tracked, space.Query<Product>().Single(x => x.Qty == 3)); // the stored value still matches
        Assert.Equal("changed", space.Query<Product>().Single(x => x.Qty == 3).Name);
    }

    [ConformanceFact]
    public void PendingDeleteIsLeftOutOfFirstAndSingle()
    {
        using var space = OpenSeeded();
        var alpha = space.Query<Product>().OrderBy(x => x.Name).First();
        space.Delete(alpha);
        Assert.Equal("beta", space.Query<Product>().OrderBy(x => x.Name).First().Name);
        Assert.Null(space.Query<Product>().FirstOrDefault(x => x.Name == "alpha"));
        Assert.Throws<InvalidOperationException>(() => space.Query<Product>().Single(x => x.Name == "alpha"));
        Assert.Equal("beta", space.Query<Product>().Where(x => x.Qty <= 2).Single().Name);
    }

    [ConformanceFact]
    public void CountAndAnyLookAtTheDatabaseOnly()
    {
        using var space = OpenSeeded();
        P(space, "zeta", 9, null, true);
        space.Delete(space.Query<Product>().First(x => x.Name == "alpha"));
        var beta = space.Query<Product>().Single(x => x.Name == "beta");
        beta.Qty = 20;

        // Entity results omit pending inserts and deletes. Matching still uses stored values.
        Assert.Equal(["beta", "delta", "eps", "gamma"], space.Query<Product>().OrderBy(x => x.Name).ToList().Select(x => x.Name));
        Assert.Same(beta, space.Query<Product>().Single(x => x.Qty == 2));
        Assert.Null(space.Query<Product>().SingleOrDefault(x => x.Qty == 20));

        // Scalars see the committed rows and column values.
        Assert.Equal(15, space.Query<Product>().Sum(x => x.Qty));
        Assert.Equal(5, space.Query<Product>().Count());
        Assert.True(space.Query<Product>().Any(x => x.Name == "alpha"));
        Assert.False(space.Query<Product>().Any(x => x.Name == "zeta"));
        space.CommitChanges();
        Assert.Equal(5, space.Query<Product>().Count()); // zeta added, alpha soft-deleted
        Assert.False(space.Query<Product>().Any(x => x.Name == "alpha"));
        Assert.True(space.Query<Product>().Any(x => x.Name == "zeta"));
        Assert.Equal(41, space.Query<Product>().Sum(x => x.Qty));
    }

    [ConformanceFact]
    public void HostilePredicateValuesStayData()
    {
        using var space = OpenSeeded();
        var payload = "x' OR '1'='1";
        Assert.Equal(0, space.Query<Product>().Count(x => x.Name == payload));
        Assert.False(space.Query<Product>().Any(x => x.Name == payload));
        Assert.Null(space.Query<Product>().FirstOrDefault(x => x.Name == payload));
        Assert.Equal(5, space.Query<Product>().Count());
    }

    [ConformanceFact]
    public async Task AllAndContainsUseStoredRowsAndAcceptAsyncCalls()
    {
        using var space = OpenSeeded();
        var rows = space.Query<Product>();
        var alpha = rows.First(r => r.Name == "alpha");
        Assert.True(rows.All(r => r.Qty > 0));
        Assert.False(await rows.AllAsync(r => r.Active));
        Assert.True(await rows.Where(r => r.Qty < 0).AllAsync(r => r.Active));
        Assert.True(rows.Contains(alpha));
        Assert.False(await rows.Where(r => r.Qty > 2).ContainsAsync(alpha));
        Assert.True(await rows.Select(r => r.Name).ContainsAsync("gamma"));
        Assert.False(rows.Select(r => r.Name).Contains("absent"));
        Assert.True(await rows.Select(r => r.Qty).AllAsync(qty => qty > 0));
    }

    [ConformanceFact]
    public async Task OrderedEndAndOffsetOperatorsMatchLinqAndHaveAsyncTwins()
    {
        using var space = OpenSeeded();
        var rows = space.Query<Product>();
        var ordered = rows.OrderBy(r => r.Active).ThenByDescending(r => r.Qty);
        var expected = ordered.ToList();
        Assert.Same(expected[^1], ordered.Last());
        var tied = rows.OrderBy(r => r.Active);
        Assert.Same(tied.ToList()[^1], tied.Last());
        Assert.Same(expected[^1], await ordered.LastAsync(r => r.Active));
        Assert.Null(await rows.Where(r => r.Qty < 0).OrderBy(r => r.Id).LastOrDefaultAsync());
        Assert.Same(expected[2], ordered.ElementAt(2));
        Assert.Same(expected[2], await ordered.Skip(1).Take(3).ElementAtAsync(1));
        Assert.Null(await ordered.Take(1).ElementAtOrDefaultAsync(1));
        Assert.Null(ordered.ElementAtOrDefault(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ordered.ElementAt(99));

        var array = await ordered.ToArrayAsync();
        Assert.Equal(expected, array);
        var dictionary = await ordered.ToDictionaryAsync(r => r.Name, r => r.Qty);
        Assert.Equal(3, dictionary["gamma"]);
        await Assert.ThrowsAsync<ArgumentException>(() => ordered.ToDictionaryAsync(r => r.Active));
    }

    [ConformanceFact]
    public void OperatorsStillOutsideTheSubsetFailWithSpo1013()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>();
        var cases = new (string Name, Func<object> Run)[]
        {
            ("Last", () => q.Last()),
            ("LastOrDefault", () => q.LastOrDefault()!),
            ("ElementAt", () => q.ElementAt(1)),
            ("Min over text", () => q.Min(x => x.Name)!), // numeric Min and Max are supported now (S-05b1)
            ("Max over text", () => q.Max(x => x.Name)!),
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
            ("First with default", () => q.FirstOrDefault(new Product())!),
#pragma warning restore SPO0047
            ("Count after Take with predicate", () => q.Take(2).Count(x => x.Active)),
            ("First with computed predicate", () => q.First(x => checked(x.Qty + 1) == 3)),
        };
        foreach (var (name, run) in cases)
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(run).Code);
    }
}
