using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract partial class ReferencePathTests
{
    [ConformanceFact]
    public void IncludePathsSavedFiltersAndPageCountsReuseTheirPlansAndSql()
    {
        if (cacheFixtureIsRemote)
            return; // The cache belongs to the provider ObjectSpace.
        var model = Model();
        Seed(model);
        var cache = model.StatementCache!;
        cache.Verify = false;

        int[] Page(SpoFilter filter, int pageSize)
        {
            using var space = Open(model);
            var result = space.Query<RpOrder>().Include(order => order.Customer!).ThenInclude(customer => customer.Country)
                .Where(filter).OrderBy(order => order.Customer!.Country!.Name).ToPage(1, pageSize, count: true);
            Assert.Equal((long?)result.Items.Count, result.TotalCount);
            Assert.All(result.Items, order => Assert.NotNull(order.Customer!.Country));
            return [.. result.Items.Select(order => order.Id)];
        }

        Assert.Equal([1, 3], Page(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["ann"]), 2));
        var (hits, cold, warm) = (cache.Hits, cache.RenderedCold, cache.RenderedWarm);
        var saved = SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["bob"]);
        Assert.Equal([2], Page(SpoFilter.FromJson<RpOrder>(saved.ToJson()), 3));
        Assert.Equal(hits + 4, cache.Hits); // The page, its two keyed include loads, and the total.
        Assert.Equal(cold, cache.RenderedCold);
        Assert.Equal(warm + 4, cache.RenderedWarm);

        using var search = Open(model);
        Assert.Equal(1, search.FindObject<RpOrder>(q => q.Customer!.Name == "ann")!.Id);
        Assert.Equal(1, search.FindObject<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["ann"]))!.Id);
        (hits, cold, warm) = (cache.Hits, cache.RenderedCold, cache.RenderedWarm);
        Assert.Equal(2, search.FindObject<RpOrder>(q => q.Customer!.Name == "bob")!.Id);
        Assert.Equal(6, search.FindObject<RpOrder>(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["dan"]))!.Id);
        Assert.Equal((hits + 2, cold, warm + 2), (cache.Hits, cache.RenderedCold, cache.RenderedWarm));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerModeCollectionReusesPlansWhenFilterValuesChange(bool ordered)
    {
        if (cacheFixtureIsRemote)
            return;
        Seed(Model());
        var definition = new SpoModelBuilder().AddModule<ReferencePathModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        using var space = factory.CreateObjectSpace();
        using var collection = space.CreateServerCollection<RpOrder>(q =>
        {
            var included = q.Include(order => order.Customer);
            return ordered ? included.OrderBy(order => order.Customer!.Name) : included;
        }, pageSize: 2);
        var cache = ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache!;
        cache.Verify = false;

        collection.Filter(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["ann"]));
        Assert.Equal(2, collection.Count);
        Assert.Equal(1, collection[0].Id);
        var (hits, cold, warm) = (cache.Hits, cache.RenderedCold, cache.RenderedWarm);
        collection.Filter(SpoFilter.Parse<RpOrder>("Customer.Name eq ?", ["bob"]));
        Assert.Equal(2, Assert.Single(collection).Id);
        Assert.True(cache.Hits >= hits + 2);
        Assert.Equal(cold, cache.RenderedCold);
        Assert.True(cache.RenderedWarm >= warm + 2);
    }

    private sealed class CustomerVisibility : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata metadata, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && metadata.Id == RpCustomer.SpoMetadata.Id
                ? SpoFilter.FromLambda<RpCustomer>(customer => customer.Name == SpoFilterContext.UserId)
                : null;
    }

    [ConformanceFact]
    public void ASharedPathPlanBindsEachTenantsAndReadFiltersOwnValues()
    {
        if (cacheFixtureIsRemote)
            return;
        var tenantA = Guid.Parse("ece608b6-3e82-4c56-9859-028430d8ae6d");
        var tenantB = Guid.Parse("3f89b6ee-837a-43f9-a46d-d308f1d4382d");
        var seedModel = new SpoModelBuilder().AddModule<ReferencePathModule>().UseTenantMode().Build(NewProvider());
        foreach (var (tenant, reversed) in new[] { (tenantA, false), (tenantB, true) })
        {
            using var seed = Db.OpenObjectSpace(seedModel, Context(tenant, "seed"));
            var first = seed.CreateObject<RpCustomer>(1);
            first.Name = reversed ? "right" : "left";
            var second = seed.CreateObject<RpCustomer>(2);
            second.Name = reversed ? "left" : "right";
            seed.CreateObject<RpOrder>(1).Customer = first;
            seed.CreateObject<RpOrder>(2).Customer = second;
            seed.CommitChanges();
        }

        var model = new SpoModelBuilder().AddModule<ReferencePathModule>().UseTenantMode().UseQueryFilter(new CustomerVisibility()).Build(NewProvider());
        var cache = model.StatementCache!;
        foreach (var (tenant, user, expected) in new[] { (tenantA, "left", 1), (tenantA, "right", 2), (tenantB, "left", 2), (tenantB, "right", 1) })
        {
            using var space = Db.OpenObjectSpace(model, Context(tenant, user));
            Assert.Equal([expected], Ids(space.Query<RpOrder>().Where(order => order.Customer!.Name != null).OrderBy(order => order.Id)));
            Assert.Equal(expected, space.FindObject<RpOrder>(order => order.Customer!.Name != null)!.Id);
        }
        Assert.Equal(2, cache.RenderedCold);
        Assert.Equal(6, cache.RenderedWarm);

        static ISpoExecutionContext Context(Guid tenant, string user) => SpoExecutionContext.Create(b =>
        {
            b.TenantId = tenant;
            b.UserId = user;
        });
    }

    [ConformanceFact]
    public void SeededIncludedPathQueriesMatchSqlParametersAndRowsWithTheCacheOff()
    {
        if (cacheFixtureIsRemote)
            return;
        Seed(Model());
        var definition = new SpoModelBuilder().AddModule<ReferencePathModule>().Define();
        var renderedOn = new List<SqlStatement>();
        var renderedOff = new List<SqlStatement>();
        var providerOn = Recording(renderedOn);
        var providerOff = Recording(renderedOff);
        using var factoryOn = SpoDataLayers.Create(d => d.Default(definition, providerOn, providerOn.HasConnectionSource ? null : Db.ConnectionString));
        using var factoryOff = SpoDataLayers.Create(d => d.Default(definition, providerOff, providerOff.HasConnectionSource ? null : Db.ConnectionString, o => o.StatementCacheSize = 0));
        using var spaceOn = factoryOn.CreateObjectSpace();
        using var spaceOff = factoryOff.CreateObjectSpace();

        var random = new Random(20_261_214);
        for (var i = 0; i < 160; i++)
        {
            var selection = (Include: random.Next(3), All: random.Next(2) == 1, Region: new[] { null, "north", "west" }[random.Next(3)],
                Min: 10 * random.Next(5), Take: random.Next(1, 6), Skip: random.Next(1, 3));
            renderedOn.Clear();
            renderedOff.Clear();
            Assert.Equal(Run(spaceOff), Run(spaceOn));
            Assert.Equal(renderedOff.Count, renderedOn.Count);
            Assert.All(renderedOn.Zip(renderedOff), pair => Assert.True(SelectTemplate.Same(pair.First, pair.Second)));

            int[] Run(ISpoObjectSpace space)
            {
                var query = space.Query<RpOrder>();
                query = selection.Include switch
                {
                    1 => query.Include(order => order.Customer),
                    2 => query.Include(order => order.Customer!).ThenInclude(customer => customer.Country),
                    _ => query,
                };
                var (all, name, min) = (selection.All, selection.Region, selection.Min);
                var filter = SpoFilter.Parse<RpOrder>("Total ge ?", [min]);
                return [.. query.Where(order => all || order.Customer!.Country!.Region!.Name == name).Where(filter)
                    .OrderBy(order => order.Customer!.Name).ThenBy(order => order.Id).Skip(selection.Skip).Take(selection.Take)
                    .ToList().Select(order => order.Id)];
            }
        }

        var cache = ((SpoObjectSpaceFactory)factoryOn).Layer(null).Model.StatementCache!;
        Assert.True(cache.RenderedWarm > 100, $"{cache.RenderedWarm} warm statements");

        ISpoProvider Recording(List<SqlStatement> statements)
        {
            var provider = NewProvider();
            var renderer = ((ISqlRendererProvider)provider).Renderer;
            return CommitFaultProvider.Wrap(provider, onQuery: query => statements.Add(renderer.Select(query)));
        }
    }

    [ConformanceFact]
    public void WarmSavedListsStayParameterizedAndUseTheSameProviderBucket()
    {
        if (cacheFixtureIsRemote)
            return;
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var cache = model.StatementCache!;
        cache.Verify = true;

        int[] Run(string[] names)
        {
            var filter = SpoFilter.FromLambda<RpOrder>(order => Enumerable.Contains(names, order.Customer!.Name));
            return [.. Ids(space.Query<RpOrder>().Where(filter).OrderBy(order => order.Id))];
        }

        Assert.Equal([1, 2, 3], Run(["ann", "bob", "nobody"]));
        var (hits, cold, warm) = (cache.Hits, cache.RenderedCold, cache.RenderedWarm);
        Assert.Equal([6], Run(["dan", "%", "_", "invalid' filter name"]));
        Assert.Equal((hits + 1, cold, warm + 1), (cache.Hits, cache.RenderedCold, cache.RenderedWarm));
        var before = cache.Count(StatementPartition.Queries);
        var badField = new SpoFilter(typeof(RpOrder),
            new SpoFilterComparison("Customer.Missing", SpoComparisonOperator.Equal, new SpoFilterLiteral("ann")));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpOrder>().Where(badField).ToList()).Code);
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFilterSyntaxException>(() => SpoFilter.Parse<RpOrder>("Customer.Missing eq ?", ["ann"]));
        Assert.Equal(before, cache.Count(StatementPartition.Queries));
    }

    [ConformanceFact]
    public void WarmPagingChecksTemporalAndDecimalValuesAsTheColdPathDoes()
    {
        if (cacheFixtureIsRemote)
            return;
        var utc = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
        var builder = new SpoModelBuilder().AddModule<DispatchModule>().AddModule<FindModule>()
            .UseStorageFormats(new SpoStorageFormats { DateTime = SpoDateTimeFormat.TextUtc, Decimal = SpoDecimalFormat.ScaledInteger });
        using (var seed = Open(builder.Build(NewProvider())))
        {
            seed.CreateObject<Dispatch>().Due = utc;
            seed.CreateObject<PricedLine>().Amount = 1.50m;
            seed.CommitChanges();
        }
        var definition = builder.Define();
        var warmProvider = NewProvider();
        var coldProvider = NewProvider();
        using var warmFactory = SpoDataLayers.Create(d => d.Default(definition, warmProvider, warmProvider.HasConnectionSource ? null : Db.ConnectionString));
        using var coldFactory = SpoDataLayers.Create(d => d.Default(definition, coldProvider, coldProvider.HasConnectionSource ? null : Db.ConnectionString, o => o.StatementCacheSize = 0));
        using var warm = warmFactory.CreateObjectSpace();
        using var cold = coldFactory.CreateObjectSpace();
        static void Dates(ISpoObjectSpace space, DateTime due) =>
            _ = space.Query<Dispatch>().Where(d => d.Due == due).OrderBy(d => d.Id).ToPage(1, 1);
        static void Prices(ISpoObjectSpace space, decimal amount) =>
            _ = space.Query<PricedLine>().Where(l => l.Amount == amount).OrderBy(l => l.Id).ToPage(1, 1);

        Dates(warm, utc);
        Prices(warm, 1.50m);
        Compare(() => Dates(warm, utc.AddTicks(1)), () => Dates(cold, utc.AddTicks(1)));
        Compare(() => Dates(warm, DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)), () => Dates(cold, DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)));
        Compare(() => Prices(warm, 1.501m), () => Prices(cold, 1.501m));

        static void Compare(Action warm, Action cold)
        {
            var coldFailure = Record.Exception(cold);
            Assert.NotNull(coldFailure);
            var warmFailure = Record.Exception(warm);
            Assert.NotNull(warmFailure);
            Assert.Equal(coldFailure.GetType(), warmFailure.GetType());
            Assert.Equal(coldFailure.Message, warmFailure.Message);
        }
    }
}
