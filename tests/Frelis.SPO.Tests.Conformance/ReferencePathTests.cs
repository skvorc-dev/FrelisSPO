using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d01")]
public partial class RpRegion : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RpRegion-Parent")] public partial RpRegion? Parent { get; set; }
}

[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d02")]
public partial class RpCountry : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RpCountry-Region")] public partial RpRegion? Region { get; set; }
}

[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d03")]
public partial class RpCustomer : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RpCustomer-Country")] public partial RpCountry? Country { get; set; }
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoAssociation("RpOrder-Customer")] public partial SpoCollection<RpOrder> Orders { get; }
}

[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d04")]
public partial class RpOrder : SPOLiteObject<int>
{
    [SpoField(1)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(2), SpoAssociation("RpOrder-Customer")] public partial RpCustomer? Customer { get; set; }
}

public sealed class ReferencePathModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RpRegion.SpoMetadata, RpCountry.SpoMetadata, RpCustomer.SpoMetadata, RpOrder.SpoMetadata];
}

/// <summary>A class with a global filter, reached through a reference path (card P1.F18.2: refused until card P1.F18.10).</summary>
[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d05")]
public partial class RpSecret : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }

    [SpoGlobalFilter("visible")]
    public static SpoFilter OnlyVisible { get; } = SpoFilter.FromLambda<RpSecret>(x => x.Visible);
}

[SpoEntity("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d06")]
public partial class RpHolder : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("RpHolder-Secret")] public partial RpSecret? Secret { get; set; }
    [SpoField(2), SpoAssociation("RpHolder-Customer")] public partial RpCustomer? Customer { get; set; }
}

public sealed class ReferencePathFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RpRegion.SpoMetadata, RpCountry.SpoMetadata, RpCustomer.SpoMetadata, RpOrder.SpoMetadata, RpSecret.SpoMetadata, RpHolder.SpoMetadata];
}

[SpoEntity("a1aec4ca-6bd5-454b-9ec0-588edf5f452a")]
public partial class RpCreditHolder : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("RpCreditHolder-Credit")] public partial HaCreditNote? Credit { get; set; }
}

public sealed class ReferencePathHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [.. new HierarchyAssociationModule().Entities, RpCreditHolder.SpoMetadata];
}

[SpoEntity("49d27061-e972-4dd7-8fd1-bf31957001d5")]
public partial class RpProfileOwner : SPOLiteObject<int>
{
    [SpoAssociation("RpProfile-Owner")] public partial SpoCollection<RpProfile> Profile { get; }
}

[SpoEntity("98471e84-2807-476c-a968-5db44e78bac5")]
public partial class RpProfile : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RpProfile-Owner", Unique = true)] public partial RpProfileOwner Owner { get; set; }
    [SpoField(2), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class ReferencePathInverseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RpProfileOwner.SpoMetadata, RpProfile.SpoMetadata];
}

/// <summary>
/// Card P1.F18.2: fields of referenced objects in filters and sorts (<c>x.Customer.Country.Name</c>), read through one LEFT JOIN per
/// path, up to three references deep, with the two-valued null rule of P1.F18.1.
/// </summary>
public abstract partial class ReferencePathTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool cacheFixtureIsRemote = fixture.IsRemote;

    private SpoModel Model() => new SpoModelBuilder().AddModule<ReferencePathModule>().Build(NewProvider());

    // Orders 1..6: 1 ann/fr/west, 2 bob/de/north, 3 ann/fr/west, 4 cid/no country, 5 no customer, 6 dan/se/north (north's parent: europe).
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var europe = space.CreateObject<RpRegion>(1);
        europe.Name = "europe";
        var west = space.CreateObject<RpRegion>(2);
        west.Name = "west";
        west.Parent = europe;
        var north = space.CreateObject<RpRegion>(3);
        north.Name = "north";
        north.Parent = europe;
        var fr = space.CreateObject<RpCountry>(1);
        (fr.Name, fr.Region) = ("fr", west);
        var de = space.CreateObject<RpCountry>(2);
        (de.Name, de.Region) = ("de", north);
        var se = space.CreateObject<RpCountry>(3);
        (se.Name, se.Region) = ("se", north);
        var ann = space.CreateObject<RpCustomer>(1);
        (ann.Name, ann.Country, ann.Rank) = ("ann", fr, 3);
        var bob = space.CreateObject<RpCustomer>(2);
        (bob.Name, bob.Country, bob.Rank) = ("bob", de, 1);
        var cid = space.CreateObject<RpCustomer>(3);
        (cid.Name, cid.Rank) = ("cid", 2);
        var dan = space.CreateObject<RpCustomer>(4);
        (dan.Name, dan.Country, dan.Rank) = ("dan", se, 4);
        RpCustomer?[] buyers = [ann, bob, ann, cid, null, dan];
        for (var i = 0; i < buyers.Length; i++)
        {
            var order = space.CreateObject<RpOrder>(i + 1);
            (order.Total, order.Customer) = (10 * (i + 1), buyers[i]);
        }
        space.CommitChanges();
    }

    private static List<int> Ids(IQueryable<RpOrder> query) => [.. query.ToList().Select(o => o.Id)];

    [ConformanceFact]
    public void FiltersAndSortsReadThroughOneTwoAndThreeReferences()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();

        Assert.Equal([1, 3], Ids(orders.Where(o => o.Customer!.Name == "ann").OrderBy(o => o.Id)));
        Assert.Equal([2, 6], Ids(orders.Where(o => o.Customer!.Country!.Region!.Name == "north").OrderBy(o => o.Id)));
        Assert.Equal([2, 6, 1, 3], Ids(orders.Where(o => o.Customer!.Country!.Name != null)
            .OrderBy(o => o.Customer!.Country!.Region!.Name).ThenBy(o => o.Customer!.Country!.Name).ThenBy(o => o.Id)));
        Assert.Equal([6, 1, 3, 4, 2], Ids(orders.Where(o => o.Customer!.Rank > 0).OrderByDescending(o => o.Customer!.Rank).ThenBy(o => o.Id)));
        // The same path in the filter and the sort, through a string method too.
        Assert.Equal([6, 2], Ids(orders.Where(o => o.Customer!.Country!.Region!.Name.StartsWith("no")).OrderByDescending(o => o.Customer!.Country!.Region!.Name).ThenByDescending(o => o.Id)));
        // x.Customer.Country.Id is the reference column on the customer's row.
        Assert.Equal([2], Ids(orders.Where(o => o.Customer!.Country!.Id == 2)));
    }

    // The compiled selection is kept by its shape: two paths of the same length and type are two shapes.
    [ConformanceFact]
    public void SelectionsOverDifferentPathsOfTheSameTypeReadTheirOwnFields()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var order = space.Query<RpOrder>().Where(o => o.Id == 2);
        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(["de"], order.Select(o => o.Customer!.Country!.Name).ToList());
            Assert.Equal(["north"], order.Select(o => o.Customer!.Country!.Region!.Name).ToList());
            Assert.Equal(["europe"], space.Query<RpCountry>().Where(c => c.Id == 2).Select(c => c.Region!.Parent!.Name).ToList());
            Assert.Equal("de", order.Select(o => new { N = o.Customer!.Country!.Name }).ToList().Single().N);
            Assert.Equal("north", order.Select(o => new { N = o.Customer!.Country!.Region!.Name }).ToList().Single().N);
        }
    }

    [ConformanceFact]
    public void AMissingReferenceReadsItsFieldsAsNullAndNotEqualKeepsTheRow()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();

        Assert.Equal([2, 4, 5, 6], Ids(orders.Where(o => o.Customer!.Name != "ann").OrderBy(o => o.Id)));
        Assert.Equal([5], Ids(orders.Where(o => o.Customer!.Name == null)));
        Assert.Equal([4, 5], Ids(orders.Where(o => o.Customer!.Country!.Name == null).OrderBy(o => o.Id)));
        Assert.Equal([1, 2, 3, 6], Ids(orders.Where(o => !(o.Customer!.Country!.Name == null)).OrderBy(o => o.Id)));
        // Nulls sort first ascending, as a column of the row does.
        Assert.Equal([4, 5], Ids(orders.OrderBy(o => o.Customer!.Country!.Name).ThenBy(o => o.Id).Take(2)));
    }

    [ConformanceFact]
    public void ASoftDeletedTargetStillFiltersAndSorts()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            space.Delete(space.Query<RpCustomer>().Single(c => c.Id == 2));
            space.CommitChanges();
        }
        using var reader = Open(model);

        Assert.Equal([2], Ids(reader.Query<RpOrder>().Where(o => o.Customer!.Name == "bob")));
        Assert.Equal([5, 1, 3, 2, 4, 6], Ids(reader.Query<RpOrder>().OrderBy(o => o.Customer!.Name).ThenBy(o => o.Id)));
    }

    [ConformanceFact]
    public async Task AggregatesFilterThroughAPath()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var filtered = space.Query<RpOrder>().Where(o => o.Customer!.Name == "ann");
        var totals = filtered.OrderBy(o => o.Id).Select(o => o.Total).ToList();
        Assert.Equal(2, totals.Count);

        Assert.Equal(totals.Sum(), filtered.Sum(o => o.Total));
        Assert.Equal(totals.Min(), filtered.Min(o => o.Total));
        Assert.Equal(totals.Max(), filtered.Max(o => o.Total));
        Assert.Equal(totals.Average(), filtered.Average(o => o.Total));
        Assert.Equal(totals.Sum(), await filtered.SumAsync(o => o.Total));
        Assert.Equal(totals.Min(), await filtered.MinAsync(o => o.Total));
        Assert.Equal(totals.Max(), await filtered.MaxAsync(o => o.Total));
        Assert.Equal(totals.Average(), await filtered.AverageAsync(o => o.Total));

        var page = filtered.OrderBy(o => o.Id).Skip(1).Take(1);
        Assert.Equal(totals[1], page.Sum(o => o.Total));
        Assert.Equal(totals[1], page.Min(o => o.Total));
        Assert.Equal(totals[1], await page.MaxAsync(o => o.Total));
        Assert.Equal(totals[1], await page.AverageAsync(o => o.Total));
    }

    [ConformanceFact]
    public async Task AggregatesFilterThroughAPathOfAHierarchy()
    {
        var model = new SpoModelBuilder().AddModule<ReferencePathHierarchyModule>().Build(NewProvider());
        using (var space = Open(model))
        {
            var customer = space.CreateObject<HaCustomer>(Guid.CreateVersion7());
            customer.Name = "ann";
            foreach (var total in new[] { 5, 7 })
            {
                var invoice = space.CreateObject<HaInvoice>(Guid.CreateVersion7());
                (invoice.Number, invoice.Customer, invoice.Total) = ("I-" + total, customer, total);
            }
            space.CreateObject<HaInvoice>(Guid.CreateVersion7()).Total = 100;
            space.CommitChanges();
        }
        using var reader = Open(model);
        var filtered = reader.Query<HaInvoice>().Where(i => i.Customer!.Name == "ann");

        Assert.Equal(12, filtered.Sum(i => i.Total));
        Assert.Equal(5, filtered.Min(i => i.Total));
        Assert.Equal(7, await filtered.MaxAsync(i => i.Total));
        Assert.Equal(6d, await filtered.AverageAsync(i => i.Total));
    }

    [ConformanceFact]
    public void PagingAndCountsKeepOneRowPerObject()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();

        Assert.Equal(2, orders.Count(o => o.Customer!.Name == "ann"));
        Assert.True(orders.Any(o => o.Customer!.Country!.Region!.Name == "west"));
        Assert.False(orders.Any(o => o.Customer!.Country!.Region!.Name == "south"));
        Assert.Equal([3, 2], Ids(orders.Where(o => o.Customer!.Rank < 4).OrderBy(o => o.Customer!.Name).ThenBy(o => o.Id).Skip(1).Take(2)));
        Assert.Equal(6, orders.OrderBy(o => o.Customer!.Country!.Region!.Name).Count());
    }

    [ConformanceFact]
    public void AHostileValueInAPathFilterStaysData()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();

        // PostgreSQL text cannot hold the null character (0x00) and the SQL Server provider refuses it by design: the value is refused before any SQL.
        var nulRefused = NewProvider().Name is "PostgreSQL" or "SQL Server";
        foreach (var hostile in new[] { "' OR 1=1 --", "ann'; DROP TABLE RpOrder; --", "\" OR \"\"=\"", "%", "ann\0" })
        {
            if (hostile.Contains('\0') && nulRefused)
            {
                Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => Ids(orders.Where(o => o.Customer!.Name == hostile)));
                continue;
            }

            Assert.Empty(Ids(orders.Where(o => o.Customer!.Name == hostile)));
            Assert.Empty(Ids(orders.Where(o => o.Customer!.Country!.Region!.Name.StartsWith(hostile))));
        }
        Assert.Equal(6, orders.Count());
    }

    [ConformanceFact]
    public void AFourthLevelAndABulkStatementThroughAPathAreRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var deep = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Where(o => o.Customer!.Country!.Region!.Parent!.Name == "europe").ToList());
        Assert.Equal("SPO1013", deep.Code);
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Where(o => o.Customer!.Name == "ann").ExecuteDelete());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject<RpOrder>(o => o.Customer!.Country!.Region!.Parent!.Name == "europe"));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Sum(o => o.Customer!.Rank));
        Assert.Equal(6, space.Query<RpOrder>().Count());
    }

    // Card P1.F18.27: FindObject composes a reference path as Where does, in a lambda and in a filter; the first match by key.
    [ConformanceFact]
    public void FindObjectThroughAPathReadsWhatWhereReads()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        Assert.Equal(1, space.FindObject<RpOrder>(o => o.Customer!.Name == "ann")!.Id);
        Assert.Equal(2, space.FindObject<RpOrder>(o => o.Customer!.Country!.Region!.Name == "north")!.Id);
        Assert.Equal(1, space.FindObject<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq 'ann'"))!.Id);
        Assert.Equal(6, space.FindObject<RpOrder>(SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Name == "se"))!.Id);
        Assert.Equal(1, space.FindObject<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["ann"]))!.Id);
        Assert.Equal(4, space.FindObject<RpOrder>(o => o.Customer!.Country!.Name == null && o.Customer.Name == "cid")!.Id);
        // A null reference matches only a null test; the second call has the same shape as the first, with another value.
        Assert.Equal(5, space.FindObject<RpOrder>(o => o.Customer!.Name == null)!.Id);
        Assert.Null(space.FindObject<RpOrder>(o => o.Customer!.Name == "nobody"));
        Assert.Equal(1, space.FindObject<RpOrder>(o => o.Customer!.Name == "ann")!.Id);
    }

    [ConformanceFact]
    public async Task FindObjectAsyncThroughAPathReadsWhatWhereReads()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        Assert.Equal(2, (await space.FindObjectAsync<RpOrder>(o => o.Customer!.Name == "bob"))!.Id);
        Assert.Equal(2, (await space.FindObjectAsync<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq 'bob'")))!.Id);
    }

    [ConformanceFact]
    public void FindObjectThroughAPathKeepsAHostileValueAsAParameter()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        foreach (var hostile in new[] { "' OR '1'='1", "x'; DROP TABLE RpOrder; --", "%", "ann' --" })
        {
            Assert.Null(space.FindObject<RpOrder>(o => o.Customer!.Name == hostile));
            Assert.Null(space.FindObject<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", [hostile])));
        }
        Assert.Equal(6, space.Query<RpOrder>().Count());
    }

    [ConformanceFact]
    public void AFilterOrATextSortWithAPathReadsWhatTheLambdaReads()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();
        var lambda = SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Region!.Name == "north");

        foreach (var filter in new[] { lambda, SpoFilter.Parse<RpOrder>("Customer.Country.Region.Name eq 'north'"), SpoFilter.FromJson<RpOrder>(lambda.ToJson()) })
            Assert.Equal([2, 6], Ids(orders.Where(filter).OrderBy(o => o.Id)));
        Assert.Equal(["Customer.Country.Region.Name"], lambda.Fields);
        Assert.Equal([2, 4, 5, 6], Ids(orders.Where(SpoFilter.Parse<RpOrder>("Customer.Name ne ?", ["ann"])).OrderBy(o => o.Id)));
        Assert.Equal([4, 5], Ids(orders.Where(SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Name == null)).OrderBy(o => o.Id)));
        Assert.Equal([2], Ids(orders.Where(SpoFilter.Parse<RpOrder>("Customer.Country.Id eq 2"))));
        // A filter and a lambda over the same path share one join.
        Assert.Equal([2], Ids(orders.Where(o => o.Customer!.Name == "bob").Where(SpoFilter.Parse<RpOrder>("Customer.Rank lt 2"))));
        Assert.Equal([6, 1, 3, 4, 2], Ids(orders.Where(o => o.Customer != null).OrderBy("Customer.Rank desc, Id")));

        Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Region!.Parent!.Name == "europe"));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<RpOrder>("Customer.Country.Region.Parent.Name eq 'europe'"));
    }

    [ConformanceFact]
    public void InMemoryAPathFollowsLoadedReferencesAndRefusesAnUnloadedOne()
    {
        var model = Model();
        Seed(model);
        var info = model.FindEntity(typeof(RpOrder))!; // Safe: the module registers RpOrder.
        SpoFilter[] filters =
        [
            SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Region!.Name == "north"),
            SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Name != "ann"),
            SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Name == null),
            SpoFilter.Parse<RpOrder>("Customer.Rank ge 2 and not Customer.Country.Name startswith 'f'"),
        ];
        using (var space = Open(model))
        {
            var loaded = space.Query<RpOrder>().Include(o => o.Customer).ThenInclude(c => c!.Country).ThenInclude(c => c!.Region).OrderBy(o => o.Id).ToList();
            foreach (var filter in filters)
            {
                var evaluator = FilterEvaluator.Create(filter, info, model.FindEntity);
                var inMemory = loaded.Where(o => evaluator.Matches(o, null)).Select(o => o.Id).ToList();
                Assert.Equal(Ids(space.Query<RpOrder>().Where(filter).OrderBy(o => o.Id)), inMemory);
            }
        }
        using (var space = Open(model))
        {
            var order = space.Query<RpOrder>().Single(o => o.Id == 1);
            var evaluator = FilterEvaluator.Create(filters[0], info, model.FindEntity);
            var ex = Assert.Throws<SpoQueryNotSupportedException>(() => evaluator.Matches(order, null));
            Assert.Equal("Customer.Country.Region.Name", ex.Operator);
            // A missing reference needs no loading: it reads as null.
            Assert.False(evaluator.Matches(space.Query<RpOrder>().Single(o => o.Id == 5), null));
        }
        Assert.Throws<SpoQueryNotSupportedException>(() => FilterEvaluator.Create(filters[0], info));
    }

    [ConformanceFact]
    public void AProjectionReadsFieldsThroughReferencesAndNullForAMissingOne()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var rows = space.Query<RpOrder>().OrderBy(o => o.Id)
            .Select(o => new { o.Id, Customer = (string?)o.Customer!.Name, Country = (string?)o.Customer!.Country!.Name, Region = (string?)o.Customer!.Country!.Region!.Name, Rank = (int?)o.Customer!.Rank })
            .ToList();

        Assert.Equal(6, rows.Count);
        Assert.Equal(new { Id = 2, Customer = (string?)"bob", Country = (string?)"de", Region = (string?)"north", Rank = (int?)1 }, rows[1]);
        Assert.Equal(new { Id = 4, Customer = (string?)"cid", Country = (string?)null, Region = (string?)null, Rank = (int?)2 }, rows[3]);
        Assert.Equal(new { Id = 5, Customer = (string?)null, Country = (string?)null, Region = (string?)null, Rank = (int?)null }, rows[4]);
        Assert.Equal(["north", "north"], space.Query<RpOrder>().Where(o => o.Customer!.Country!.Region!.Name == "north").Select(o => o.Customer!.Country!.Region!.Name).ToList());
        // A missing reference reads as null, so a value type must be read as nullable; the target object itself is never read.
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Select(o => o.Customer!.Rank).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Select(o => o.Customer!.Country).ToList());
    }

    // Hides the country "de" on reads: a query filter of the data layer.
    private sealed class HideGermany : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == RpCountry.SpoMetadata.ClrName && operation == SpoOperation.Read ? SpoFilter.FromLambda<RpCountry>(c => c.Name != "de") : null;
    }

    [ConformanceFact]
    public void TheEvaluatorRefusesAReadOnlySnapshotThatTheSqlPathHides()
    {
        var plain = Model();
        Seed(plain);
        using var unrestricted = Open(plain);
        var snapshot = unrestricted.Query<RpCountry>().ReadOnly().Single(c => c.Id == 2);
        var filtered = new SpoModelBuilder().AddModule<ReferencePathModule>().UseQueryFilter(new HideGermany()).Build(NewProvider());
        using var space = Open(filtered);
        var filter = SpoFilter.Parse<RpOrder>("Customer.Country.Name eq 'de'");
        Assert.Empty(space.Query<RpOrder>().Where(filter).ToList());
        Assert.Equal([2, 4, 5], Ids(space.Query<RpOrder>().Where(SpoFilter.Parse<RpOrder>("Customer.Country.Name eq null")).OrderBy(o => o.Id)));

        var order = space.Query<RpOrder>().Include(o => o.Customer).Single(o => o.Id == 2);
        // Attach the snapshot as the loaded target of the existing foreign key, without changing the stored key.
        RpCustomer.SpoMetadata.Associations.Single(a => a.Name == nameof(RpCustomer.Country)).SetValue(order.Customer!, snapshot);
        var info = filtered.FindEntity(typeof(RpOrder))!; // The module registers RpOrder.
        var evaluator = FilterEvaluator.Create(filter, info, filtered.FindEntity);
        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => evaluator.Matches(order, space.Context));
        Assert.Equal("Customer.Country.Name", refused.Operator);
        Assert.DoesNotContain("de", refused.Operator, StringComparison.Ordinal);

        var missing = space.Query<RpOrder>().Single(o => o.Id == 5);
        Assert.False(evaluator.Matches(missing, space.Context));
    }

    [ConformanceFact]
    public void AHiddenTargetOfAPathActsAsANullReferenceInEveryForm()
    {
        var plain = Model();
        Seed(plain);
        var model = new SpoModelBuilder().AddModule<ReferencePathModule>().UseQueryFilter(new HideGermany()).Build(NewProvider());
        using var space = Open(model);
        var orders = space.Query<RpOrder>();
        var lambda = SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Country!.Name == null);
        // Order 2 reaches the hidden country "de" over bob: it reads like order 4 (no country) and 5 (no customer); no row leaves the list.
        Assert.Equal(6, orders.Count());
        Assert.Equal(6, orders.OrderBy(o => o.Customer!.Country!.Name).Count());
        Assert.Empty(orders.Where(o => o.Customer!.Country!.Name == "de"));
        Assert.Empty(orders.Where(SpoFilter.Parse<RpOrder>("Customer.Country.Name eq 'de'")));
        Assert.Empty(orders.Where(SpoFilter.Parse<RpOrder>("Customer.Country.Name startswith 'd'")));
        Assert.Equal([2, 4, 5], Ids(orders.Where(o => o.Customer!.Country!.Name == null).OrderBy(o => o.Id)));
        Assert.Equal([2, 4, 5], Ids(orders.Where(lambda).OrderBy(o => o.Id)));
        Assert.Equal([2, 4, 5], Ids(orders.Where(SpoFilter.FromJson<RpOrder>(lambda.ToJson())).OrderBy(o => o.Id)));
        Assert.Equal([2, 4, 5], Ids(orders.Where(SpoFilter.Parse<RpOrder>("Customer.Country.Name eq null")).OrderBy(o => o.Id)));
        // A path through the hidden class into a visible one reads null too (the parent join did not match).
        Assert.Equal([6], Ids(orders.Where(o => o.Customer!.Country!.Region!.Name == "north")));
        // Nulls first, then the visible countries; a hidden one is not told apart from a missing one.
        Assert.Equal([2, 4, 5, 1, 3, 6], Ids(orders.OrderBy(o => o.Customer!.Country!.Name).ThenBy(o => o.Id)));
        Assert.Equal([2, 4, 5, 1, 3, 6], Ids(orders.OrderBy("Customer.Country.Name, Id")));
        Assert.Equal([6, 1, 3, 2, 4, 5], Ids(orders.OrderByDescending(o => o.Customer!.Country!.Name).ThenBy(o => o.Id)));
        Assert.Equal(1, orders.Count(o => o.Customer!.Country!.Name == "fr" && o.Id == 1));
        // The customer, one step before, is visible; the key on the customer's row is base-row data, not target data.
        Assert.Equal([2], Ids(orders.Where(o => o.Customer!.Name == "bob")));
        Assert.Equal([2], Ids(orders.Where(o => o.Customer!.Country!.Id == 2)));
        // Counts and groups do not change: the hidden country falls into the null group.
        var groups = orders.GroupBy(o => o.Customer!.Country!.Name).Select(g => new { Name = g.Key, Count = g.Count() }).ToList().OrderBy(g => g.Name).ToList();
        Assert.Equal([("fr", 2), ("se", 1)], groups.Where(g => g.Name is not null).Select(g => (g.Name!, g.Count)));
        Assert.Equal(3, groups.Single(g => g.Name is null).Count);
    }

    [ConformanceFact]
    public void APathToAClassWithAGlobalFilterActsAsANullReference()
    {
        var model = new SpoModelBuilder().AddModule<ReferencePathFilterModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var hidden = seed.CreateObject<RpSecret>(1);
            (hidden.Name, hidden.Visible) = ("hidden", false);
            var shown = seed.CreateObject<RpSecret>(2);
            (shown.Name, shown.Visible) = ("shown", true);
            var customer = seed.CreateObject<RpCustomer>(1);
            customer.Name = "ann";
            var one = seed.CreateObject<RpHolder>(1);
            (one.Secret, one.Customer) = (hidden, customer);
            var two = seed.CreateObject<RpHolder>(2);
            two.Secret = shown;
            seed.CommitChanges();
        }
        using var space = Open(model);
        var holders = space.Query<RpHolder>();

        Assert.Equal(2, holders.Count());
        Assert.Empty(holders.Where(h => h.Secret!.Name == "hidden"));
        Assert.Empty(holders.Where(h => h.Secret!.Name.StartsWith("h")));
        Assert.Empty(holders.Where(SpoFilter.Parse<RpHolder>("Secret.Name eq 'hidden'")));
        Assert.Equal([1], holders.Where(h => h.Secret!.Name == null).Select(h => h.Id).ToList());
        Assert.Equal([2], holders.Where(h => h.Secret!.Name == "shown").Select(h => h.Id).ToList());
        Assert.Equal([1, 2], holders.OrderBy(h => h.Secret!.Name).Select(h => h.Id).ToList());
        // The key on the holder's row says a reference is set, nothing about the target.
        Assert.Equal(2, holders.Count(h => h.Secret != null));
        Assert.Equal(1, holders.Count(h => h.Customer!.Name == "ann"));
    }

    [ConformanceFact]
    public void UniqueInversePathsFilterAndSortLiveDependents()
    {
        var model = new SpoModelBuilder().AddModule<ReferencePathInverseModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var replaced = seed.CreateObject<RpProfileOwner>(1);
            seed.CreateObject<RpProfileOwner>(2);
            var deleted = seed.CreateObject<RpProfileOwner>(3);
            var first = seed.CreateObject<RpProfile>();
            (first.Owner, first.Name) = (replaced, "old");
            var second = seed.CreateObject<RpProfile>();
            (second.Owner, second.Name) = (deleted, "deleted");
            seed.CommitChanges();
            seed.Delete(first);
            seed.Delete(second);
            seed.CommitChanges();
            var replacement = seed.CreateObject<RpProfile>();
            (replacement.Owner, replacement.Name) = (replaced, "new");
            seed.CommitChanges();
        }
        using var space = Open(model);
        var owners = space.Query<RpProfileOwner>();
        Assert.Equal([1], owners.Where(SpoFilter.Parse<RpProfileOwner>("Profile.Name eq ?", ["new"])).Select(o => o.Id).ToList());
        Assert.Equal([2, 3], owners.Where(SpoFilter.Parse<RpProfileOwner>("Profile.Name eq null")).OrderBy(o => o.Id).Select(o => o.Id).ToList());
        Assert.Equal([2, 3, 1], owners.OrderBy("Profile.Name").Select(o => o.Id).ToList());
        Assert.Empty(owners.Where(SpoFilter.Parse<RpProfileOwner>("Profile.Name eq 'old'")).ToList());
    }

    [ConformanceFact]
    public void AScalarPathThroughANonUniqueCollectionIsRefused()
    {
        using var space = Open(Model());
        var orders = space.Query<RpOrder>();
        var filter = SpoFilter.Parse<RpOrder>("Customer.Orders.Total eq 0");
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Where(filter).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.OrderBy("Customer.Orders.Total").ToList());
    }

    [ConformanceFact]
    public void ACollectionInAPathIsRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Where(o => o.Customer!.Orders.Any()).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Where(o => o.Customer!.Orders.Count > 1).ToList());
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<RpOrder>("Customer.Orders eq null"));
        Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda<RpOrder>(o => o.Customer!.Orders.Count > 1));
    }

    [ConformanceFact]
    public void GroupByAPathGroupsTheJoinedRowsAndAMissingReferenceIsTheNullGroup()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var orders = space.Query<RpOrder>();

        var byRegion = orders.GroupBy(o => o.Customer!.Country!.Region!.Name)
            .Select(g => new { Region = g.Key, Count = g.Count(), Total = g.Sum(o => o.Total), Mean = g.Average(o => o.Total) })
            .ToList().OrderBy(g => g.Region, StringComparer.Ordinal)
            .Select(g => ((string?)g.Region, g.Count, g.Total, g.Mean));
        Assert.Equal([((string?)null, 2, 90, 45d), ("north", 2, 80, 40d), ("west", 2, 40, 20d)], byRegion);

        var byRank = orders.Where(o => o.Total > 10).GroupBy(o => (int?)o.Customer!.Rank).Select(g => new { g.Key, Count = g.Count() }).Where(g => g.Count > 0).ToList();
        Assert.Equal(5, byRank.Count);
        Assert.Contains(new { Key = (int?)null, Count = 1 }, byRank);
        Assert.Contains(new { Key = (int?)3, Count = 1 }, byRank);

        // A value-type key must be read as nullable; an aggregate through a path is not supported yet.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.GroupBy(o => o.Customer!.Rank).Select(g => new { g.Key, Count = g.Count() }).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.GroupBy(o => o.Customer!.Name).Select(g => new { g.Key, Rank = g.Sum(o => o.Customer!.Rank) }).ToList());
    }

    [ConformanceFact]
    public void PathsReadRootAndOwnTableFieldsOfAHierarchy()
    {
        var model = new SpoModelBuilder().AddModule<ReferencePathHierarchyModule>().Build(NewProvider());
        using var space = Open(model);

        var customer = space.CreateObject<HaCustomer>(Guid.CreateVersion7());
        customer.Name = "ann";
        var invoice = space.CreateObject<HaInvoice>(Guid.CreateVersion7());
        (invoice.Number, invoice.Customer, invoice.Total) = ("I-1", customer, 5);
        var credit = space.CreateObject<HaCreditNote>(Guid.CreateVersion7());
        (credit.Number, credit.Reason, credit.Original) = ("C-1", "none", invoice);
        space.CreateObject<HaLine>().Document = invoice;
        space.CreateObject<RpCreditHolder>(1).Credit = credit;
        space.CreateObject<RpCreditHolder>(2);
        space.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["I-1"], reader.Query<HaInvoice>().Where(i => i.Customer!.Name == "ann").Select(i => i.Number).ToList());
        Assert.Equal(["C-1", "I-1"], reader.Query<HaDocument>().OrderBy(d => d.Customer!.Name).Select(d => d.Number).ToList());
        Assert.Equal(1, reader.Query<HaCreditNote>().Count(c => c.Customer!.Name == null));
        Assert.Single(reader.Query<HaLine>().Where(SpoFilter.Parse<HaLine>("Document.Number eq 'I-1'")).ToList());
        Assert.Equal([1], reader.Query<RpCreditHolder>().Where(h => h.Credit!.Reason == "none").Select(h => h.Id).ToList());
        Assert.Equal([1], reader.Query<RpCreditHolder>().Where(h => h.Credit!.Original!.Total == 5).Select(h => h.Id).ToList());
        Assert.Equal([2], reader.Query<RpCreditHolder>().Where(h => h.Credit!.Reason == null).Select(h => h.Id).ToList());
    }

    private sealed class HideCredits : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == HaCreditNote.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<HaCreditNote>(c => c.Reason != "private")
                : null;
    }

    private sealed class HideCreditReason : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == HaCreditNote.SpoMetadata.ClrName && field.ClrName == nameof(HaCreditNote.Reason) && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void TheDerivedTargetSuppliesItsReadFilterAndFieldGrants()
    {
        var builder = new SpoModelBuilder().AddModule<ReferencePathHierarchyModule>();
        using (var seed = Open(builder.Build(NewProvider())))
        {
            var credit = seed.CreateObject<HaCreditNote>();
            (credit.Number, credit.Reason) = ("C-1", "private");
            seed.CreateObject<RpCreditHolder>(1).Credit = credit;
            seed.CreateObject<HaLine>().Document = credit;
            seed.CommitChanges();
        }

        var filtered = new SpoModelBuilder().AddModule<ReferencePathHierarchyModule>().UseQueryFilter(new HideCredits()).Build(NewProvider());
        using (var reader = Open(filtered))
        {
            Assert.Equal(1, reader.Query<RpCreditHolder>().Count(h => h.Credit!.Reason == null));
            Assert.Equal(1, reader.Query<HaLine>().Count(l => l.Document!.Number == null));
        }

        var guarded = new SpoModelBuilder().AddModule<ReferencePathHierarchyModule>().UseFieldAccess(new HideCreditReason()).Build(NewProvider());
        using var restricted = Open(guarded);
        Assert.Equal("SPO1169", Assert.Throws<SpoFieldNotGrantedException>(() =>
            restricted.Query<RpCreditHolder>().Count(h => h.Credit!.Reason == "private")).Code);
    }
}
