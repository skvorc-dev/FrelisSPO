using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Wraps a provider to count its opens and to fail the next opens, as a database that is down would. The connections are the provider's
/// own, so their abilities are unchanged; <see cref="Wrap"/> keeps the provider's timestamp precision, as <see cref="CommitFaultProvider"/> does.
/// </summary>
public class OpenProbeProvider(ISpoProvider inner) : ISpoProvider
{
    private int opens;
    private int failures;

    public static OpenProbeProvider Wrap(ISpoProvider inner) =>
        inner is Frelis.SPO.Core.Model.IMicrosecondTimestamps ? new Microsecond(inner) : new OpenProbeProvider(inner);

    private sealed class Microsecond(ISpoProvider inner) : OpenProbeProvider(inner), Frelis.SPO.Core.Model.IMicrosecondTimestamps;

    /// <summary>How many connections were opened (or tried).</summary>
    public int Opens => Volatile.Read(ref opens);

    /// <summary>The next <paramref name="count"/> opens throw the exception a driver throws when the database cannot be reached.</summary>
    public void FailNext(int count) => Volatile.Write(ref failures, count);

    public string Name => inner.Name;

    public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

    public int MaxIdentifierLength => inner.MaxIdentifierLength;

    public int MaxParameters => inner.MaxParameters;

    public bool HasConnectionSource => inner.HasConnectionSource;

    public ISpoConnection Open()
    {
        Probe();
        return inner.Open();
    }

    public ISpoConnection Open(string connectionString)
    {
        Probe();
        return inner.Open(connectionString);
    }

    public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken)
    {
        Probe();
        return inner.OpenAsync(cancellationToken);
    }

    public ValueTask<ISpoConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        Probe();
        return inner.OpenAsync(connectionString, cancellationToken);
    }

    private void Probe()
    {
        Interlocked.Increment(ref opens);
        if (Interlocked.Decrement(ref failures) >= 0)
            throw new System.Net.Sockets.SocketException(10061); // connection refused
        Interlocked.Exchange(ref failures, 0);
    }
}

/// <summary>The ObjectSpace factory and its data layers on a real database (card P1.F9.1b, D-85, D-113, D-122, D-68).</summary>
public abstract class DataLayerTests : ConformanceTests
{
    private const string History = "spo_migrations";
    private readonly ProviderFixture fixture;

    protected DataLayerTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    // The provider and connection string of a database, as a layer takes them: a provider with its own source gets no string.
    private static (ISpoProvider Provider, string? ConnectionString) Source(ProviderDatabase db, Func<ISpoProvider, ISpoProvider>? wrap = null)
    {
        var provider = db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : db.ConnectionString;
        return (wrap?.Invoke(provider) ?? provider, connectionString);
    }

    private static SpoDataLayer LayerOf(ISpoObjectSpaceFactory factory, string? name = null) => ((SpoObjectSpaceFactory)factory).Layer(name);

    [ConformanceFact]
    public void CreatingAnObjectSpaceRunsNoStatementAndItsFirstCallActivatesTheLayer()
    {
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().UseTrace(trace).Define();
        OpenProbeProvider? probe = null;
        var (provider, connectionString) = Source(Db, p => probe = OpenProbeProvider.Wrap(p));
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));

        using var space = factory.CreateObjectSpace();

        Assert.Equal(0, probe!.Opens);
        Assert.Empty(trace.Entries);
        Assert.False(LayerOf(factory).IsActivated);

        Assert.Empty(space.Query<IncRegion>().ToList());
        Assert.Equal(1, probe.Opens);
        Assert.Equal(1, LayerOf(factory).Activations);
        Assert.Contains(Db.TableNames(), t => string.Equals(t, "IncRegion", StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public async Task TwoConcurrentFirstCallsActivateTheLayerOnce()
    {
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        var (provider, connectionString) = Source(Db);
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        await using var one = factory.CreateObjectSpace();
        await using var two = factory.CreateObjectSpace();

        using var start = new ManualResetEventSlim();
        var first = Task.Run(async () => { start.Wait(); return await one.Query<IncRegion>().ToListAsync(); });
        var second = Task.Run(async () => { start.Wait(); return await two.Query<IncRegion>().ToListAsync(); });
        start.Set();
        await Task.WhenAll(first, second);

        Assert.Equal(1, LayerOf(factory).Activations);
    }

    [ConformanceFact]
    public async Task AFailedActivationIsNotRememberedAndTheNextCallActivates()
    {
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        OpenProbeProvider? probe = null;
        var (provider, connectionString) = Source(Db, p => probe = OpenProbeProvider.Wrap(p));
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        probe!.FailNext(2);

        // The database is down: the typed error names the layer, the driver's exception is inside, and nothing is remembered.
        var sync = Assert.Throws<SpoModelException>(() => factory.Activate());
        Assert.Equal(SpoModelException.DataLayerOpenFailed, sync.Code);
        Assert.IsType<System.Net.Sockets.SocketException>(sync.InnerException);
        await using var space = factory.CreateObjectSpace();
        var async = await Assert.ThrowsAsync<SpoModelException>(() => space.Query<IncRegion>().ToListAsync());
        Assert.Equal(SpoModelException.DataLayerOpenFailed, async.Code);
        Assert.False(LayerOf(factory).IsActivated);

        // It is back: the same ObjectSpace and the same factory work, without a restart.
        space.CreateObject<IncRegion>().Name = "north";
        await space.CommitChangesAsync();
        Assert.Equal(1, LayerOf(factory).Activations);
        await factory.ActivateAsync();
        Assert.Equal(1, LayerOf(factory).Activations);
    }

    [ConformanceFact]
    public void ANamedLayerOnASubsetHasItsOwnSchemaAndObjectsDoNotCrossLayers()
    {
        using var archiveDb = fixture.CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().AddModule<VisitModule>().Define();
        var (provider, connectionString) = Source(Db);
        var (archiveProvider, archiveConnectionString) = Source(archiveDb);
        using var factory = SpoDataLayers.Create(d => d
            .Default(definition, provider, connectionString)
            .Add("archive", definition.Subset<IncludeModule>(), archiveProvider, archiveConnectionString));
        factory.Activate();

        Assert.Equal(["archive"], factory.DataLayers);
        Assert.Contains(Db.TableNames(), t => string.Equals(t, "Visit", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(archiveDb.TableNames(), t => string.Equals(t, "IncCustomer", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(archiveDb.TableNames(), t => string.Equals(t, "Visit", StringComparison.OrdinalIgnoreCase));

        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<IncCustomer>().Name = "Ann";
            seed.CommitChanges();
        }
        using (var seed = factory.CreateObjectSpace("ARCHIVE"))
        {
            var bob = seed.CreateObject<IncCustomer>();
            bob.Name = "Bob";
            var order = seed.CreateObject<IncOrder>();
            order.Customer = bob;
            order.Number = 7;
            seed.CommitChanges();
        }

        using var space = factory.CreateObjectSpace();
        using var archive = factory.CreateObjectSpace("archive");
        Assert.Equal(["Ann"], space.Query<IncCustomer>().Select(c => c.Name).ToList());
        Assert.Equal(["Bob"], archive.Query<IncCustomer>().Select(c => c.Name).ToList());
        var ann = space.Query<IncCustomer>().Include(c => c.Orders).Single();
        var archived = archive.Query<IncOrder>().Single();

        var error = Assert.Throws<SpoObjectStateException>(() => ann.Orders.Add(archived));
        Assert.Equal("SPO1074", error.Code);

        var unknown = Assert.Throws<SpoModelException>(() => factory.CreateObjectSpace("reports"));
        Assert.Equal(SpoModelException.UnknownDataLayer, unknown.Code);
        Assert.Contains("reports", unknown.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task TheLayersExplicitLoadingAppliesAndAnObjectSpaceMayOverrideIt()
    {
        var definition = new SpoModelBuilder().AddModule<IncludeModule>().Define();
        var (provider, connectionString) = Source(Db);
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.ExplicitLoading = true));
        await using (var seed = factory.CreateObjectSpace())
        {
            var region = seed.CreateObject<IncRegion>();
            region.Name = "north";
            var ann = seed.CreateObject<IncCustomer>();
            ann.Name = "Ann";
            ann.Region = region;
            await seed.CommitChangesAsync();
        }

        await using (var strict = factory.CreateObjectSpace())
        {
            var ann = await strict.Query<IncCustomer>().SingleAsync();
            Assert.Throws<SpoNavigationNotLoadedException>(() => ann.Region);
        }
        await using var lazy = factory.CreateObjectSpace(new SpoObjectSpaceOptions { ExplicitLoading = false });
        Assert.Equal("north", (await lazy.Query<IncCustomer>().SingleAsync()).Region!.Name);
    }

    // Visit alone is the first release; the second adds Dispatch with a migration of the application's stream.
    private static Action<SpoMigrationBuilder> CreateDispatch(SpoModel model) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == "Dispatch");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) }), table.PrimaryKey);
    };

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    private IReadOnlyList<IReadOnlyList<object?>> HistoryRows(ProviderDatabase db) =>
        db.Rows($"SELECT \"stream\", \"version\", \"kind\" FROM \"{History}\" ORDER BY \"stream\", \"version\"");

    [ConformanceFact]
    public async Task MigrateAppliesTheDefaultLayersPendingMigrationsAndAnInstanceThatStartsBeforeFailsItsCheck()
    {
        // Release 1, installed by the explicit call: nothing migrates on its own.
        var release1 = new SpoModelBuilder().AddModule<VisitModule>().Define();
        var (provider, connectionString) = Source(Db);
        await using (var installer = SpoDataLayers.Create(d => d.Default(release1, provider, connectionString, o => o.SchemaMode = SpoSchemaMode.RequireCurrent)))
            await installer.MigrateAsync();

        var plain = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>().Build(Db.CreateProvider());
        var release2 = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "AddDispatch", new Ops(CreateDispatch(plain)))]).Define();
        var (provider2, connectionString2) = Source(Db);
        await using var instance = SpoDataLayers.Create(d => d.Default(release2, provider2, connectionString2, o => o.SchemaMode = SpoSchemaMode.RequireCurrent));

        // An instance of release 2 that starts before the migration fails its check, and changes nothing.
        var pending = await Assert.ThrowsAsync<SpoMigrationStateException>(() => instance.ActivateAsync());
        Assert.Equal(SpoMigrationStateKind.Pending, pending.Kind);
        Assert.DoesNotContain(Db.TableNames(), t => string.Equals(t, "Dispatch", StringComparison.OrdinalIgnoreCase));

        instance.Migrate();

        Assert.Contains(HistoryRows(Db), r => Equals(r[0], "app") && Convert.ToInt64(r[1], System.Globalization.CultureInfo.InvariantCulture) == 1 && Equals(r[2], "migration"));
        await instance.ActivateAsync();
        await using var space = instance.CreateObjectSpace();
        space.CreateObject<Dispatch>().Due = new DateTime(2026, 11, 16, 9, 0, 0, DateTimeKind.Utc);
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public void ANamedLayerMigratesOnlyItsModulesStreams()
    {
        using var archiveDb = fixture.CreateDatabase();
        var plain = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>().Build(Db.CreateProvider());
        var definition = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "AddDispatch", new Ops(CreateDispatch(plain)))]).Define();
        var (provider, connectionString) = Source(Db);
        var (archiveProvider, archiveConnectionString) = Source(archiveDb);
        using var factory = SpoDataLayers.Create(d => d
            .Default(definition, provider, connectionString, o => o.SchemaMode = SpoSchemaMode.RequireCurrent)
            .Add("archive", definition.Subset<VisitModule>(), archiveProvider, archiveConnectionString, o => o.SchemaMode = SpoSchemaMode.RequireCurrent));

        factory.Migrate("archive");

        var stream = typeof(VisitModule).FullName;
        Assert.All(HistoryRows(archiveDb), r => Assert.Equal(stream, r[0]));
        Assert.NotEmpty(HistoryRows(archiveDb));
        Assert.DoesNotContain(archiveDb.TableNames(), t => string.Equals(t, "Dispatch", StringComparison.OrdinalIgnoreCase));
        using (var archive = factory.CreateObjectSpace("archive"))
            Assert.Empty(archive.Query<Visit>().ToList()); // the archive is current
        // The default layer is not installed yet: its check fails until it is migrated, and Migrate of the archive did not touch it.
        Assert.Equal(SpoMigrationStateKind.Pending, Assert.Throws<SpoMigrationStateException>(() => factory.Activate()).Kind);
    }

    [ConformanceFact]
    public async Task GetMigrationStatusReadsWhatIsPendingWithoutActivatingOrWritingAnything()
    {
        var plain = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>().Build(Db.CreateProvider());
        var release2 = new SpoModelBuilder().AddModule<VisitModule>().AddModule<DispatchModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "AddDispatch", new Ops(CreateDispatch(plain)))]).Define();
        var (provider, connectionString) = Source(Db);
        await using var factory = SpoDataLayers.Create(d => d.Default(release2, provider, connectionString, o => o.SchemaMode = SpoSchemaMode.RequireCurrent));

        // An empty database: nothing is created by reading it.
        Assert.Equal(SpoMigrationState.Empty, (await factory.GetMigrationStatusAsync()).State);
        Assert.Equal(SpoMigrationState.Empty, factory.GetMigrationStatus().State);
        Assert.DoesNotContain(Db.TableNames(), t => string.Equals(t, History, StringComparison.OrdinalIgnoreCase));

        // Release 1 installed: release 2 sees its one migration pending, and reading it activates nothing.
        var release1 = new SpoModelBuilder().AddModule<VisitModule>().Define();
        var (provider1, connectionString1) = Source(Db);
        await using (var installer = SpoDataLayers.Create(d => d.Default(release1, provider1, connectionString1)))
            await installer.MigrateAsync();
        var rows = HistoryRows(Db).Count;

        var pending = await factory.GetMigrationStatusAsync();
        Assert.Equal(SpoMigrationState.Pending, pending.State);
        Assert.Equal(1, Assert.Single(pending.Streams, s => s.Stream == "app").PendingCount);
        var sync = factory.GetMigrationStatus();
        Assert.Equal(pending.State, sync.State);
        Assert.Equal(pending.Streams, sync.Streams); // the stream records compare by value
        Assert.False(LayerOf(factory).IsActivated);
        Assert.Equal(rows, HistoryRows(Db).Count);
        Assert.DoesNotContain(Db.TableNames(), t => string.Equals(t, "Dispatch", StringComparison.OrdinalIgnoreCase));

        await factory.MigrateAsync();

        var current = await factory.GetMigrationStatusAsync();
        Assert.Equal(SpoMigrationState.Current, current.State);
        Assert.All(current.Streams, s => Assert.Equal(0, s.PendingCount));
    }

    [ConformanceFact]
    public async Task GetMigrationStatusOfAnUnknownLayerIsTheUnknownLayerError()
    {
        var (provider, connectionString) = Source(Db);
        await using var factory = SpoDataLayers.Create(d => d.Default(new SpoModelBuilder().AddModule<VisitModule>().Define(), provider, connectionString));

        Assert.Equal(SpoModelException.UnknownDataLayer, Assert.Throws<SpoModelException>(() => factory.GetMigrationStatus("nosuch")).Code);
        Assert.Equal(SpoModelException.UnknownDataLayer, (await Assert.ThrowsAsync<SpoModelException>(() => factory.GetMigrationStatusAsync("nosuch"))).Code);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.GetMigrationStatusAsync(cancellationToken: cancelled.Token));
    }
}
