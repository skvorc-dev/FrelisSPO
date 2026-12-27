using Frelis.SPO.Core.Audit;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A resolver over a fixed map of tenants to targets, as an application's cached tenant catalog; it counts its calls.</summary>
public sealed class MapResolver : ISpoDataLayerResolver
{
    private readonly Dictionary<Guid, string> keys = [];
    private readonly Dictionary<string, Func<string, SpoDataLayerTarget>> targets = new(StringComparer.Ordinal);
    private int calls;

    public int Calls => Volatile.Read(ref calls);

    public MapResolver Map(Guid tenant, string key, Func<string, SpoDataLayerTarget> target)
    {
        keys[tenant] = key;
        targets[key] = target;
        return this;
    }

    public SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
    {
        Interlocked.Increment(ref calls);
        var key = request.TargetKey ?? keys[request.Context.TenantId ?? throw new InvalidOperationException("No tenant.")];
        return targets[key](key);
    }
}

/// <summary>
/// Data layers resolved at run time: a database per tenant (card P1.F10.13, D-129, D-113, D-122, D-68). Each test gets two databases of
/// the provider, one per tenant, behind one resolved layer.
/// </summary>
public abstract class ResolvedDataLayerTests : ConformanceTests
{
    private const string Layer = "tenants";
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000013a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000013b2");
    private readonly ProviderFixture fixture;

    protected ResolvedDataLayerTests(ProviderFixture fixture) : base(fixture) => this.fixture = fixture;

    // A target over a database of the fixture: its own provider (released with the target, or the application's for a data source), and
    // a connection string only for a provider without its own source.
    private static Func<string, SpoDataLayerTarget> TargetOf(ProviderDatabase db, Func<ISpoProvider, ISpoProvider>? wrap = null)
    {
        ISpoProvider? provider = null;
        return key =>
        {
            provider ??= wrap is null ? db.CreateProvider() : wrap(db.CreateProvider());
            return SpoDataLayerTarget.FromProvider(key, provider, provider.HasConnectionSource ? null : db.ConnectionString);
        };
    }

    private static ISpoExecutionContext Tenant(Guid tenant) => SpoExecutionContext.Create(b => b.TenantId = tenant);

    private static SpoObjectSpaceOptions As(Guid tenant) => new() { Context = Tenant(tenant) };

    private static SpoResolvedDataLayer ResolvedOf(ISpoObjectSpaceFactory factory, string? name = Layer) => ((SpoObjectSpaceFactory)factory).Resolved(name);

    private static SpoModelDefinition Definition(bool tenantMode = false)
    {
        var builder = new SpoModelBuilder().AddModule<TenantIsolationModule>();
        return (tenantMode ? builder.UseTenantMode() : builder).Define();
    }

    private static IReadOnlyList<string?> Names(ProviderDatabase db) =>
        [.. db.Rows("SELECT \"Name\" FROM \"TiAccount\" ORDER BY \"Name\"").Select(static r => (string?)r[0])];

    [ConformanceFact]
    public async Task TwoTenantsReadAndWriteOnlyTheirOwnDatabaseAndEachDatabaseIsCheckedOnce()
    {
        using var dbB = fixture.CreateDatabase();
        var resolver = new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB));
        var definition = Definition();
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, Db.CreateProvider(), Db.CreateProvider().HasConnectionSource ? null : Db.ConnectionString)
            .AddResolved(Layer, definition, resolver));

        // Activate leaves the resolved layer out: its databases are not known at startup.
        await factory.ActivateAsync();
        Assert.Equal(0, ResolvedOf(factory).ActiveTargets);
        Assert.Equal(["tenants"], factory.DataLayers);

        foreach (var (tenant, name) in new[] { (TenantA, "Ann"), (TenantB, "Bob"), (TenantA, "Amy") })
        {
            await using var space = factory.CreateObjectSpace(As(tenant), Layer);
            space.CreateObject<TiAccount>(name.Length + (int)name[1]).Name = name;
            await space.CommitChangesAsync();
        }

        Assert.Equal(["Amy", "Ann"], Names(Db));
        Assert.Equal(["Bob"], Names(dbB));
        await using (var a = factory.CreateObjectSpace(As(TenantA), Layer))
            Assert.Equal(["Amy", "Ann"], (await a.Query<TiAccount>().OrderBy(x => x.Name).ToListAsync()).Select(x => x.Name));
        await using (var b = factory.CreateObjectSpace(As(TenantB), Layer))
            Assert.Equal(["Bob"], (await b.Query<TiAccount>().ToListAsync()).Select(x => x.Name));

        // One activation (one schema check) per database, however many ObjectSpaces used it; the resolver ran once per ObjectSpace.
        Assert.Equal(1, ResolvedOf(factory).Active("a")!.Activations);
        Assert.Equal(1, ResolvedOf(factory).Active("b")!.Activations);
        Assert.Equal(5, resolver.Calls);
    }

    [ConformanceFact]
    public void AnObjectOfOneTenantsObjectSpaceCannotBeUsedWithAnotherTenantsObjectSpace()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = Definition();
        using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition, new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB))));
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var seed = factory.CreateObjectSpace(As(tenant));
            seed.CreateObject<TiAccount>(1).Name = "root";
            seed.CommitChanges();
        }
        using var a = factory.CreateObjectSpace(As(TenantA));
        using var b = factory.CreateObjectSpace(As(TenantB));
        var parent = a.Query<TiAccount>().Include(x => x.Children).Single();
        var other = b.Query<TiAccount>().Single();

        var error = Assert.Throws<SpoObjectStateException>(() => parent.Children.Add(other));
        Assert.Equal("SPO1074", error.Code);
    }

    [ConformanceFact]
    public async Task TwoConcurrentFirstUsesOfOneKeyActivateOnceAndAFailingDatabaseLeavesAnotherKeyWorking()
    {
        using var dbB = fixture.CreateDatabase();
        OpenProbeProvider? probe = null;
        var resolver = new MapResolver()
            .Map(TenantA, "a", TargetOf(Db))
            .Map(TenantB, "b", TargetOf(dbB, p => probe = OpenProbeProvider.Wrap(p)));
        var definition = Definition();
        await using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition, resolver));
        await using var one = factory.CreateObjectSpace(As(TenantA));
        await using var two = factory.CreateObjectSpace(As(TenantA));

        using var start = new ManualResetEventSlim();
        var first = Task.Run(async () => { start.Wait(); return await one.Query<TiAccount>().ToListAsync(); });
        var second = Task.Run(async () => { start.Wait(); return await two.Query<TiAccount>().ToListAsync(); });
        start.Set();
        await Task.WhenAll(first, second);
        Assert.Equal(1, ResolvedOf(factory, null).Active("a")!.Activations);

        // Tenant B's database is down: its error names the layer and the key; tenant A goes on.
        await using (var b = factory.CreateObjectSpace(As(TenantB)))
        {
            probe!.FailNext(1);
            var down = await Assert.ThrowsAsync<SpoModelException>(() => b.Query<TiAccount>().ToListAsync());
            Assert.Equal(SpoModelException.DataLayerOpenFailed, down.Code);
            Assert.Contains("[b]", down.Message, StringComparison.Ordinal);
            Assert.False(ResolvedOf(factory, null).Active("b")!.IsActivated);
        }
        await using (var a = factory.CreateObjectSpace(As(TenantA)))
        {
            a.CreateObject<TiAccount>(1).Name = "Ann";
            await a.CommitChangesAsync();
        }

        // The failure was not remembered: B works once its database is back.
        await using var again = factory.CreateObjectSpace(As(TenantB));
        Assert.Empty(await again.Query<TiAccount>().ToListAsync());
        Assert.Equal(1, ResolvedOf(factory, null).Active("b")!.Activations);
    }

    [ConformanceFact]
    public async Task MigrateByKeyMigratesOnlyThatDatabaseAndItsStatusIsReadByKey()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = Definition();
        await using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition,
            new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB)), o => o.SchemaMode = SpoSchemaMode.RequireCurrent));

        Assert.Equal(SpoMigrationState.Empty, (await factory.GetMigrationStatusAsync(null, "a")).State);
        await factory.MigrateAsync(null, "a");

        Assert.Equal(SpoMigrationState.Current, (await factory.GetMigrationStatusAsync(null, "a")).State);
        Assert.Equal(SpoMigrationState.Empty, factory.GetMigrationStatus(null, "b").State);
        Assert.Contains(Db.TableNames(), t => string.Equals(t, "TiAccount", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(dbB.TableNames(), t => string.Equals(t, "TiAccount", StringComparison.OrdinalIgnoreCase));

        // A is current and opens; B is not migrated, so its check fails until the application migrates it too.
        await factory.ActivateAsync(null, "a");
        Assert.Throws<SpoMigrationStateException>(() => factory.Activate(null, "b"));
        factory.Migrate(null, "b");
        await using var b = factory.CreateObjectSpace(As(TenantB));
        Assert.Empty(await b.Query<TiAccount>().ToListAsync());
    }

    [ConformanceFact]
    public async Task MigrationScriptsUseTheSelectedTargetAndLeaveItsSchemaUntouched()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = Definition();
        var resolver = new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB));
        var provider = Db.CreateProvider();
        await using var factory = SpoDataLayers.Create(d => d
            .Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)
            .AddResolved(Layer, definition, resolver));
        await factory.MigrateAsync(Layer, "a");

        Assert.True(factory.GenerateMigrationScript(Layer, "a").IsEmpty);
        Assert.True((await factory.GenerateMigrationScriptAsync(Layer, "a")).IsEmpty);
        var pending = factory.GenerateMigrationScript(Layer, "b");
        Assert.False(pending.IsEmpty);
        Assert.Equal(pending.Sql, (await factory.GenerateMigrationScriptAsync(Layer, "b")).Sql);
        Assert.Equal(SpoMigrationState.Empty, factory.GetMigrationStatus(Layer, "b").State);
        Assert.Empty(dbB.TableNames());
        Assert.Equal(0, ResolvedOf(factory).Active("b")!.Activations);
        Assert.Equal(SpoModelException.TargetKeyMismatch,
            Assert.Throws<SpoModelException>(() => factory.GenerateMigrationScript(Layer)).Code);

        var calls = resolver.Calls;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.GenerateMigrationScriptAsync(Layer, "b", cancelled.Token));
        Assert.Equal(calls, resolver.Calls);
    }

    [ConformanceFact]
    public async Task WithTenantModeAndADatabasePerTenantTheTenantFilterStaysInEveryStatement()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = Definition(tenantMode: true);
        await using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition, new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB))));
        await using (var a = factory.CreateObjectSpace(As(TenantA)))
        {
            a.CreateObject<TiAccount>(1).Name = "Ann";
            await a.CommitChangesAsync();
        }

        // A row of tenant B lands in tenant A's database (a misrouted write through a fixed layer): the tenant wall still holds.
        await using (var misrouted = SpoDataLayers.Create(d => d.Default(definition, Db.CreateProvider(), Db.CreateProvider().HasConnectionSource ? null : Db.ConnectionString)))
        await using (var wrong = misrouted.CreateObjectSpace(As(TenantB)))
        {
            wrong.CreateObject<TiAccount>(2).Name = "Bob";
            await wrong.CommitChangesAsync();
        }

        await using var space = factory.CreateObjectSpace(As(TenantA));
        Assert.Equal(["Ann"], (await space.Query<TiAccount>().ToListAsync()).Select(x => x.Name));
        Assert.Equal(1, await space.Query<TiAccount>().CountAsync());
        Assert.Null(await space.GetObjectByKeyAsync<TiAccount>(2));
        Assert.Equal(2, Names(Db).Count);
    }

    [ConformanceFact]
    public async Task InTenantModeWithADatabasePerTenantEachDatabaseRecordsItsLevels()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<TenantIsolationModule>().UseTenantMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        await using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition, new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB))));
        await factory.ActivateAsync(null, "a");
        await factory.ActivateAsync(null, "b");

        var sql = $"SELECT count(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LevelChanged}";
        var classes = definition.Bind(Db.CreateProvider()).Entities.Count;
        Assert.Equal(classes, Convert.ToInt32(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(classes, Convert.ToInt32(dbB.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public async Task CallsByKeyNeedAResolvedLayerAndAResolverAnswerForThatKey()
    {
        var definition = Definition();
        ISpoDataLayerResolver wrongKey = new Answer(_ => SpoDataLayerTarget.FromProvider("other", Db.CreateProvider(), Db.CreateProvider().HasConnectionSource ? null : Db.ConnectionString));
        ISpoDataLayerResolver none = new Answer(_ => null!);
        await using var factory = SpoDataLayers.Create(d => d
            .Default(definition, Db.CreateProvider(), Db.CreateProvider().HasConnectionSource ? null : Db.ConnectionString)
            .AddResolved("wrong", definition, wrongKey)
            .AddResolved("none", definition, none));

        Assert.Equal(SpoModelException.ResolvedTargetInvalid, Assert.Throws<SpoModelException>(() => factory.Migrate("wrong", "a")).Code);
        Assert.Equal(SpoModelException.ResolvedTargetInvalid, Assert.Throws<SpoModelException>(() => factory.CreateObjectSpace(As(TenantA), "none")).Code);
        Assert.Equal(SpoModelException.TargetKeyMismatch, Assert.Throws<SpoModelException>(() => factory.Migrate(null, "a")).Code);
        Assert.Equal(SpoModelException.TargetKeyMismatch, Assert.Throws<SpoModelException>(() => factory.Migrate("wrong")).Code);
        Assert.Equal(SpoModelException.TargetKeyMismatch, Assert.Throws<SpoModelException>(() => factory.CreateSystemObjectSpace("nightly job", "wrong")).Code);
        Assert.Equal(SpoModelException.TargetKeyMismatch, (await Assert.ThrowsAsync<SpoModelException>(() => factory.GetMigrationStatusAsync("wrong"))).Code);
    }

    [ConformanceFact]
    public async Task ASystemObjectSpaceOfAResolvedLayerWorksOnTheTargetOfItsKey()
    {
        using var dbB = fixture.CreateDatabase();
        var definition = Definition();
        await using var factory = SpoDataLayers.Create(d => d.DefaultResolved(definition, new MapResolver().Map(TenantA, "a", TargetOf(Db)).Map(TenantB, "b", TargetOf(dbB)), o => o.AllowSystemObjectSpace = true));
        await using (var system = factory.CreateSystemObjectSpace("seed reference data", null, "b"))
        {
            system.CreateObject<TiAccount>(1).Name = "Seed";
            await system.CommitChangesAsync();
        }

        Assert.Equal(["Seed"], Names(dbB));
        Assert.DoesNotContain(Db.TableNames(), t => string.Equals(t, "TiAccount", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Answer(Func<SpoDataLayerRequest, SpoDataLayerTarget> answer) : ISpoDataLayerResolver
    {
        public SpoDataLayerTarget Resolve(SpoDataLayerRequest request) => answer(request);
    }
}
