using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Data;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Audit finding 6: a data layer keeps a small pool of ready connections. A connection goes back only when nothing of its last user is left on it.
public sealed class SqliteConnectionPoolTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-pool-{Guid.NewGuid():N}.db");
    private string ConnectionString => $"Data Source={_path}";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    private static SqliteSpoConnection Rent(SqliteProvider provider, string connectionString) => (SqliteSpoConnection)((ISpoProvider)provider).Open(connectionString);

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [Fact]
    public void ACleanConnectionIsReusedAndTheHookRanOnce()
    {
        var hooks = 0;
        var provider = new SqliteProvider(o => o.OnConnectionOpened(_ => hooks++));
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);

        SqliteConnection first;
        using (var a = Rent(provider, ConnectionString))
            first = a.Pooled!.Connection;
        using (var b = Rent(provider, ConnectionString))
            Assert.Same(first, b.Pooled!.Connection);
        Assert.Equal(1, hooks);
    }

    [Fact]
    public void AConnectionWithAnOpenTransactionIsClosedNotReused()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        var pool = provider.LayerPool(ConnectionString)!;
        using (var a = Rent(provider, ConnectionString))
            Scalar(a.Pooled!.Connection, "BEGIN IMMEDIATE");
        Assert.Equal(0, pool.IdleCount);
    }

    [Fact]
    public void AConnectionWithAnOpenReaderIsClosedNotReused()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        var pool = provider.LayerPool(ConnectionString)!;
        SqliteDataReader? reader = null;
        SqliteCommand? command = null;
        using (var a = Rent(provider, ConnectionString))
        {
            command = a.Pooled!.Connection.CreateCommand();
            command.CommandText = "SELECT 1 UNION SELECT 2";
            reader = command.ExecuteReader();
            Assert.True(reader.Read());
        }
        Assert.Equal(0, pool.IdleCount);
        reader.Dispose();
        command.Dispose();
    }

    [Fact]
    public void APoisonedConnectionAndAConnectionWithQueryOnlyOnAreNotReused()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        var pool = provider.LayerPool(ConnectionString)!;
        using (var a = Rent(provider, ConnectionString))
            a.MarkPoisoned();
        Assert.Equal(0, pool.IdleCount);
        using (var b = Rent(provider, ConnectionString))
        {
            Scalar(b.Pooled!.Connection, "PRAGMA query_only = ON");
            b.Pooled.QueryOnlyOn = true;
        }
        Assert.Equal(0, pool.IdleCount);
    }

    [Fact]
    public void SettingsAreAssertedAgainOnEveryRent()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        SqliteConnection physical;
        using (var a = Rent(provider, ConnectionString))
        {
            physical = a.Pooled!.Connection;
            Scalar(physical, "PRAGMA foreign_keys = OFF");
            Scalar(physical, "PRAGMA busy_timeout = 1");
            physical.DefaultTimeout = 99;
        }
        using var b = Rent(provider, ConnectionString);
        Assert.Same(physical, b.Pooled!.Connection);
        Assert.Equal(1L, Scalar(physical, "PRAGMA foreign_keys"));
        Assert.Equal(5000L, Scalar(physical, "PRAGMA busy_timeout"));
        Assert.Equal(30, physical.DefaultTimeout);
    }

    [Fact]
    public void DisposingTheLayerPoolClosesEveryIdleConnectionAndTheFileCanBeDeleted()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        SQLitePCL.sqlite3 handle;
        using (var rented = Rent(provider, ConnectionString))
            handle = rented.Pooled!.Connection.Handle!;
        Assert.Equal(1, provider.LayerPool(ConnectionString)!.IdleCount);
        Assert.False(handle.IsClosed);
        layer.Dispose();
        Assert.Null(provider.LayerPool(ConnectionString));
        Assert.True(handle.IsClosed);
        File.Delete(_path);
    }

    [Fact]
    public void AConnectionReturnedAfterThePoolWasDisposedIsClosed()
    {
        var provider = new SqliteProvider();
        var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        var rented = Rent(provider, ConnectionString);
        var physical = rented.Pooled!.Connection;
        layer.Dispose();
        rented.Dispose();
        Assert.Equal(System.Data.ConnectionState.Closed, physical.State);
    }

    [Fact]
    public void TheApplicationsOwnConnectionNeverEntersThePool()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        var pool = provider.LayerPool(ConnectionString)!;
        using var own = provider.Open(ConnectionString);
        var wrapper = new SqliteSpoConnection(own) { OwnsConnection = false };
        wrapper.Dispose();
        Assert.Equal(System.Data.ConnectionState.Open, own.State);
        Assert.Equal(0, pool.IdleCount);
    }

    [Fact]
    public void ACollationDeclaredAfterTheFirstOpenIsUsableOnAPooledConnection()
    {
        var provider = new SqliteProvider();
        using var layer = ((ISpoLayerDatabase)provider).OpenLayerPool(ConnectionString);
        using (Rent(provider, ConnectionString))
        {
        }
        var late = Frelis.SPO.Core.Text.TextCollation.TryResolve("de-DE", ignoreCase: false, invariantGlobalization: false)!;
        ((Frelis.SPO.Core.Text.ITextCollationProvider)provider).Use(late);
        using var b = Rent(provider, ConnectionString);
        // The statement fails with "no such collation" unless the pooled connection learned the new one.
        Assert.Equal(1L, Scalar(b.Pooled!.Connection, $"SELECT 'a' < 'b' COLLATE {late.SqlName}"));
    }

    private int HooksAfterThreeObjectSpaces(Action<SpoDataLayerOptions, Action<SqliteConnection>> use)
    {
        var hooks = 0;
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, o => use(o, _ => hooks++)));
        for (var i = 0; i < 3; i++)
        {
            using var space = factory.CreateObjectSpace();
            space.Query<IncRegion>().ToList();
        }
        return hooks;
    }

    [Fact]
    public void ALayerPoolsByDefaultAndTurnsPoolingOffWithPoolConnectionsFalse()
    {
        Assert.Equal(1, HooksAfterThreeObjectSpaces((o, hook) => o.UseSqlite(ConnectionString, p => p.OnConnectionOpened(hook))));
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        Assert.True(HooksAfterThreeObjectSpaces((o, hook) => o.UseSqlite(ConnectionString, p =>
        {
            p.PoolConnections = false;
            p.OnConnectionOpened(hook);
        })) >= 3);
    }

    [Fact]
    public void PoolingFalseClosesTheHandleWhenEachLayerObjectSpaceIsDisposed()
    {
        var handles = new List<SQLitePCL.sqlite3>();
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        var connectionString = ConnectionString + ";Pooling=False";
        using var factory = SpoDataLayers.Create(d => d.Default(definition,
            o => o.UseSqlite(connectionString, p => p.OnConnectionOpened(c => handles.Add(c.Handle!)))));

        using (var space = factory.CreateObjectSpace())
            space.Query<IncRegion>().ToList();
        Assert.NotEmpty(handles);
        var first = handles[^1];
        Assert.True(first.IsClosed);

        using (var space = factory.CreateObjectSpace())
            space.Query<IncRegion>().ToList();
        Assert.NotSame(first, handles[^1]);
        Assert.All(handles, handle => Assert.True(handle.IsClosed));
    }

    [Fact]
    public void ThePoolConnectionsSettingOfTheSqliteKeyTurnsPoolingOffAndRefusesANonBoolean()
    {
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        var off = new SpoProviderSettings([new("ConnectionString", ConnectionString), new("PoolConnections", "false")]);
        using (var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseProvider("sqlite", off))))
        {
            using var space = factory.CreateObjectSpace();
            space.Query<IncRegion>().ToList();
            Assert.Null(((SqliteProvider)((SpoObjectSpaceFactory)factory).Layer(null).Provider).LayerPool(((SpoObjectSpaceFactory)factory).Layer(null).ConnectionString!));
        }

        var bad = new SpoProviderSettings([new("ConnectionString", ConnectionString), new("PoolConnections", "maybe")]);
        var error = Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(d => d.Default(definition, o => o.UseProvider("sqlite", bad))));
        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
    }
}
