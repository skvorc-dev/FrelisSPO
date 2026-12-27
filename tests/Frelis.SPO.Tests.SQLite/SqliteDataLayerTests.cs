using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// Data layers on SQLite's in-memory databases, the open error that never shows the connection string (card P1.F9.1b), and choosing
/// SQLite by key or with <c>UseSqlite</c> (card P1.F9.2).
/// </summary>
public sealed class SqliteDataLayerTests
{
    private static SpoModelDefinition Definition(RecordingTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<IncludeModule>();
        return (trace is null ? builder : builder.UseTrace(trace)).Define();
    }

    private static SpoDataLayer DefaultLayer(Abstractions.ObjectSpace.ISpoObjectSpaceFactory factory) => ((SpoObjectSpaceFactory)factory).Layer(null);

    private static int Tables(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table'";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void AnInMemoryLayerIsOneDatabaseForAllItsObjectSpacesUntilTheFactoryIsDisposed()
    {
        string connectionString;
        using (var factory = SpoDataLayers.Create(d => d.Default(Definition(), new SqliteProvider(), "Data Source=:memory:")))
        {
            connectionString = DefaultLayer(factory).ConnectionString!;
            Assert.Contains("Mode=Memory", connectionString, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Cache=Shared", connectionString, StringComparison.OrdinalIgnoreCase);

            using (var writer = factory.CreateObjectSpace())
            {
                writer.CreateObject<IncRegion>().Name = "north";
                writer.CommitChanges();
            }
            using var reader = factory.CreateObjectSpace();
            Assert.Equal(["north"], reader.Query<IncRegion>().Select(r => r.Name).ToList());
            Assert.NotEqual(0, Tables(connectionString));
        }

        // The factory owned the database: with its anchor closed, the same name opens a new, empty database.
        Assert.Equal(0, Tables(connectionString));
    }

    // The first open of a layer checks the schema under the write lock. A lock another connection holds past the busy timeout is a lock
    // timeout (SPO1113, retry), not "the database cannot be opened" (SPO1132); the next open works once the lock is gone.
    [Fact]
    public async Task AWriteLockHeldDuringTheFirstOpenIsALockTimeoutAndNotAnOpenFailure()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-lock-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False;Default Timeout=1";
        try
        {
            var provider = new SqliteProvider(o => o.BusyTimeout = TimeSpan.FromMilliseconds(300));
            using (var seed = SpoDataLayers.Create(d => d.Default(Definition(), provider, connectionString)))
            {
                using var space = seed.CreateObjectSpace();
                Assert.Empty(space.Query<IncRegion>().ToList());
            }

            using var factory = SpoDataLayers.Create(d => d.Default(Definition(), new SqliteProvider(o => o.BusyTimeout = TimeSpan.FromMilliseconds(300)), connectionString));
            using (var holder = new SqliteConnection(connectionString))
            {
                holder.Open();
                using (var begin = holder.CreateCommand())
                {
                    begin.CommandText = "BEGIN IMMEDIATE";
                    begin.ExecuteNonQuery();
                }

                await using var blocked = factory.CreateObjectSpace();
                var error = await Assert.ThrowsAsync<Abstractions.Exceptions.SpoLockTimeoutException>(
                    async () => await blocked.Query<IncRegion>().ToListAsync());
                Assert.IsType<SqliteException>(error.InnerException);
            }

            await using var free = factory.CreateObjectSpace();
            Assert.Empty(await free.Query<IncRegion>().ToListAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                File.Delete(file);
        }
    }

    private sealed class OnlyRegion(string name) : Abstractions.ObjectSpace.ISpoQueryFilter
    {
        public Abstractions.Query.SpoFilter? FilterFor(Abstractions.Metadata.EntityMetadata type, Abstractions.ObjectSpace.SpoOperation operation,
            Abstractions.ObjectSpace.ISpoExecutionContext context) =>
            type.ClrName == IncRegion.SpoMetadata.ClrName ? Core.Query.SpoFilterExtensions.FromLambda<IncRegion>(x => x.Name == name) : null;
    }

    // Card P1.F10.7: the public way in. A layer's query filter restricts its ObjectSpaces; another layer of the same definition has its own.
    [Fact]
    public void AQueryFilterOfADataLayerRestrictsItsObjectSpacesOnly()
    {
        using var factory = SpoDataLayers.Create(d => d
            .Default(Definition(), new SqliteProvider(), "Data Source=:memory:", o => o.UseQueryFilter(new OnlyRegion("north")).UseQueryFilter(new OnlyRegion("north"))));
        using (var writer = factory.CreateObjectSpace())
        {
            writer.CreateObject<IncRegion>().Name = "north";
            writer.CreateObject<IncRegion>().Name = "south";
            writer.CommitChanges();
        }
        using var reader = factory.CreateObjectSpace();
        Assert.Equal(["north"], reader.Query<IncRegion>().Select(r => r.Name).ToList());
        Assert.Equal(2, DefaultLayer(factory).Model.QueryFilters.Count);
        Assert.Empty(Definition().Bind(new SqliteProvider()).QueryFilters);
    }

    [Fact]
    public void TwoFactoriesOnMemoryDoNotSeeEachOthersData()
    {
        using var first = SpoDataLayers.Create(d => d.Default(Definition(), new SqliteProvider(), "Data Source=:memory:"));
        using var second = SpoDataLayers.Create(d => d.Default(Definition(), new SqliteProvider(), "Data Source=:memory:"));

        using (var space = first.CreateObjectSpace())
        {
            space.CreateObject<IncRegion>().Name = "only in the first";
            space.CommitChanges();
        }

        using var other = second.CreateObjectSpace();
        Assert.Empty(other.Query<IncRegion>().ToList());
        Assert.NotEqual(DefaultLayer(first).ConnectionString, DefaultLayer(second).ConnectionString);
    }

    [Fact]
    public void ANamedSharedMemoryDatabaseIsUsedAsWritten()
    {
        var name = "Data Source=spo-test-" + Guid.CreateVersion7().ToString("N") + ";Mode=Memory;Cache=Shared";
        using var factory = SpoDataLayers.Create(d => d.Default(Definition(), new SqliteProvider(), name));

        Assert.Equal(name, DefaultLayer(factory).ConnectionString);
        factory.Activate();
        Assert.NotEqual(0, Tables(name));
    }

    [Fact]
    public void AMalformedConnectionStringIsATypedErrorThatNeverShowsIt()
    {
        const string marker = "MARKER7F3A";
        var trace = new RecordingTrace();

        var error = Assert.Throws<SpoModelException>(() =>
            SpoDataLayers.Create(d => d.Default(Definition(trace), new SqliteProvider(), $"Data Source=:memory:;{marker}=x")));

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.NotNull(error.InnerException);
        Assert.DoesNotContain(marker, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ConnectionString", error.Message, StringComparison.Ordinal);
        Assert.Empty(trace.Entries);
    }

    [Fact]
    public void AFileThatCannotBeOpenedIsATypedErrorThatNeverShowsThePath()
    {
        const string marker = "MARKER9C2E";
        var trace = new RecordingTrace();
        var path = Path.Combine(Path.GetTempPath(), "spo-missing-" + Guid.CreateVersion7().ToString("N"), marker, "x.db");
        using var factory = SpoDataLayers.Create(d => d.Default(Definition(trace), new SqliteProvider(), $"Data Source={path};Mode=ReadWrite"));

        var error = Assert.Throws<SpoModelException>(() => factory.Activate());

        Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
        Assert.IsType<SqliteException>(error.InnerException);
        Assert.DoesNotContain(marker, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(trace.Entries, e => e.ToString().Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UseSqliteRunsTheConnectionHookOnTheLayersConnections()
    {
        var hooked = 0;
        using var factory = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseSqlite("Data Source=:memory:", p => p.OnConnectionOpened(_ => hooked++))));

        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<IncRegion>().Name = "hooked";
            space.CommitChanges();
        }

        Assert.True(DefaultLayer(factory).OwnsProvider);
        Assert.NotEqual(0, hooked);
    }

    [Fact]
    public void TheSqliteKeyIsRegisteredByTheGeneratedInitializer()
    {
        Assert.Contains(SqliteProviderFactory.ProviderKey, SpoProviderRegistry.Keys);

        using var factory = SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("SQLite", SpoProviderSettings.FromConnectionString("Data Source=:memory:"))));
        using (var writer = factory.CreateObjectSpace())
        {
            writer.CreateObject<IncRegion>().Name = "by key";
            writer.CommitChanges();
        }

        using var reader = factory.CreateObjectSpace();
        Assert.Equal(["by key"], reader.Query<IncRegion>().Select(r => r.Name).ToList());
        Assert.IsType<SqliteProvider>(DefaultLayer(factory).Provider);
    }

    [Fact]
    public void TheSqliteKeyRefusesASettingItDoesNotKnow()
    {
        var settings = new SpoProviderSettings([new("ConnectionString", "Data Source=:memory:"), new("Cache", "MARKER3B9A")]);

        var error = Assert.Throws<SpoModelException>(() => SpoDataLayers.Create(d => d.Default(Definition(), o => o.UseProvider("sqlite", settings))));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains("'Cache'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALayerChoosesOneProvider()
    {
        var error = Assert.Throws<ArgumentException>(() => SpoDataLayers.Create(d => d
            .Default(Definition(), o => o.UseSqlite("Data Source=:memory:"))
            .Add("archive", Definition(), o => o.UseSqlite("Data Source=:memory:").UseProvider(new SqliteProvider(), "Data Source=:memory:"))));

        Assert.Contains("'archive'", error.Message, StringComparison.Ordinal);
    }
}
