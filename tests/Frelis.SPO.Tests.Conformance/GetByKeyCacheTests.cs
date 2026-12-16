using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("6b2e4d71-1c3f-4a58-9d60-e1f2a3b4c701")]
public partial class GcGuid : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
}

[SpoEntity("6b2e4d71-1c3f-4a58-9d60-e1f2a3b4c702")]
[SpoMaxLength(40)]
public partial class GcText : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("6b2e4d71-1c3f-4a58-9d60-e1f2a3b4c703")]
public partial class GcInt : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("6b2e4d71-1c3f-4a58-9d60-e1f2a3b4c704")]
public partial class GcLong : SPOLiteObject<long>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class GetByKeyCacheModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [GcGuid.SpoMetadata, GcText.SpoMetadata, GcInt.SpoMetadata, GcLong.SpoMetadata];
}

/// <summary>The cached select-by-key of the typed row path (card P1.F6b.2, D-118 (2)). Every suite runs in verify mode, so each hit here is also rendered cold and compared.</summary>
public abstract class GetByKeyCacheTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    private sealed class NoSecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == "Secret" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(bool tenant = false, bool guarded = false)
    {
        var builder = new SpoModelBuilder().AddModule<GetByKeyCacheModule>();
        if (tenant)
            builder.UseTenantMode();
        if (guarded)
            builder.UseFieldAccess(new NoSecret());
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    [ConformanceFact]
    public void ASecondGetOfTheSameTypeRendersNoSqlAndReturnsTheRightObjectForEveryKeyType()
    {
        var model = Model();
        var guid = Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-000000000081");
        using (var seed = Open(model))
        {
            seed.CreateObject<GcGuid>(guid).Name = "guid";
            seed.CreateObject<GcText>("k-1").Name = "text";
            seed.CreateObject<GcInt>(7).Name = "int";
            seed.CreateObject<GcLong>(8_000_000_000L).Name = "long";
            seed.CommitChanges();
        }
        var cache = model.StatementCache!;

        // Each type: the first read of a fresh ObjectSpace misses, the second ObjectSpace hits and gets its own object.
        foreach (var (read, expected) in new (Func<ISpoObjectSpace, string?>, string)[]
        {
            (s => s.GetObjectByKey<GcGuid>(guid)?.Name, "guid"),
            (s => s.GetObjectByKey<GcText>("k-1")?.Name, "text"),
            (s => s.GetObjectByKey<GcInt>(7)?.Name, "int"),
            (s => s.GetObjectByKey<GcLong>(8_000_000_000L)?.Name, "long"),
        })
        {
            var (hits, misses) = (cache.Hits, cache.Misses);
            using (var first = Open(model))
                Assert.Equal(expected, read(first));
            Assert.Equal((hits, misses + 1), (cache.Hits, cache.Misses));
            using (var second = Open(model))
                Assert.Equal(expected, read(second));
            Assert.Equal((hits + 1, misses + 1), (cache.Hits, cache.Misses));
        }
    }

    [ConformanceFact]
    public void AMissingRowAndAHitOnTheIdentityMapNeedNoStatementFromTheCache()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            seed.CreateObject<GcInt>(1).Name = "one";
            seed.CommitChanges();
        }
        var cache = model.StatementCache!;
        using var space = Open(model);
        Assert.Null(space.GetObjectByKey<GcInt>(99)); // a statement, no row
        var one = space.GetObjectByKey<GcInt>(1)!;
        var asked = cache.Hits + cache.Misses;
        Assert.Same(one, space.GetObjectByKey<GcInt>(1)); // the identity map: no statement at all
        Assert.Equal(asked, cache.Hits + cache.Misses);
    }

    [ConformanceFact]
    public void TwoTenantsShareOneEntryAndNeverSeeEachOthersRowsWithAWarmCache()
    {
        var model = Model(tenant: true);
        foreach (var (tenant, name) in new[] { (TenantA, "a"), (TenantB, "b") })
        {
            using var seed = OpenAs(model, tenant);
            seed.CreateObject<GcInt>(1).Name = name; // the same key in both tenants
            seed.CreateObject<GcInt>(tenant == TenantA ? 2 : 3).Name = name + "-only";
            seed.CommitChanges();
        }
        var cache = model.StatementCache!;

        for (var round = 0; round < 3; round++)
        {
            using (var a = OpenAs(model, TenantA))
            {
                Assert.Equal("a", a.GetObjectByKey<GcInt>(1)!.Name);
                Assert.Null(a.GetObjectByKey<GcInt>(3)); // tenant B's row
            }
            using (var b = OpenAs(model, TenantB))
            {
                Assert.Equal("b", b.GetObjectByKey<GcInt>(1)!.Name);
                Assert.Null(b.GetObjectByKey<GcInt>(2));
            }
        }
        // One shape for the entity, whatever the tenant: the rest were hits.
        Assert.Equal(1, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements));
        Assert.True(cache.Hits >= 8);
    }

    [ConformanceFact]
    public void AReadDeniedFieldReadsTypedAndIsCachedUnderItsOwnMask()
    {
        var model = Model(guarded: true);
        using (var seed = Db.OpenObjectSpace(Model()))
        {
            var item = seed.CreateObject<GcGuid>();
            (item.Name, item.Secret) = ("n", "s");
            seed.CommitChanges();
        }
        var cache = model.StatementCache!;
        Guid id;
        using (var probe = Db.OpenObjectSpace(Model()))
            id = probe.Query<GcGuid>().Select(x => x.Id).ToList().Single();

        var before = cache.Uncacheable;
        using var space = OpenAs(model);
        var read = space.GetObjectByKey<GcGuid>(id)!;

        Assert.Equal("n", read.Name);
        Assert.Throws<SpoFieldNotGrantedException>(() => read.Secret);
        // Card P1.F6.3b: typed and cached, under a key that holds the field-access mask. A remote client does not run the statement.
        if (!_remote)
        {
            Assert.Equal(before, cache.Uncacheable);
            Assert.Equal(1, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements));
        }
    }

    [ConformanceFact]
    public void ASizeOfZeroReadsExactlyAsBefore()
    {
        var definition = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.StatementCacheSize = 0));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<GcInt>(1).Name = "one";
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal("one", space.GetObjectByKey<GcInt>(1)!.Name);
    }

    [ConformanceFact]
    public void AWarmGetRendersNothingAndRunsNoColdRenderingOnEveryProvider()
    {
        var definition = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().Define();
        var provider = NewProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<GcInt>(1).Name = "one";
            seed.CommitChanges();
        }
        var cache = ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache!;
        cache.Verify = false; // verify mode renders every hit cold on purpose; this test measures the plain hit
        using (var first = factory.CreateObjectSpace())
            _ = first.GetObjectByKey<GcInt>(1); // the one cold rendering
        var (hits, misses, count) = (cache.Hits, cache.Misses, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements));

        for (var i = 0; i < 25; i++)
        {
            using var space = factory.CreateObjectSpace();
            Assert.Equal("one", space.GetObjectByKey<GcInt>(1)!.Name);
        }

        // Every warm get was a hit: no miss means no cold rendering, and no new entry was made.
        Assert.Equal((hits + 25, misses, count), (cache.Hits, cache.Misses, cache.Count(Frelis.SPO.Core.Sql.StatementPartition.Statements)));
    }

    [ConformanceFact]
    public void OnSqliteAWarmCacheAllocatesLessPerGetThanRenderingEveryTime()
    {
        var provider = NewProvider();
        if (provider.Name != "SQLite")
            return; // a driver's own allocations (tens of KB on PostgreSQL) drown the saving of about 1.4 KB; the exact counter test above covers every provider
        var definition = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().Define();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var cached = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        using var plain = SpoDataLayers.Create(d => d.Default(definition, NewProvider(), connectionString, o => o.StatementCacheSize = 0));
        using (var seed = cached.CreateObjectSpace())
        {
            seed.CreateObject<GcInt>(1).Name = "one";
            seed.CommitChanges();
        }

        const int GetsPerBatch = 256;

        static void ReadBatch(ISpoObjectSpaceFactory factory)
        {
            for (var i = 0; i < GetsPerBatch; i++)
            {
                using var space = factory.CreateObjectSpace();
                _ = space.GetObjectByKey<GcInt>(1);
            }
        }

        static long AllocatedInBatch(ISpoObjectSpaceFactory factory)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            ReadBatch(factory);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // Verify mode renders every hit cold as well, which is the opposite of what is measured here.
        ((SpoObjectSpaceFactory)cached).Layer(null).Model.StatementCache!.Verify = false;

        // Both models, their provider pools, and the tiered call paths need to warm before the comparison.
        for (var i = 0; i < 4; i++)
        {
            ReadBatch(cached);
            ReadBatch(plain);
        }

        // Pair adjacent measurements and alternate their order so a change during the run does not favor one path.
        var ratios = new double[7];
        for (var i = 0; i < ratios.Length; i++)
        {
            var cachedFirst = i % 2 == 0;
            var first = AllocatedInBatch(cachedFirst ? cached : plain);
            var second = AllocatedInBatch(cachedFirst ? plain : cached);
            ratios[i] = cachedFirst ? (double)first / second : (double)second / first;
        }
        Array.Sort(ratios);

        var medianRatio = ratios[ratios.Length / 2];
        Assert.True(medianRatio < 0.95, $"Cached/uncached median allocation ratio {medianRatio:P1}. Expected below 95%.");
    }
}
