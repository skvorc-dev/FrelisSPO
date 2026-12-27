using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// OpenObjectSpace(connectionString) keeps its connections (card P1.F6.16, D-196): the model pools them per connection string, so a second
/// open reuses the physical connection with its text functions, collations and prepared commands. Real temp files, no mocks.
/// </summary>
public sealed class ModelConnectionPoolTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("spo-mpool-").FullName;
    private readonly List<SpoModel> _models = [];

    private string File1 => Path.Combine(_dir, "a.db");

    private string Cs(string file) => $"Data Source={file}";

    public void Dispose()
    {
        foreach (var model in _models)
            model.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private SpoModel Model(SqliteProvider provider)
    {
        var model = new SpoModelBuilder().AddModule<TransactionModule>().Build(provider);
        _models.Add(model);
        return model;
    }

    internal static Guid Seed(SpoModel model, string connectionString)
    {
        using var space = model.OpenObjectSpace(connectionString);
        var person = space.CreateObject<Person>();
        person.Name = "ann";
        person.Joined = DateTimeOffset.UnixEpoch;
        space.CommitChanges();
        return person.Id;
    }

    [Fact]
    public void TheConformanceDatabaseDoesNotLeaveAConnectionInTheModelPool()
    {
        using var model = new SpoModelBuilder().AddModule<TransactionModule>().Build(new SqliteProvider());
        using var database = new SqliteDatabase();
        Seed(model, database.ConnectionString);

        Assert.Equal(0, model.ConnectionPoolCount);
    }

    [Fact]
    public void ASecondOpenReusesThePhysicalConnectionAndItsPreparedCommands()
    {
        var hooks = 0;
        var provider = new SqliteProvider(o => o.OnConnectionOpened(_ => hooks++));
        var model = Model(provider);
        var key = Seed(model, Cs(File1));
        Assert.Equal(1, model.ConnectionPoolCount);
        var pool = provider.LayerPool(Cs(File1))!;
        Assert.Equal(1, pool.IdleCount);

        using (var first = model.OpenObjectSpace(Cs(File1)))
            Assert.NotNull(first.GetObjectByKey<Person>(key));
        var hooksAfterFirst = hooks;
        using (var second = model.OpenObjectSpace(Cs(File1)))
            Assert.NotNull(second.GetObjectByKey<Person>(key));

        Assert.Equal(hooksAfterFirst, hooks); // nothing registered again, and the hook ran once for the one physical connection
        Assert.Equal(1, hooks);
        var pooled = pool.Rent();
        try
        {
            Assert.True(pooled.CachedCount > 0, "the statement of the get stays prepared in the connection");
        }
        finally
        {
            pooled.Return(poisoned: false);
        }
    }

    [Fact]
    public void ConnectionHookRunsOncePerPhysicalConnectionNotOncePerObjectSpace()
    {
        var hooks = 0;
        var model = Model(new SqliteProvider(o => o.OnConnectionOpened(_ => hooks++)));
        Seed(model, Cs(File1));
        for (var i = 0; i < 5; i++)
        {
            using var space = model.OpenObjectSpace(Cs(File1));
            _ = space.Query<Person>().Count();
        }

        Assert.Equal(1, hooks);
    }

    [Fact]
    public void PoolingFalseOpensAndClosesTheConnectionEachTime()
    {
        var hooks = 0;
        var provider = new SqliteProvider(o => o.OnConnectionOpened(_ => hooks++));
        var model = Model(provider);
        var cs = Cs(File1) + ";Pooling=False";
        Seed(model, cs);
        for (var i = 0; i < 3; i++)
        {
            using var space = model.OpenObjectSpace(cs);
            _ = space.Query<Person>().Count();
        }

        Assert.Equal(4, hooks);
        Assert.Equal(0, model.ConnectionPoolCount);
        Assert.Null(provider.LayerPool(cs));
    }

    [Fact]
    public void ThePoolOptionOfTheProviderTurnsModelPoolingOff()
    {
        var hooks = 0;
        var provider = new SqliteProvider(o =>
        {
            o.PoolConnections = false;
            o.OnConnectionOpened(_ => hooks++);
        });
        var model = Model(provider);
        Seed(model, Cs(File1));
        using (var space = model.OpenObjectSpace(Cs(File1)))
            _ = space.Query<Person>().Count();

        Assert.Equal(2, hooks);
        Assert.Null(provider.LayerPool(Cs(File1)));
    }

    [Fact]
    public void AnInMemoryDatabaseIsNotPooledAndEveryOpenIsANewDatabase()
    {
        var model = Model(new SqliteProvider());
        Seed(model, "Data Source=:memory:");
        using var space = model.OpenObjectSpace("Data Source=:memory:");
        Assert.Equal(0, space.Query<Person>().Count());
        Assert.Equal(0, model.ConnectionPoolCount);
    }

    [Fact]
    public void ClearingThePoolsOrDisposingTheModelReleasesTheFile()
    {
        var provider = new SqliteProvider();
        var model = Model(provider);
        Seed(model, Cs(File1));
        if (OperatingSystem.IsLinux())
        {
            var inode = FileLocks.Inode(File1);
            Assert.NotEmpty(FileLocks.Held(inode)); // the idle pooled connection still holds its lock
            model.ClearConnectionPools();
            Assert.Empty(FileLocks.Held(inode));
            Assert.Equal(0, model.ConnectionPoolCount);
            Assert.Null(provider.LayerPool(Cs(File1)));

            using (var space = model.OpenObjectSpace(Cs(File1))) // the model stays usable: a new pool
                Assert.Equal(1, space.Query<Person>().Count());
            Assert.NotEmpty(FileLocks.Held(inode));
            model.Dispose();
            Assert.Empty(FileLocks.Held(inode));
        }
        else
        {
            model.Dispose();
        }

        File.Delete(File1); // on Windows this fails while a connection holds the file
        foreach (var suffix in new[] { "-wal", "-shm" })
            File.Delete(File1 + suffix);
        var again = Model(provider);
        Seed(again, Cs(File1));
        using var reopened = again.OpenObjectSpace(Cs(File1));
        Assert.Equal(1, reopened.Query<Person>().Count());
    }

    [Fact]
    public void ARecreatedFileIsNotServedFromTheOldContent()
    {
        var provider = new SqliteProvider();
        var original = Model(provider);
        Seed(original, Cs(File1));

        // Windows holds the file open for the idle connections. Unix also lets us exercise the pool's handling of an unlink.
        if (OperatingSystem.IsWindows())
            original.ClearConnectionPools();

        File.Delete(File1);
        foreach (var suffix in new[] { "-wal", "-shm" })
            File.Delete(File1 + suffix);

        var other = Model(provider); // a model that did not see the first file: its schema check runs
        using var space = other.OpenObjectSpace(Cs(File1));
        Assert.Equal(0, space.Query<Person>().Count());
    }

    [Fact]
    public void ThePoolsOfAModelAreBoundedAndTheOldestIsClosed()
    {
        var provider = new SqliteProvider();
        var model = Model(provider);
        for (var i = 0; i < SpoModel.MaxConnectionPools + 4; i++)
            Seed(model, Cs(Path.Combine(_dir, $"t{i}.db")));

        Assert.Equal(SpoModel.MaxConnectionPools, model.ConnectionPoolCount);
        Assert.Null(provider.LayerPool(Cs(Path.Combine(_dir, "t0.db"))));
        Assert.NotNull(provider.LayerPool(Cs(Path.Combine(_dir, $"t{SpoModel.MaxConnectionPools + 3}.db"))));
    }
}

/// <summary>The allocation budget of the pooled open, run beside no other class: a process-wide listener of another test would add to what it measures.</summary>
[Collection(ProcessListenerCollection.Name)]
public sealed class ModelConnectionPoolAllocationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("spo-mpool-").FullName;
    private readonly string file;

    public ModelConnectionPoolAllocationTests() => file = Path.Combine(_dir, "a.db");

    private static string Cs(string path) => $"Data Source={path}";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    // Before the card, an open by connection string registered the functions and collations again, prepared the statement again and
    // read the file header: about 10000 bytes for the open and the get on 64-bit .NET 10; with the pool about 5800 (8300 with the statement cache in verify mode, which is what the merge gate
    // measured before the model turned it off: 7432). 7000 lies between the pooled path and the fresh one.
    [Fact]
    public void AnOpenAndAGetOnAPooledConnectionAllocateLessThanAFreshOne()
    {
        // The conformance fixtures turn verify mode on for the whole process, which renders each cached statement a second time on a hit and
        // adds to what is measured here (the merge gate runs every class in one process): so it is turned on first and off for this model,
        // as the sweep allocation tests do. Production never runs it.
        SpoStatementCache.VerifyHits = true;
        using var model = new SpoModelBuilder().AddModule<TransactionModule>().Build(new SqliteProvider());
        model.StatementCache!.Verify = false; // Safe: the SQLite model has a statement cache
        var key = ModelConnectionPoolTests.Seed(model, Cs(file));
        void OpenAndGet()
        {
            using var space = model.OpenObjectSpace(Cs(file));
            _ = space.GetObjectByKey<Person>(key);
        }

        for (var i = 0; i < 100; i++)
            OpenAndGet();
        var best = long.MaxValue;
        for (var round = 0; round < 5; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
                OpenAndGet();
            best = Math.Min(best, (GC.GetAllocatedBytesForCurrentThread() - before) / 200);
        }

        Assert.True(best < 7000, $"an open and a get allocated {best} bytes");
    }
}
