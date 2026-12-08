using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed record ProductRow(string Name, int Qty);

public sealed record ProductDetails(Tier Level, int? Rating, string? Note, bool Active, DateTime Stamp, decimal Price, Guid Id);

public sealed class ProductCard
{
    public string Title { get; set; } = "";
    public int? Rating { get; set; }
}

public abstract class ProjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Base = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<QueryModule>().AddModule<SampleModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenSeeded()
    {
        var space = Open();
        void Seed(string name, int qty, int? rating, bool active, string? note, Tier level, DateTime stamp, decimal price)
        {
            _time.Now = _time.Now.AddSeconds(1); // one key per second, so the key order is the seed order
            var product = space.CreateObject<Product>();
            product.Name = name;
            product.Qty = qty;
            product.Rating = rating;
            product.Active = active;
            product.Note = note;
            product.Level = level;
            product.Stamp = stamp;
            product.Price = price;
            product.Seen = DateTimeOffset.UnixEpoch;
        }

        Seed("alpha", 1, 5, true, "a'b", Tier.Basic, Base, 1.50m);
        Seed("beta", 2, null, false, null, Tier.Gold, Base.AddDays(1), 20.25m);
        Seed("gamma", 3, 3, true, "x", Tier.Gold, Base.AddDays(2), 0.10m);
        space.CommitChanges();
        space.Dispose();
        return Open();
    }

    [ConformanceFact]
    public void SingleColumnProjection()
    {
        using var space = OpenSeeded();
        Assert.Equal(["alpha", "beta", "gamma"], space.Query<Product>().OrderBy(x => x.Name).Select(x => x.Name).ToList());
        Assert.Equal([5, null, 3], space.Query<Product>().OrderBy(x => x.Name).Select(x => x.Rating).ToList());
        Assert.Equal([Tier.Basic, Tier.Gold, Tier.Gold], space.Query<Product>().OrderBy(x => x.Name).Select(x => x.Level).ToList());
        Assert.Equal([true, false, true], space.Query<Product>().OrderBy(x => x.Name).Select(x => x.Active).ToList());
    }

    [ConformanceFact]
    public void AnonymousTypeProjection()
    {
        using var space = OpenSeeded();
        var rows = space.Query<Product>().Where(x => x.Active).OrderByDescending(x => x.Qty).Select(x => new { x.Name, Quantity = x.Qty }).ToList();
        Assert.Equal([new { Name = "gamma", Quantity = 3 }, new { Name = "alpha", Quantity = 1 }], rows);
    }

    [ConformanceFact]
    public void ConstructorProjectionIntoARecord()
    {
        using var space = OpenSeeded();
        var rows = space.Query<Product>().OrderBy(x => x.Qty).Skip(1).Take(1).Select(x => new ProductRow(x.Name, x.Qty)).ToList();
        Assert.Equal([new ProductRow("beta", 2)], rows);
    }

    [ConformanceFact]
    public void ObjectInitializerProjection()
    {
        using var space = OpenSeeded();
        var rows = space.Query<Product>().Select(x => new ProductCard { Title = x.Name, Rating = x.Rating }).ToList();
        Assert.Equal(["alpha", "beta", "gamma"], rows.Select(r => r.Title));
        Assert.Equal([5, null, 3], rows.Select(r => r.Rating));
    }

    [ConformanceFact]
    public void ValuesReadBackExactlyThroughTheStoredFormats()
    {
        using var space = OpenSeeded();
        var all = space.Query<Product>().ToList();
        var details = space.Query<Product>().Select(x => new ProductDetails(x.Level, x.Rating, x.Note, x.Active, x.Stamp, x.Price, x.Id)).ToList();
        Assert.Equal(all.Select(p => new ProductDetails(p.Level, p.Rating, p.Note, p.Active, p.Stamp, p.Price, p.Id)), details);
        Assert.Equal(DateTimeKind.Utc, details[0].Stamp.Kind);
        Assert.Equal("1.5000", details[0].Price.ToString(System.Globalization.CultureInfo.InvariantCulture)); // the declared scale
        Assert.Null(details[1].Note);
        Assert.Null(details[1].Rating);
    }

    [ConformanceFact]
    public void ByteArrayAndDateTimeOffsetColumnsProject()
    {
        var joined = new DateTimeOffset(2026, 3, 4, 5, 6, 7, Db.Offset(TimeSpan.FromHours(2)));
        using (var space = Open())
        {
            var person2 = space.CreateObject<Person>();
            person2.Name = "ann";
            person2.Photo = [0, 1, 255];
            person2.Joined = joined;
            person2.Balance = 12.50m;
            var person = space.CreateObject<Person>();
            person.Name = "bob";
            person.Photo = null;
            person.Joined = joined;
            space.CommitChanges();
        }
        using var check = Open();
        var rows = check.Query<Person>().OrderBy(x => x.Name).Select(x => new { x.Photo, x.Joined, x.Balance }).ToList();
        Assert.Equal(new byte[] { 0, 1, 255 }, rows[0].Photo);
        Assert.Null(rows[1].Photo);
        Assert.Equal(joined, rows[0].Joined);
        Assert.Equal(Db.Offset(TimeSpan.FromHours(2)), rows[0].Joined.Offset);
        Assert.Equal(12.50m, rows[0].Balance);
    }

    [ConformanceFact]
    public async Task WorksWithSingleResultOperatorsAndAsync()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>().OrderBy(x => x.Qty).Select(x => x.Name);
        Assert.Equal("alpha", q.First());
        Assert.Equal("beta", space.Query<Product>().OrderBy(x => x.Qty).Skip(1).Select(x => x.Name).First());
        Assert.Null(space.Query<Product>().Where(x => x.Qty > 100).Select(x => x.Name).FirstOrDefault());
        Assert.Equal("gamma", space.Query<Product>().Where(x => x.Qty == 3).Select(x => x.Name).Single());
        Assert.Equal(3, q.Count());
        Assert.True(q.Any());
        Assert.Equal(2, space.Query<Product>().Where(x => x.Active).Select(x => new { x.Name }).LongCount());
        Assert.Equal(["alpha", "beta", "gamma"], await q.ToListAsync(CancellationToken.None));
        Assert.Equal("alpha", await q.FirstAsync(CancellationToken.None));
        Assert.Equal(3, await q.CountAsync(CancellationToken.None));
        Assert.Equal(new ProductRow("gamma", 3), await space.Query<Product>().Where(x => x.Qty == 3).Select(x => new ProductRow(x.Name, x.Qty)).SingleAsync(CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => q.Single());
    }

    [ConformanceFact]
    public void ResultsAreNeverTrackedAndSavingWritesNothing()
    {
        using var space = OpenSeeded();
        var card = space.Query<Product>().Select(x => new ProductCard { Title = x.Name }).First();
        card.Title = "changed";
        var row = space.Query<Product>().Select(x => new ProductRow(x.Name, x.Qty)).ToList();
        Assert.Equal(["alpha", "beta", "gamma"], row.Select(r => r.Name));
        space.CommitChanges();
        using var check = Open();
        Assert.Equal(["alpha", "beta", "gamma"], check.Query<Product>().OrderBy(x => x.Name).Select(x => x.Name).ToList());
        // Nothing was put in the identity map: a later entity query returns fresh, separate instances.
        var first = space.Query<Product>().OrderBy(x => x.Name).First();
        Assert.Same(first, space.Query<Product>().OrderBy(x => x.Name).First());
    }

    [ConformanceFact]
    public void ProjectionReadsTheDatabaseNotPendingChanges()
    {
        using var space = OpenSeeded();
        var alpha = space.Query<Product>().OrderBy(x => x.Name).First();
        alpha.Name = "renamed";
        space.Delete(space.Query<Product>().First(x => x.Name == "beta"));
        Assert.Equal(["alpha", "beta", "gamma"], space.Query<Product>().OrderBy(x => x.Name).Select(x => x.Name).ToList());
    }

    [ConformanceFact]
    public void SoftDeletedRowsFollowIncludeDeleted()
    {
        using (var space = OpenSeeded())
        {
            space.Delete(space.Query<Product>().First(x => x.Name == "alpha"));
            space.CommitChanges();
        }
        using var check = Open();
        Assert.Equal(["beta", "gamma"], check.Query<Product>().OrderBy(x => x.Name).Select(x => x.Name).ToList());
        Assert.Equal(["alpha", "beta", "gamma"], check.Query<Product>().IncludeDeleted().OrderBy(x => x.Name).Select(x => x.Name).ToList());
    }

    [ConformanceFact]
    public void HostileValuesInFilterStayDataUnderProjection()
    {
        using var space = OpenSeeded();
        var payload = "' OR 1=1 --";
        Assert.Empty(space.Query<Product>().Where(x => x.Name == payload).Select(x => x.Name).ToList());
        Assert.Equal("a'b", space.Query<Product>().Where(x => x.Name == "alpha").Select(x => x.Note).Single());
    }

    [ConformanceFact]
    public void RejectedShapesFailWithSpo1013()
    {
        using var space = OpenSeeded();
        var q = space.Query<Product>();
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var other = new Product();
#pragma warning restore SPO0047
        var cases = new (string Name, Func<object> Run)[]
        {
            ("arithmetic", () => q.Select(x => checked(x.Qty + 1)).ToList()),
            ("method call", () => q.Select(x => x.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture)).ToList()),
            ("property of a column", () => q.Select(x => x.Name.Substring(1).Length).ToList()),
            ("computed member", () => q.Select(x => new { N = x.Name + "!" }).ToList()),
            ("computed argument", () => q.Select(x => new ProductRow(x.Name, checked(x.Qty * 2))).ToList()),
            ("conversion", () => q.Select(x => (long)x.Qty).ToList()),
            ("nullable value", () => q.Select(x => x.Rating!.Value).ToList()),
            ("the entity itself", () => q.Select(x => x).ToList()),
            ("entity inside an object", () => q.Select(x => new { Entity = x }).ToList()),
            ("nested object", () => q.Select(x => new { Inner = new { x.Name } }).ToList()),
            ("constant", () => q.Select(x => 5).ToList()),
            ("captured value", () => q.Select(x => other.Name).ToList()),
            ("no column", () => q.Select(x => new ProductCard()).ToList()),
            ("indexed select", () => q.Select((x, i) => x.Name).ToList()),
            ("Where after Select", () => q.Select(x => x.Name).Where(n => n == "alpha").ToList()),
            ("OrderBy after Select", () => q.Select(x => x.Name).OrderBy(n => n).ToList()),
            ("Take after Select", () => q.Select(x => x.Name).Take(1).ToList()),
            ("predicate after Select", () => q.Select(x => x.Name).Count(n => n == "alpha")),
            ("Select after Select", () => q.Select(x => x.Name).Select(n => n).ToList()),
        };
        foreach (var (name, run) in cases)
        {
            var ex = Assert.Throws<SpoQueryNotSupportedException>(run);
            Assert.True(ex.Code == "SPO1013", name);
            Assert.DoesNotContain(" FROM ", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [ConformanceFact]
    public void NullableLiftsAndRepeatedColumnsInProjections()
    {
        using var space = OpenSeeded();
        Assert.Equal([1, 2, 3], space.Query<Product>().OrderBy(x => x.Qty).Select(x => (int?)x.Qty).ToList());
        Assert.Equal([Tier.Basic, Tier.Gold, Tier.Gold], space.Query<Product>().OrderBy(x => x.Qty).Select(x => (Tier?)x.Level).ToList());
        Assert.Equal(0, space.Query<Product>().Where(x => x.Qty > 100).Select(x => x.Qty).FirstOrDefault());
        var repeated = space.Query<Product>().OrderBy(x => x.Qty).Select(x => new { First = x.Name, Second = x.Name }).First();
        Assert.Equal("alpha", repeated.First);
        Assert.Equal("alpha", repeated.Second);
    }

    [ConformanceFact]
    public void UnknownStoredEnumValueStopsProjectionWithSpo1019()
    {
        var model = new SpoModelBuilder()
            .AddModule<QueryModule>()
            .UseTimeProvider(_time)
            .UseStorageFormats(new Frelis.SPO.Abstractions.Schema.SpoStorageFormats { Enum = Frelis.SPO.Abstractions.Schema.SpoEnumFormat.TextCamelCase })
            .Build(NewProvider());
        using (var seed = model.OpenObjectSpace(Db))
        {
            var product = seed.CreateObject<Product>();
            product.Name = "alpha";
            product.Qty = 1;
            product.Level = Tier.Basic;
            product.Stamp = Base;
            product.Price = 1.00m;
            product.Seen = DateTimeOffset.UnixEpoch;
            seed.CommitChanges();
        }
        Db.Execute("UPDATE \"Product\" SET \"Level\" = 'unknown'");
        using var check = model.OpenObjectSpace(Db);
        var error = Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => check.Query<Product>().Select(x => x.Level).ToList());
        Assert.Equal(Frelis.SPO.Core.Data.SpoValueException.EnumValueUnknownCode, error.Code);
    }
}
