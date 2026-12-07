using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The template render cache (card P1.F6.15): a cached plan renders its SQL once, and a later query of the shape binds the text and fills the
/// parameters from its own values. The statement is the cold rendering's, byte for byte and parameter for parameter, for every shape it serves.
/// </summary>
public abstract class RenderCacheTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000000{n}");

    private SpoModel Model() => new SpoModelBuilder().AddModule<FindModule>()
        .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Build(NewProvider());

    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        foreach (var (key, name, rank, note) in new (int, string, int, string?)[] { (1, "a", 5, "n"), (2, "b", 5, null), (3, "c", 7, "n"), (4, "d", 9, null) })
        {
            var item = space.CreateObject<FoItem>(K(key));
            (item.Name, item.Rank, item.Note, item.Active) = (name, rank, note, true);
        }
        space.CommitChanges();
    }

    private static string[] Names(IEnumerable<FoItem> items) => [.. items.Select(i => i.Name)];

    [ConformanceFact]
    public void AWarmQueryAndAWarmFindObjectRenderNoSqlAndReturnTheRightRows()
    {
        if (_remote)
            return; // the client model has no statement cache; the server's own ObjectSpace answers
        var model = Model();
        Seed(model);
        var cache = model.StatementCache!;
        using var space = Open(model);
        List<FoItem> Page(int rank) => space.Query<FoItem>().Where(i => i.Rank == rank && i.Active).OrderBy(i => i.Name).Skip(0).Take(10).ToList();

        Assert.Equal(["a", "b"], Names(Page(5)));
        var cold = cache.RenderedCold;
        var warm = cache.RenderedWarm;
        Assert.Equal(["c"], Names(Page(7)));
        Assert.Empty(Page(6));
        Assert.Equal(["a", "b"], Names(Page(5)));
        Assert.Equal(cold, cache.RenderedCold); // no SQL rendered
        Assert.Equal(warm + 3, cache.RenderedWarm);

        // FindObject, by lambda and by filter: the first call renders, the next calls render nothing.
        Assert.Equal("a", space.FindObject<FoItem>(i => i.Name == "a")!.Name);
        cold = cache.RenderedCold;
        warm = cache.RenderedWarm;
        Assert.Equal("c", space.FindObject<FoItem>(i => i.Name == "c")!.Name);
        Assert.Null(space.FindObject<FoItem>(i => i.Name == "zz"));
        Assert.Equal(cold, cache.RenderedCold);
        Assert.Equal(warm + 2, cache.RenderedWarm);

        Assert.Equal("b", space.FindObject<FoItem>(SpoFilter.FromLambda<FoItem>(i => i.Rank == 5 && i.Name == "b"))!.Name);
        cold = cache.RenderedCold;
        Assert.Equal("a", space.FindObject<FoItem>(SpoFilter.FromLambda<FoItem>(i => i.Rank == 5 && i.Name == "a"))!.Name);
        Assert.Equal(cold, cache.RenderedCold);
    }

    // Every query a random simple shape makes, rendered through its plan and rendered cold: the same text, and parameters of the same types and values.
    [ConformanceFact]
    public void AWarmStatementIsTheColdStatementForEveryRandomShape()
    {
        if (_remote)
            return;
        var seeded = Model();
        Seed(seeded);
        var definition = new SpoModelBuilder().AddModule<FindModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Define();
        var inner = NewProvider();
        var renderer = ((ISqlRendererProvider)inner).Renderer;
        var mismatches = new List<string>();
        var compared = 0;
        var provider = CommitFaultProvider.Wrap(inner, onQuery: q =>
        {
            if (q.Render is null)
                return;
            var through = renderer.Select(q);
            var cold = renderer.Select(q with { Render = null });
            compared++;
            if (!SelectTemplate.Same(through, cold))
                mismatches.Add($"{cold.Text} | {string.Join(", ", cold.Parameters)} <> {through.Text} | {string.Join(", ", through.Parameters)}");
        });
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        var offProvider = NewProvider();
        using var offFactory = SpoDataLayers.Create(d => d.Default(definition, offProvider, offProvider.HasConnectionSource ? null : Db.ConnectionString, o => o.StatementCacheSize = 0));
        var random = new Random(20_261_125);
        using var space = factory.CreateObjectSpace();
        using var offSpace = offFactory.CreateObjectSpace();
        for (var i = 0; i < 400; i++)
        {
            var seed = random.Next();
            Assert.Equal(Names(SimpleQueryCacheTests.RunRandom(offSpace, new Random(seed))), Names(SimpleQueryCacheTests.RunRandom(space, new Random(seed))));
        }

        Assert.Empty(mismatches);
        Assert.True(compared > 200, $"{compared} queries compared");
        var cache = ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache!;
        Assert.True(cache.RenderedWarm > 150, $"{cache.RenderedWarm} statements came from a template, {cache.RenderedCold} were rendered");
    }

    private sealed class PerUser : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (operation != SpoOperation.Read || type.ClrName != QfNote.SpoMetadata.ClrName)
                return null;
            return context.UserId switch
            {
                "alice" => SpoFilter.FromLambda<QfNote>(x => x.CreatedBy == SpoFilterContext.UserId),
                "limited" => SpoFilter.FromLambda<QfNote>(x => x.Amount > 50),
                _ => null, // the auditor reads everything
            };
        }
    }

    // Plans hold no scope: contexts with different query filters share a plan, and each gets its own filter applied, whichever ran the shape first.
    [ConformanceFact]
    public void ContextsWithDifferentFiltersShareAPlanAndEachKeepsItsOwnFilter()
    {
        if (_remote)
            return;
        var plain = new SpoModelBuilder().AddModule<QueryFilterSeamModule>().Build(NewProvider());
        ISpoObjectSpace OpenAs(SpoModel m, string user) => Db.OpenObjectSpace(m, SpoExecutionContext.Create(b => b.UserId = user));
        foreach (var (user, id, amount) in new[] { ("alice", 1, 10), ("alice", 2, 20), ("bob", 3, 100), ("alice", 4, 40), ("bob", 5, 500) })
        {
            using var seed = OpenAs(plain, user);
            var note = seed.CreateObject<QfNote>(id);
            (note.Text, note.Amount) = (user[0] + id.ToString(System.Globalization.CultureInfo.InvariantCulture), amount);
            seed.CommitChanges();
        }
        var model = new SpoModelBuilder().AddModule<QueryFilterSeamModule>().UseQueryFilter(new PerUser()).Build(NewProvider());
        var cache = model.StatementCache!;

        for (var round = 0; round < 3; round++)
        {
            foreach (var (user, expected, found) in new[] { ("limited", new[] { 3, 5 }, (int?)null), ("alice", [2, 4], 4), ("auditor", [2, 3, 4, 5], 4), ("alice", [2, 4], 4), ("limited", [3, 5], null) })
            {
                using var space = OpenAs(model, user);
                Assert.Equal(expected, space.Query<QfNote>().Where(x => x.Amount > 15).OrderBy(x => x.Id).ToList().Select(x => x.Id));
                Assert.Equal(found, space.FindObject<QfNote>(x => x.Amount == 40)?.Id);
            }
        }

        Assert.Equal(2, cache.Count(StatementPartition.Queries)); // one plan for the query, one for FindObject, for all three contexts
        Assert.True(cache.RenderedWarm > 0);
    }

    private sealed class SalaryForBossOnly : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == "Salary" && context.UserId != "boss" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // Plans hold no field access either: a context that may not read a field and one that may share a plan, and each reads what it is granted.
    [ConformanceFact]
    public void ContextsWithDifferentWithheldFieldsShareAPlanAndEachKeepsItsOwn()
    {
        if (_remote)
            return;
        var plain = new SpoModelBuilder().AddModule<FieldAccessModule>().Build(NewProvider());
        using (var seed = Db.OpenObjectSpace(plain, SpoExecutionContext.Create(b => b.UserId = "boss")))
        {
            foreach (var (id, name, salary, grade) in new[] { (1, "ann", 5000, 3), (2, "bob", 7000, 4) })
            {
                var employee = seed.CreateObject<FaEmployee>(id);
                (employee.Name, employee.Salary, employee.Grade) = (name, salary, grade);
            }
            seed.CommitChanges();
        }
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseFieldAccess(new SalaryForBossOnly()).Build(NewProvider());
        var cache = model.StatementCache!;

        for (var round = 0; round < 3; round++)
        {
            foreach (var user in new[] { "alice", "boss", "alice", "boss" })
            {
                using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = user));
                var rows = space.Query<FaEmployee>().Where(e => e.Grade >= 3).OrderBy(e => e.Id).ToList();
                Assert.Equal(["ann", "bob"], rows.Select(e => e.Name));
                if (user == "boss")
                    Assert.Equal([5000, 7000], rows.Select(e => e.Salary));
                else
                    Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() => rows[0].Salary);
            }
        }

        Assert.Equal(1, cache.Count(StatementPartition.Queries));
    }

    [ConformanceFact]
    public void TenantsShareAPlanAndBindTheirOwnTenantValue()
    {
        if (_remote)
            return;
        var tenantA = new Guid("0195f3a0-0000-7000-8000-0000000000a1");
        var tenantB = new Guid("0195f3a0-0000-7000-8000-0000000000b2");
        var model = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().UseTenantMode().Build(NewProvider());
        ISpoObjectSpace OpenAs(Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));
        foreach (var (tenant, name, id) in new[] { (tenantA, "a", 2), (tenantB, "b", 3) })
        {
            using var seed = OpenAs(tenant);
            seed.CreateObject<GcInt>(1).Name = name;
            seed.CreateObject<GcInt>(id).Name = name;
            seed.CommitChanges();
        }
        var cache = model.StatementCache!;

        for (var round = 0; round < 3; round++)
        {
            using (var a = OpenAs(tenantA))
                Assert.Equal([1, 2], a.Query<GcInt>().Where(g => g.Name == "a").OrderBy(g => g.Id).Skip(0).Take(5).ToList().Select(g => g.Id));
            using (var b = OpenAs(tenantB))
                Assert.Equal([1, 3], b.Query<GcInt>().Where(g => g.Name == "b").OrderBy(g => g.Id).Skip(0).Take(5).ToList().Select(g => g.Id));
        }

        Assert.True(cache.RenderedWarm >= 4, $"{cache.RenderedWarm} warm, {cache.RenderedCold} cold");
    }

    [ConformanceTheory]
    [InlineData("' OR '1'='1")]
    [InlineData("a'; DROP TABLE FoItem; --")]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("\\")]
    public void AHostileValueStaysDataOnAWarmTemplate(string payload)
    {
        if (_remote)
            return;
        var model = Model();
        Seed(model);
        using var space = Open(model);
        List<FoItem> ByName(string name) => space.Query<FoItem>().Where(i => i.Name == name || i.Name.StartsWith(name)).OrderBy(i => i.Name).Skip(0).Take(10).ToList();

        Assert.Equal(["a"], Names(ByName("a")));
        Assert.Empty(ByName(payload)); // the template is warm now
        Assert.Equal(["b"], Names(ByName("b")));
        Assert.Empty(ByName(payload));
        Assert.Equal(4, space.Query<FoItem>().Count()); // the table is still there
    }
}
