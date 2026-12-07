using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The statement cache of a data layer (card P1.F6b.1): its option, its size, and the migration run that clears it.</summary>
public abstract class StatementCacheLayerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpaceFactory Factory(Action<SpoDataLayerOptions>? configure = null)
    {
        var definition = new SpoModelBuilder().AddModule<BulkAuditModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, configure));
    }

    private static SpoStatementCache? CacheOf(ISpoObjectSpaceFactory factory) => ((SpoObjectSpaceFactory)factory).Layer(null).Model.StatementCache;

    [ConformanceFact]
    public void TheLayerHasACacheOfTheDefaultSizeAndAnOptionChangesIt()
    {
        using (var factory = Factory())
            Assert.Equal(1_024, CacheOf(factory)!.Capacity);
        using (var factory = Factory(o => o.StatementCacheSize = 32))
            Assert.Equal(32, CacheOf(factory)!.Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoDataLayerOptions().StatementCacheSize = -1);
        Assert.Null(new SpoDataLayerOptions().StatementCacheSize); // null takes the default
    }

    [ConformanceFact]
    public void ASizeOfZeroSwitchesTheCacheOffAndObjectSpacesBehaveAsBefore()
    {
        using var factory = Factory(o => o.StatementCacheSize = 0);
        Assert.Null(CacheOf(factory));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkItem>(1).Name = "a";
        space.CommitChanges();
        Assert.Equal("a", space.GetObjectByKey<BkItem>(1)!.Name);
    }

    [ConformanceFact]
    public void AMigrationRunClearsTheLayersCache()
    {
        using var factory = Factory();
        var cache = CacheOf(factory)!;
        var key = new StatementShapeKeyBuilder().Operation(StatementOperation.SelectByKey).TryBuild(out var made) ? made : throw new InvalidOperationException();
        cache.Add(StatementPartition.Statements, key, new StatementCacheEntry("select 1", []));
        Assert.Equal(1, cache.Count(StatementPartition.Statements));

        factory.Migrate();

        Assert.Equal(0, cache.Count(StatementPartition.Statements));
    }

    [ConformanceFact]
    public void TwoLayersDoNotShareACache()
    {
        using var one = Factory();
        using var two = Factory();
        Assert.NotSame(CacheOf(one), CacheOf(two));
    }
}
