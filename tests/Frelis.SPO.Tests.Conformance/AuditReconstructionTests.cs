using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f15c0001-0000-0000-0000-000000000001")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditReconOrder : SPOBaseObject
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
    [SpoField(3), SpoPrecision(18, 2)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(4), SpoAuditExclude] public string? Scratch { get => field; set => SetPropertyValue(nameof(Scratch), ref field, value); }
    [SpoField(5)] public byte[]? Payload { get => field; set => SetPropertyValue(nameof(Payload), ref field, value); }
    [SpoField(6), SpoDelayed] public partial string? Details { get; set; }
}

public sealed class AuditReconTestModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditReconOrder.SpoMetadata];
}

/// <summary>Conformance tests for <c>GetStateAt</c> and <c>Revert</c> (card P1.F15.11).</summary>
public abstract class AuditReconstructionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current += delta;
    }

    [ConformanceFact]
    public async Task AHistoricalSnapshotCannotReturnFieldsFromAnotherTenantsObject()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>()
            .UseTenantMode().UseTimeProvider(clock).UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            options => options.AllowSystemObjectSpace = true));
        using var own = factory.CreateSystemObjectSpace("own history", SpoTenantScope.ForTenant(Guid.CreateVersion7()));
        using var other = factory.CreateSystemObjectSpace("other history", SpoTenantScope.ForTenant(Guid.CreateVersion7()));

        var ownOrder = own.CreateObject<AuditReconOrder>();
        ownOrder.Code = "original";
        await own.CommitChangesAsync();
        var foreignOrder = other.CreateObject<AuditReconOrder>();
        foreignOrder.Code = "other tenant";
        await other.CommitChangesAsync();

        var at = clock.GetUtcNow().UtcDateTime;
        clock.Advance(TimeSpan.FromSeconds(10));
        ownOrder.Code = "changed";
        await own.CommitChangesAsync();

        var snapshot = await own.Audit.GetStateAtAsync(ownOrder, at);
        Assert.NotNull(snapshot);
        Assert.Equal("original", snapshot.GetField(nameof(AuditReconOrder.Code))?.Value);
        var foreign = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => own.Audit.GetStateAtAsync(foreignOrder, at));
        Assert.Equal(SpoObjectSpaceException.NotTracked, foreign.Code);
        other.Dispose();
        var closed = Assert.Throws<SpoObjectSpaceException>(() => own.Audit.GetStateAt(foreignOrder, at));
        Assert.Equal(SpoObjectSpaceException.NotTracked, closed.Code);
    }

    [ConformanceFact]
    public async Task AHistoricalSnapshotRefusesAnObjectThatHasNeverBeenSaved()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        using var factory = SnapshotFactory(clock);
        using var space = factory.CreateSystemObjectSpace("history");
        var pending = space.CreateObject<AuditReconOrder>();
        pending.Code = "pending insert";

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.GetStateAtAsync(pending, clock.GetUtcNow().UtcDateTime));
        Assert.Equal(SpoObjectSpaceException.NotTracked, error.Code);
    }

    [ConformanceFact]
    public async Task AHistoricalSnapshotUsesStoredValuesEvenWhenTheObjectHasUnsavedChanges()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        using var factory = SnapshotFactory(clock);
        using var space = factory.CreateSystemObjectSpace("history");
        var order = space.CreateObject<AuditReconOrder>();
        order.Code = "stored";
        await space.CommitChangesAsync();
        var atCreation = clock.GetUtcNow().UtcDateTime;

        clock.Advance(TimeSpan.FromSeconds(10));
        order.Code = "pending";
        var before = Assert.IsType<SpoAuditSnapshot<AuditReconOrder>>(space.Audit.GetStateAt(order, atCreation));
        var now = Assert.IsType<SpoAuditSnapshot<AuditReconOrder>>(await space.Audit.GetStateAtAsync(order, clock.GetUtcNow().UtcDateTime));
        Assert.Equal("stored", before.GetField(nameof(AuditReconOrder.Code))?.Value);
        Assert.Equal("stored", now.GetField(nameof(AuditReconOrder.Code))?.Value);
        Assert.Equal("pending", order.Code);
        Assert.True(space.IsModified);
    }

    [ConformanceFact]
    public async Task AHistoricalSnapshotReadsStoredDelayedValuesWithoutLoadingTheTrackedObject()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        using var factory = SnapshotFactory(clock);
        using var writer = factory.CreateSystemObjectSpace("seed");
        var order = writer.CreateObject<AuditReconOrder>();
        order.Details = "stored delayed field";
        await writer.CommitChangesAsync();

        using var reader = factory.CreateSystemObjectSpace("history");
        var loaded = (await reader.GetObjectByKeyAsync<AuditReconOrder>(order.Id))!;
        Assert.False(reader.IsDelayedLoaded(loaded, nameof(AuditReconOrder.Details)));
        var snapshot = await reader.Audit.GetStateAtAsync(loaded, clock.GetUtcNow().UtcDateTime);

        Assert.Equal("stored delayed field", snapshot?.GetField(nameof(AuditReconOrder.Details))?.Value);
        Assert.False(reader.IsDelayedLoaded(loaded, nameof(AuditReconOrder.Details)));
    }

    [ConformanceFact]
    public async Task AHistoricalSnapshotUsesTheCurrentRowWhenAnotherSpaceCommitted()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        using var factory = SnapshotFactory(clock);
        using var reader = factory.CreateSystemObjectSpace("read history");
        var order = reader.CreateObject<AuditReconOrder>();
        order.Code = "first";
        order.Quantity = 1;
        await reader.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(10));
        using (var writer = factory.CreateSystemObjectSpace("write history"))
        {
            var current = (await writer.GetObjectByKeyAsync<AuditReconOrder>(order.Id))!;
            current.Code = "second";
            await writer.CommitChangesAsync();
            clock.Advance(TimeSpan.FromSeconds(10));
            current.Quantity = 2;
            await writer.CommitChangesAsync();
        }

        var between = clock.GetUtcNow().UtcDateTime.AddSeconds(-5);
        var snapshot = Assert.IsType<SpoAuditSnapshot<AuditReconOrder>>(await reader.Audit.GetStateAtAsync(order, between));
        Assert.Equal("second", snapshot.GetField(nameof(AuditReconOrder.Code))?.Value);
        Assert.Equal(1, snapshot.GetField(nameof(AuditReconOrder.Quantity))?.Value);
        Assert.Equal(("first", 1), (order.Code, order.Quantity));
        Assert.False(reader.IsModified);
    }

    [ConformanceFact]
    public async Task ARevertCannotOverwriteAnUnsavedOverlappingChangeWithoutForce()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        using var factory = SnapshotFactory(clock);
        using var space = factory.CreateSystemObjectSpace("revert");
        var order = space.CreateObject<AuditReconOrder>();
        order.Code = "original";
        await space.CommitChangesAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        order.Code = "committed";
        await space.CommitChangesAsync();

        var update = Assert.Single(await space.Audit.ForObjectAsync(order), entry => entry.Kind == SpoAuditKind.Update);
        order.Code = "pending";
        order.Quantity = 9;
        var refused = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.RevertAsync(order, update.TransactionId));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, refused.Code);
        Assert.Equal(("pending", 9), (order.Code, order.Quantity));

        await space.Audit.RevertAsync(order, update.TransactionId, force: true);
        Assert.Equal(("original", 9), (order.Code, order.Quantity));
    }

    private ISpoObjectSpaceFactory SnapshotFactory(FixedClock clock)
    {
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>()
            .UseTimeProvider(clock).UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Define();
        var provider = Db.CreateProvider();
        return SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
    }

    [ConformanceFact]
    public async Task GetStateAtReconstructsSeededSequenceAndMarksExcludedAndHashedUnknown()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder()
            .AddModule<AuditReconTestModule>()
            .UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));

        using var sys = factory.CreateSystemObjectSpace("recon");
        var beforeCreate = clock.GetUtcNow().UtcDateTime;
        clock.Advance(TimeSpan.FromSeconds(10));

        var order = sys.CreateObject<AuditReconOrder>();
        order.Code = "ORD-0";
        order.Quantity = 1;
        order.Price = 10.00m;
        order.Scratch = "secret-0";
        order.Payload = [1, 2, 3];
        await sys.CommitChangesAsync();

        var snapshots = new List<(DateTime At, string Code, int Qty, decimal Price)>
        {
            (clock.GetUtcNow().UtcDateTime, order.Code, order.Quantity, order.Price),
        };

        var rng = new Random(42);
        for (var step = 1; step <= 10; step++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            order.Code = $"ORD-{step}";
            order.Quantity = rng.Next(1, 500);
            order.Price = Math.Round((decimal)(rng.NextDouble() * 1000), 2);
            order.Scratch = $"scratch-{step}";
            order.Payload = [(byte)step, (byte)(step + 1)];
#pragma warning disable SPO0090 // Intentional multi-commit history sequence
            await sys.CommitChangesAsync();
#pragma warning restore SPO0090
            snapshots.Add((clock.GetUtcNow().UtcDateTime, order.Code, order.Quantity, order.Price));
        }

        // Before Create returns null
        var before = await sys.Audit.GetStateAtAsync(order, beforeCreate);
        Assert.Null(before);

        // Every point in the 10-step sequence matches exactly for Known fields, and Unknown for Excluded/Hashed
        foreach (var (at, expectedCode, expectedQty, expectedPrice) in snapshots)
        {
            var snap = await sys.Audit.GetStateAtAsync(order, at);
            Assert.NotNull(snap);
            Assert.Equal(SpoAuditFieldStatus.Known, snap!.GetField(nameof(AuditReconOrder.Code))!.Status);
            Assert.Equal(expectedCode, snap.GetField(nameof(AuditReconOrder.Code))!.Value);
            Assert.Equal(expectedQty, snap.GetField(nameof(AuditReconOrder.Quantity))!.Value);
            Assert.Equal(expectedPrice, snap.GetField(nameof(AuditReconOrder.Price))!.Value);
            // Lookup by field number works identically (rename-safe)
            Assert.Equal(expectedCode, snap.GetFieldByNumber(1)!.Value);

            if (at < snapshots[^1].At)
            {
                Assert.Equal(SpoAuditFieldStatus.Unknown, snap.GetField(nameof(AuditReconOrder.Scratch))!.Status);
                Assert.Equal("excluded", snap.GetField(nameof(AuditReconOrder.Scratch))!.Reason);
                Assert.Equal(SpoAuditFieldStatus.Unknown, snap.GetField(nameof(AuditReconOrder.Payload))!.Status);
                Assert.Equal("hashed", snap.GetField(nameof(AuditReconOrder.Payload))!.Reason);
            }
        }
    }

    [ConformanceFact]
    public async Task AuditTimeRangesAndHistoricalStateUseTheExactRequestedInstant()
    {
        var start = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(start);
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        using var sys = factory.CreateSystemObjectSpace("audit-time-boundaries");
        var order = sys.CreateObject<AuditReconOrder>();
        order.Code = "before";
        await sys.CommitChangesAsync();
        clock.Advance(TimeSpan.FromTicks(10));
        order.Code = "after";
        await sys.CommitChangesAsync();

        var between = start.UtcDateTime.AddTicks(7);
        var query = sys.Audit.Query().ByEntity<AuditReconOrder>().ByEntityKey(order.Id.ToString("D"));
        var earlier = query.To(between);
        Assert.Equal(SpoAuditKind.Create, Assert.Single(await earlier.ToListAsync()).Kind);
        Assert.Equal(1L, await earlier.CountAsync());
        var later = sys.Audit.Query().ByEntity<AuditReconOrder>().ByEntityKey(order.Id.ToString("D")).From(between);
        Assert.Equal(SpoAuditKind.Update, Assert.Single(later.ToList()).Kind);
        Assert.Equal(1L, later.Count());
        Assert.Empty(await sys.Audit.Query().ByEntity<AuditReconOrder>().ByEntityKey(order.Id.ToString("D")).From(between).To(between).ToListAsync());
        Assert.Equal(0L, await sys.Audit.Query().ByEntity<AuditReconOrder>().ByEntityKey(order.Id.ToString("D")).From(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)).CountAsync());
        var snapshot = await sys.Audit.GetStateAtAsync(order, between);
        Assert.NotNull(snapshot);
        Assert.Equal(between, snapshot.AsOfUtc);
        Assert.Equal("before", snapshot.GetField(nameof(AuditReconOrder.Code))!.Value);
    }

    [ConformanceFact]
    public async Task RevertRestoresUpdateThroughNormalCommitAndEnforcesAllRefusals()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder()
            .AddModule<AuditReconTestModule>()
            .UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));

        using var sys = factory.CreateSystemObjectSpace("revert");
        var order = sys.CreateObject<AuditReconOrder>();
        order.Code = "INITIAL";
        order.Quantity = 5;
        order.Price = 25.00m;
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(5));
        order.Code = "UPDATED-1";
        order.Quantity = 10;
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(5));
        order.Quantity = 20; // touches Quantity again -> creates later conflict with UPDATED-1
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(5));
        order.Scratch = "excluded-change";
        await sys.CommitChangesAsync();

        var history = await sys.Audit.ForObjectAsync(order);
        var createTx = history.Single(e => e.Kind == SpoAuditKind.Create).TransactionId;
        var update1Tx = history.Single(e => e.Kind == SpoAuditKind.Update && e.Values.Any(v => v.FieldName == nameof(AuditReconOrder.Code))).TransactionId;
        var excludedTx = history.Single(e => e.Kind == SpoAuditKind.Update && e.Values.Any(v => v.FieldName == nameof(AuditReconOrder.Scratch))).TransactionId;

        // 1. Refuses Create commit (SPO1389)
        var createEx = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(order, createTx));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, createEx.Code);

        // 2. Refuses Excluded field even with force=true (SPO1389)
        var exclEx = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(order, excludedTx, force: true));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, exclEx.Code);

        // 3. Refuses update1Tx without force because Quantity was changed later (SPO1389 listing Quantity)
        var conflictEx = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(order, update1Tx, force: false));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, conflictEx.Code);
        Assert.Contains(nameof(AuditReconOrder.Quantity), conflictEx.Message, StringComparison.Ordinal);

        // 4. force=true overrides ONLY the later-change conflict and applies old values as normal tracked changes
        await sys.Audit.RevertAsync(order, update1Tx, force: true);
        Assert.Equal("INITIAL", order.Code);
        Assert.Equal(5, order.Quantity);

        clock.Advance(TimeSpan.FromSeconds(5));
        await sys.CommitChangesAsync();

        // Commit is audited as SpoAuditKind.Revert with reason referencing update1Tx
        var afterRevert = await sys.Audit.ForObjectAsync(order);
        Assert.Equal(SpoAuditKind.Revert, afterRevert[0].Kind);
        Assert.Contains(update1Tx.ToString("D"), afterRevert[0].Reason!, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ARetryAfterATransactionRollbackStillRecordsTheRevert()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>()
            .UseTimeProvider(clock).UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        using var space = factory.CreateSystemObjectSpace("revert");
        var order = space.CreateObject<AuditReconOrder>();
        order.Quantity = 1;
        await space.CommitChangesAsync();
        clock.Advance(TimeSpan.FromSeconds(5));
        order.Quantity = 2;
        await space.CommitChangesAsync();
        var source = Assert.Single(await space.Audit.ForObjectAsync(order), entry => entry.Kind == SpoAuditKind.Update);

        await space.Audit.RevertAsync(order, source.TransactionId);
        clock.Advance(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<IOException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            await space.CommitChangesAsync();
            throw new IOException("rollback after the audit write");
        }));
        Assert.Equal(1, order.Quantity);
        Assert.DoesNotContain(await space.Audit.ForObjectAsync(order), entry => entry.Kind == SpoAuditKind.Revert);

        clock.Advance(TimeSpan.FromSeconds(5));
        await space.CommitChangesAsync();

        var entry = Assert.Single(await space.Audit.ForObjectAsync(order), entry => entry.Kind == SpoAuditKind.Revert);
        Assert.Contains(source.TransactionId.ToString("D"), entry.Reason!, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ASoftDeletedRowLoadedWithIncludeDeletedStillHasItsEarlierState()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            options => options.AllowSystemObjectSpace = true));

        Guid orderId;
        using (var seed = factory.CreateSystemObjectSpace("seed audit history"))
        {
            var order = seed.CreateObject<AuditReconOrder>();
            order.Code = "before deletion";
            await seed.CommitChangesAsync();
            orderId = order.Id;
        }
        var beforeDeletion = clock.GetUtcNow().UtcDateTime;
        clock.Advance(TimeSpan.FromSeconds(10));
        using (var writer = factory.CreateSystemObjectSpace("soft delete order"))
        {
            var order = Assert.IsType<AuditReconOrder>(await writer.GetObjectByKeyAsync<AuditReconOrder>(orderId));
            writer.Delete(order);
            await writer.CommitChangesAsync();
        }

        using var reader = factory.CreateSystemObjectSpace("read audit history");
        var deleted = Assert.Single(await reader.Query<AuditReconOrder>().IncludeDeleted().ToListAsync());
        Assert.Equal(orderId, deleted.Id);
        Assert.True(deleted.IsDeleted);
        var snapshot = Assert.IsType<SpoAuditSnapshot<AuditReconOrder>>(await reader.Audit.GetStateAtAsync(deleted, beforeDeletion));
        Assert.Equal("before deletion", snapshot.GetField(nameof(AuditReconOrder.Code))?.Value);
    }

    // A revert that was never saved marks nothing: a later save of the same object is an ordinary update.
    [ConformanceTheory]
    [InlineData("rollback")]
    [InlineData("set-back")]
    [InlineData("rollback-then-same-value")]
    [InlineData("reload")]
    [InlineData("nothing-to-revert")]
    public async Task ARevertThatIsNotSavedDoesNotMarkALaterUpdate(string discard)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder().AddModule<AuditReconTestModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        using var sys = factory.CreateSystemObjectSpace("revert");

        async Task SaveAsync()
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            await sys.CommitChangesAsync();
        }

        var order = sys.CreateObject<AuditReconOrder>();
        order.Code = "A";
        await SaveAsync();
        order.Code = "B";
        await SaveAsync();
        var toB = (await sys.Audit.ForObjectAsync(order))[0].TransactionId;

        if (discard == "nothing-to-revert")
        {
            order.Code = "A";
            await SaveAsync();
            await sys.Audit.RevertAsync(order, toB, force: true);
        }
        else
        {
            await sys.Audit.RevertAsync(order, toB);
            if (discard == "rollback")
                sys.Rollback();
            else if (discard == "rollback-then-same-value")
            {
                sys.Rollback();
                order.Code = "A";
            }
            else if (discard == "set-back")
                order.Code = "B";
            else
                await sys.ReloadObjectAsync(order);
        }
        await SaveAsync();

        order.Quantity = 7;
        await SaveAsync();

        var history = await sys.Audit.ForObjectAsync(order);
        Assert.DoesNotContain(history, e => e.Kind == SpoAuditKind.Revert);
    }
}
