using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// A data layer resolved at run time on SQLite (card P1.F10.13): the bound on active targets and eviction over many keys, and the marker
/// test that no part of a target's connection string reaches a message or the trace.
/// </summary>
public sealed class SqliteResolvedLayerTests
{
    private const string Layer = "tenants";

    // Each key is its own in-memory database (the layer anchors it), made by the registered sqlite provider factory, so the target owns
    // its provider and its database dies with the target.
    private sealed class KeyResolver : ISpoDataLayerResolver
    {
        public SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
        {
            var key = request.TargetKey ?? request.Context.UserId ?? throw new InvalidOperationException("No user.");
            return SpoDataLayerTarget.FromFactory(key, new SqliteProviderFactory(), SpoProviderSettings.FromConnectionString("Data Source=:memory:"));
        }
    }

    private static SpoObjectSpaceOptions As(string key) => new() { Context = SpoExecutionContext.Create(b => b.UserId = key) };

    private static SpoResolvedDataLayer ResolvedOf(ISpoObjectSpaceFactory factory) => ((SpoObjectSpaceFactory)factory).Resolved(Layer);

    private static SpoModelDefinition Definition(RecordingTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<TenantIsolationModule>();
        return (trace is null ? builder : builder.UseTrace(trace)).Define();
    }

    private static ISpoObjectSpaceFactory Factory(int max, RecordingTrace? trace = null) =>
        SpoDataLayers.Create(d => d
            .Default(Definition(trace), new SqliteProvider(), "Data Source=:memory:")
            .AddResolved(Layer, Definition(trace), new KeyResolver(), o => o.MaxResolvedLayers = max));

    [Fact]
    public void ThreeHundredKeysKeepAtMostTheLimitActiveDisposeEvictedOnesAndNeverEvictAnOpenObjectSpace()
    {
        using var factory = Factory(16);
        using var held = factory.CreateObjectSpace(As("key-0"), Layer);
        held.CreateObject<TiAccount>(1).Name = "held";
        held.CommitChanges();
        var heldLayer = ResolvedOf(factory).Active("key-0")!;
        var first = new List<SpoDataLayer>();

        for (var i = 1; i < 300; i++)
        {
            using (var space = factory.CreateObjectSpace(As("key-" + i), Layer))
            {
                space.CreateObject<TiAccount>(i).Name = "n" + i;
                space.CommitChanges();
            }
            if (i <= 3)
                first.Add(ResolvedOf(factory).Active("key-" + i)!);
            Assert.True(ResolvedOf(factory).ActiveTargets <= 16);
        }

        // The held ObjectSpace kept its target; the early keys were evicted and disposed, their in-memory databases with them.
        Assert.Same(heldLayer, ResolvedOf(factory).Active("key-0"));
        Assert.False(heldLayer.IsDisposed);
        Assert.Equal(["held"], held.Query<TiAccount>().Select(a => a.Name).ToList());
        Assert.All(first, layer => Assert.True(layer.IsDisposed));
        Assert.Null(ResolvedOf(factory).Active("key-1"));

        // An evicted key works again: activated anew, on a new (empty) database.
        using var back = factory.CreateObjectSpace(As("key-1"), Layer);
        Assert.Empty(back.Query<TiAccount>().ToList());
        Assert.Equal(1, ResolvedOf(factory).Active("key-1")!.Activations);
    }

    [Fact]
    public void ANewKeyIsRefusedWhenEveryActiveTargetHasAnOpenObjectSpace()
    {
        using var factory = Factory(2);
        using var one = factory.CreateObjectSpace(As("one"), Layer);
        using var two = factory.CreateObjectSpace(As("two"), Layer);

        var full = Assert.Throws<SpoModelException>(() => factory.CreateObjectSpace(As("three"), Layer));
        Assert.Equal(SpoModelException.ResolvedLayersExhausted, full.Code);
        Assert.Contains("three", full.Message, StringComparison.Ordinal);

        // Once an ObjectSpace is disposed its target may be evicted, and the new key gets in.
        two.Dispose();
        using var three = factory.CreateObjectSpace(As("three"), Layer);
        Assert.Empty(three.Query<TiAccount>().ToList());
        Assert.Equal(2, ResolvedOf(factory).ActiveTargets);
        Assert.NotNull(ResolvedOf(factory).Active("one"));
    }

    [Fact]
    public void AnEvictedFileTargetClosesItsPooledConnections()
    {
        var directory = Directory.CreateTempSubdirectory("spo-resolved-");
        try
        {
            var path = Path.Combine(directory.FullName, "a.db");
            var resolver = new FileResolver(directory.FullName);
            using (var factory = SpoDataLayers.Create(d => d
                .Default(Definition(), new SqliteProvider(), "Data Source=:memory:")
                .AddResolved(Layer, Definition(), resolver, o => o.MaxResolvedLayers = 1)))
            {
                using (var a = factory.CreateObjectSpace(As("a"), Layer))
                {
                    a.CreateObject<TiAccount>(1).Name = "Ann";
                    a.CommitChanges();
                }
                using (var b = factory.CreateObjectSpace(As("b"), Layer))
                    Assert.Empty(b.Query<TiAccount>().ToList());

                // Target a was evicted: no pooled connection holds its file, so it can be deleted while the factory lives.
                Assert.Null(ResolvedOf(factory).Active("a"));
                File.Delete(path);
                Assert.False(File.Exists(path));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    private sealed class FileResolver(string directory) : ISpoDataLayerResolver
    {
        public SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
        {
            var key = request.TargetKey ?? request.Context.UserId!;
            return SpoDataLayerTarget.FromFactory(key, new SqliteProviderFactory(),
                SpoProviderSettings.FromConnectionString("Data Source=" + Path.Combine(directory, key + ".db")));
        }
    }

    private sealed class MarkerResolver(string connectionString) : ISpoDataLayerResolver
    {
        public SpoDataLayerTarget Resolve(SpoDataLayerRequest request) =>
            SpoDataLayerTarget.FromFactory(request.TargetKey ?? "tenant-7", new SqliteProviderFactory(), SpoProviderSettings.FromConnectionString(connectionString));
    }

    [Fact]
    public void NoPartOfATargetsConnectionStringReachesAMessageOrTheTraceOnlyTheKey()
    {
        const string Marker = "MARKER-7f3c";
        var trace = new RecordingTrace();
        var missing = Path.Combine(Path.GetTempPath(), Marker + "-" + Guid.CreateVersion7().ToString("N"), "no-such-dir", Marker + ".db");
        using var factory = SpoDataLayers.Create(d => d
            .Default(Definition(trace), new SqliteProvider(), "Data Source=:memory:")
            .AddResolved(Layer, Definition(trace), new MarkerResolver("Data Source=" + missing + ";Mode=ReadWrite")));

        using var space = factory.CreateObjectSpace(As("x"), Layer);
        var open = Assert.Throws<SpoModelException>(() => space.Query<TiAccount>().ToList());
        var migrate = Assert.Throws<SpoModelException>(() => factory.Migrate(Layer, "tenant-7"));

        foreach (var error in new[] { open, migrate })
        {
            Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
            Assert.Contains("tenant-7", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("no-such-dir", error.Message, StringComparison.Ordinal);
        }
        Assert.All(trace.Entries, entry => Assert.DoesNotContain(Marker, entry.AllText, StringComparison.Ordinal));
    }
}
