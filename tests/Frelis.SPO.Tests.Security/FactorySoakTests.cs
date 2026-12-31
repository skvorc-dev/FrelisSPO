using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Security;

[SpoEntity("367c2a15-1fe5-478f-b18a-1e9b56ad878f")]
public sealed partial class SoakRow : SPOBaseObject
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(2), SpoPrivacy]
    public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

public sealed class SoakModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SoakRow.SpoMetadata];
}

public abstract class FactorySoakTests(ProviderFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture)
{
    private const int TenantCount = 2;
    private const string WriterRole = "Soak.Writer";
    private const string ObserverRole = "Soak.Observer";

    private sealed class TestKeys(Guid[] tenants) : ISpoTenantKeyProvider, IDisposable
    {
        private readonly Dictionary<Guid, byte[]> roots = tenants.ToDictionary(
            tenant => tenant, _ => System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        public byte[]? GetRootKey(Guid tenantId) => roots.GetValueOrDefault(tenantId);

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(GetRootKey(tenantId));
        }

        public void Dispose()
        {
            foreach (var key in roots.Values)
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }

    protected sealed class ConnectionTally
    {
        private int open;

        public int Open => Volatile.Read(ref open);

        public void Follow(DbConnection connection)
        {
            Interlocked.Increment(ref open);
            connection.StateChange += OnStateChange;
        }

        private void OnStateChange(object? sender, StateChangeEventArgs change)
        {
            if (change.CurrentState != ConnectionState.Closed)
                return;

            ((DbConnection)sender!).StateChange -= OnStateChange;
            Interlocked.Decrement(ref open);
        }
    }

    protected virtual string UnownedConnectionString => Db.ConnectionString;

    protected virtual void CheckProviderResources(ISpoProvider provider) { }

    protected virtual (ISpoProvider Provider, IDisposable? Lease) ExtendedProvider() => (NewProvider(), null);

    protected abstract int OpenConnections(ISpoProvider provider);

    private (long Heap, int Connections) Measure(ISpoProvider provider, string sample)
    {
        var open = OpenConnections(provider);
        var heap = GC.GetTotalMemory(forceFullCollection: true);
        output.WriteLine($"SOAK {sample}: managed heap {heap.ToString(CultureInfo.InvariantCulture)} bytes, open connections {open.ToString(CultureInfo.InvariantCulture)}");
        return (heap, open);
    }

    protected abstract (int Open, int CheckedOut) SoakConnections(ISpoProvider provider);

    private (long Heap, int Open) MeasureDrained(ISpoProvider provider, Stopwatch clock, string sample, int round)
    {
        var (open, checkedOut) = SoakConnections(provider);
        var heap = GC.GetTotalMemory(forceFullCollection: true);
        output.WriteLine(FormattableString.Invariant(
            $"SOAK {sample}: elapsed {clock.Elapsed}, rounds {round}, managed heap {heap} bytes, open connections {open}, checked-out connections {checkedOut}"));
        Assert.Equal(0, checkedOut);
        Assert.True(open >= 0, $"Invalid open connection count {open}.");
        return (heap, open);
    }

    private static void AssertResourcesStable((long Heap, int Open) warm, (long Heap, int Open) sample, int workers)
    {
        var heapMargin = Math.Max(32L * 1024 * 1024, warm.Heap / 2);
        Assert.True(sample.Heap - warm.Heap <= heapMargin, $"Managed heap grew from {warm.Heap} to {sample.Heap} bytes.");
        Assert.True(sample.Open - warm.Open <= workers, $"Open connections grew from {warm.Open} to {sample.Open}.");
    }

    [ConformanceFact]
    public async Task IndependentSpacesShareOneFactoryThroughConcurrentReadsWritesAndRuleRefresh()
    {
        var mode = Environment.GetEnvironmentVariable("SPO_EXTENDED_SOAK");
        var timed = mode == "30m";
        var extended = mode == "1" || timed;
        var workersPerTenant = extended ? 8 : 2;
        var duration = timed ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(55);
        var timeout = timed ? TimeSpan.FromMinutes(35) : TimeSpan.FromSeconds(extended ? 110 : 45);
        using var limit = new CancellationTokenSource(timeout);
        var cancellation = limit.Token;
        var tenants = Enumerable.Range(0, TenantCount).Select(_ => Guid.NewGuid()).ToArray();
        using var keys = new TestKeys(tenants);
        var model = new SpoModelBuilder().AddModule<SoakModule>().UseTenantMode()
            .UseSecurity(o =>
            {
                o.ExternalIdentity();
                o.PermissionCacheSize(16);
                o.Roles(roles => roles.Add(WriterRole).Allow<SoakRow>(SpoOperations.Read | SpoOperations.Write));
            });
        if (timed)
            model.UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals());
        var definition = model.Define();
        var (provider, lease) = extended ? ExtendedProvider() : (NewProvider(), null);
        using var providerLease = lease;
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : UnownedConnectionString, o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(keys, TimeSpan.FromMinutes(2), TimeSpan.Zero);
            }));
        var security = SpoSecurity.Create(definition, factory);

        ISpoObjectSpace SystemSpace(Guid tenant) => factory.CreateSystemObjectSpace("soak", SpoTenantScope.ForTenant(tenant));
        ISpoObjectSpace Open(SpoSecurityContext context) => factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        SpoSecurityContext Actor(Guid tenant, string role) => security.CreateContext(new SpoExternalIdentity
        {
            TenantId = tenant, UserId = role, Roles = [role],
        });

        var work = new List<(Guid Tenant, Guid Row, string Note, SpoSecurityContext Writer, SpoSecurityContext Observer)>();
        foreach (var tenant in tenants)
        {
            await security.SeedRolesAsync(tenant);
            await using var seed = SystemSpace(tenant);
            var observer = seed.CreateObject<SpoRole>();
            observer.Name = ObserverRole;
            var grant = seed.CreateObject<SpoAccessRule>();
            grant.Role = observer;
            grant.EntityId = SoakRow.SpoMetadata.Id.Value;
            grant.Operations = (int)SpoOperations.Read;
            for (var worker = 0; worker < workersPerTenant; worker++)
            {
                var row = seed.CreateObject<SoakRow>();
                var note = $"{tenant:N}/{worker}";
                row.Note = note;
                work.Add((tenant, row.Id, note, Actor(tenant, WriterRole), Actor(tenant, ObserverRole)));
            }
            await seed.CommitChangesAsync(cancellation);
        }

        var clock = Stopwatch.StartNew();
        var round = 0;
        (long Heap, int Connections) first = default;
        (long Heap, int Open)? warm = null;
        var sampledMidpoint = false;
        do
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expected = round * 3;
            var workers = work.Select(item => Task.Run(async () =>
            {
                await start.Task.WaitAsync(cancellation);
                try
                {
                    await using var writer = Open(item.Writer);
                    await using var stale = Open(item.Writer);
                    var own = writer.Query<SoakRow>().Where(row => row.Id == item.Row);
                    var row = await own.SingleAsync(cancellation);
                    var previous = await stale.Query<SoakRow>().SingleAsync(row => row.Id == item.Row, cancellation);
                    Assert.Equal(expected, row.Amount);
                    Assert.Equal(workersPerTenant, await writer.Query<SoakRow>().CountAsync(cancellation));
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => own.CountAsync(new CancellationToken(canceled: true)));

                    await using (var child = writer.CreateNestedObjectSpace())
                    {
                        child.GetObject(row).Amount++;
                        await child.CommitChangesAsync(cancellation);
                    }
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        writer.CommitChangesAsync(new CancellationToken(canceled: true)));
                    await writer.CommitChangesAsync(cancellation);
                    previous.Amount = -1;
                    await Assert.ThrowsAsync<SpoConcurrencyException>(() => stale.CommitChangesAsync(cancellation));

                    await using (var system = SystemSpace(item.Tenant))
                    {
                        var bulk = system.Query<SoakRow>().Where(value => value.Id == item.Row);
                        Assert.Equal(1, await bulk.ExecuteUpdateAsync(set => set.Set(value => value.Amount, value => value.Amount + 2), cancellation));
                        Assert.Equal(item.Note, (await bulk.SingleAsync(cancellation)).Note);
                    }

                    await using var reader = Open(item.Observer);
                    var observed = await reader.Query<SoakRow>().SingleAsync(value => value.Id == item.Row, cancellation);
                    Assert.Equal(expected + 3, observed.Amount);
                    Assert.Equal(expected != 0, await security.CanAsync(item.Observer, SpoOperations.Write, observed, cancellation));
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException($"Soak worker failed at round {expected / 3}, row {item.Row}.", error);
                }
            }, cancellation)).ToArray();
            start.SetResult();
            await Task.WhenAll(workers);

            if (round == 0)
            {
                if (timed)
                    MeasureDrained(provider, clock, "first round", round + 1);
                else if (extended)
                    first = Measure(provider, "first round");
                foreach (var tenant in tenants)
                {
                    await using var system = SystemSpace(tenant);
                    var grant = system.CreateObject<SpoAccessRule>();
                    grant.Role = await system.Query<SpoRole>().SingleAsync(role => role.Name == ObserverRole, cancellation);
                    grant.EntityId = SoakRow.SpoMetadata.Id.Value;
                    grant.Operations = (int)SpoOperations.Write;
                    await system.CommitChangesAsync(cancellation);
                }
            }
            round++;
            if (timed && warm is null && clock.Elapsed >= TimeSpan.FromMinutes(5))
                warm = MeasureDrained(provider, clock, "warmed", round);
            if (timed && !sampledMidpoint && clock.Elapsed >= TimeSpan.FromMinutes(15))
            {
                AssertResourcesStable(warm!.Value, MeasureDrained(provider, clock, "midpoint", round), work.Count);
                sampledMidpoint = true;
            }
        }
        while ((!timed && round < 2) || (extended && clock.Elapsed < duration));

        foreach (var tenant in tenants)
        {
            await using var check = SystemSpace(tenant);
            if (!timed)
            {
                var amounts = await check.Query<SoakRow>().Select(row => row.Amount).ToListAsync(cancellation);
                Assert.Equal(workersPerTenant, amounts.Count);
                Assert.All(amounts, amount => Assert.Equal(round * 3, amount));
                continue;
            }

            var rows = await check.Query<SoakRow>().ToListAsync(cancellation);
            Assert.Equal(workersPerTenant, rows.Count);
            foreach (var item in work.Where(item => item.Tenant == tenant))
            {
                var row = Assert.Single(rows, row => row.Id == item.Row);
                Assert.Equal(item.Note, row.Note);
                Assert.Equal(round * 3, row.Amount);
                Assert.Equal(1 + 2L * round, row.Version);
            }

            var history = check.Audit.Query().ByEntity<SoakRow>();
            var changes = (long)round * workersPerTenant;
            Assert.Equal((long)workersPerTenant, await history.ByKind(SpoAuditKind.Create).CountAsync(cancellation));
            Assert.Equal(changes, await history.ByKind(SpoAuditKind.Update).CountAsync(cancellation));
            Assert.Equal(changes, await history.ByKind(SpoAuditKind.BulkUpdate).CountAsync(cancellation));
        }
        CheckProviderResources(provider);
        if (timed)
        {
            Assert.True(sampledMidpoint);
            Assert.True(round >= 2);
            AssertResourcesStable(warm!.Value, MeasureDrained(provider, clock, "final", round), work.Count);
        }
        else if (extended)
        {
            var last = Measure(provider, "last round");
            var heapMargin = Math.Max(32L * 1024 * 1024, first.Heap / 2);
            var connectionMargin = TenantCount * workersPerTenant;
            Assert.True(last.Heap - first.Heap <= heapMargin, $"Managed heap grew from {first.Heap} to {last.Heap} bytes.");
            Assert.True(last.Connections - first.Connections <= connectionMargin,
                $"Open connections grew from {first.Connections} to {last.Connections}.");
        }
    }
}
