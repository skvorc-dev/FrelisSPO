using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001571")]
public sealed partial class AuditCovItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AuditCoverageModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditCovItem.SpoMetadata];
}

/// <summary>
/// Conformance tests for activation LevelChanged entries, system ObjectSpace actor stamping,
/// and UnauditedWriteGuard fail-closed refusal and opt-in logging (D-92, card P1.F15.7).
/// </summary>
public abstract class AuditCoverageTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task ReconstructionRefusesATimeBeforeValueAuditingBegan()
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var provider = NewProvider();
        ISpoObjectSpaceFactory WithAuditLevel(SpoAuditLevel level)
        {
            var definition = new SpoModelBuilder().AddModule<AuditCoverageModule>().UseTimeProvider(clock)
                .UseAudit(level, options => options.NoSeals()).Define();
            return SpoDataLayers.Create(layers => layers.Default(
                definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
        }

        Guid key;
        var changeOnlyTime = clock.GetUtcNow().UtcDateTime;
        using (var original = WithAuditLevel(SpoAuditLevel.Changes))
        using (var write = original.CreateSystemObjectSpace("fixture before value auditing"))
        {
            var item = write.CreateObject<AuditCovItem>();
            item.Name = "before values";
            key = item.Id;
            await write.CommitChangesAsync();
        }

        clock.Now += TimeSpan.FromMinutes(1);
        using var upgraded = WithAuditLevel(SpoAuditLevel.Values);
        await upgraded.ActivateAsync();
        using var current = upgraded.CreateSystemObjectSpace("fixture after value auditing");
        var saved = Assert.IsType<AuditCovItem>(await current.GetObjectByKeyAsync<AuditCovItem>(key));
        clock.Now += TimeSpan.FromMinutes(1);
        saved.Name = "recorded value";
        await current.CommitChangesAsync();

        var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => current.Audit.GetStateAtAsync(saved, changeOnlyTime));

        Assert.Equal(SpoObjectSpaceException.AuditHistoryIncomplete, failure.Code);
        var latest = await current.Audit.GetStateAtAsync(saved, clock.GetUtcNow().UtcDateTime);
        Assert.Equal("recorded value", latest?.GetField(nameof(AuditCovItem.Name))?.Value);
    }

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        private static readonly byte[] Root = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
        public byte[]? GetRootKey(Guid tenantId) => Root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(Root);
    }

    private sealed class AllowAllAudit : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private ISpoObjectSpaceFactory At(SpoAuditLevel level, bool tenantMode, TimeProvider clock, Action? onBegin = null)
    {
        var builder = new SpoModelBuilder().AddModule<AuditCoverageModule>().UseTimeProvider(clock).UseAudit(level, _ => { });
        if (tenantMode)
            builder.UseTenantMode();
        var provider = NewProvider();
        if (onBegin is not null)
            provider = CommitFaultProvider.Wrap(provider, onBegin: onBegin);
        var definition = builder.Define();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot());
            o.UseAuditAccess(new AllowAllAudit());
        }));
    }

    // The system ObjectSpace that sees the level entries: over all tenants in tenant mode.
    private static ISpoObjectSpace Everything(ISpoObjectSpaceFactory factory, bool tenantMode) =>
        factory.CreateSystemObjectSpace("levels", tenantMode ? SpoTenantScope.AllTenants : default);

    private static async Task<string[]> LevelEntries(ISpoObjectSpaceFactory factory, bool tenantMode)
    {
        using var space = Everything(factory, tenantMode);
        var entries = await space.Audit.Query().ByKind(SpoAuditKind.LevelChanged).ToListAsync();
        return [.. entries.OrderBy(e => e.OccurredAtUtc).Select(e => e.Reason!)];
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangedLevelIsRecordedOnceAndOnlyASystemObjectSpaceOverEverythingSeesItInTenantMode(bool tenantMode)
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        foreach (var level in new[] { SpoAuditLevel.Values, SpoAuditLevel.Values, SpoAuditLevel.Changes, SpoAuditLevel.Changes })
        {
            clock.Now += TimeSpan.FromMinutes(1);
            using var started = At(level, tenantMode, clock);
            await started.ActivateAsync();
        }

        using var factory = At(SpoAuditLevel.Changes, tenantMode, clock);
        Assert.Equal(["None -> Values", "Values -> Changes"], await LevelEntries(factory, tenantMode));

        if (!tenantMode)
            return;
        var tenant = Guid.CreateVersion7();
        using var ofTenant = factory.CreateSystemObjectSpace("one tenant", SpoTenantScope.ForTenant(tenant));
        using var user = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(c => { c.UserId = "u"; c.TenantId = tenant; }) });
        foreach (var space in new[] { ofTenant, user })
        {
            Assert.Empty(await space.Audit.Query().ByKind(SpoAuditKind.LevelChanged).ToListAsync());
            var item = space.CreateObject<AuditCovItem>();
            item.Name = "a";
            await space.CommitChangesAsync();
            Assert.DoesNotContain(await space.Audit.ForObjectAsync(item), e => e.Kind == SpoAuditKind.LevelChanged);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATimeBeforeValueAuditingBeganIsRefusedInEveryTenant(bool tenantMode)
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        Guid[] tenants = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        SpoObjectSpaceOptions Of(Guid tenant) => new()
        {
            Context = SpoExecutionContext.Create(c => { c.UserId = "u"; if (tenantMode) c.TenantId = tenant; }),
        };
        var before = clock.GetUtcNow().UtcDateTime;
        var keys = new Guid[2];
        using (var original = At(SpoAuditLevel.Changes, tenantMode, clock))
        {
            for (var i = 0; i < 2; i++)
            {
                using var write = original.CreateObjectSpace(Of(tenants[i]));
                var item = write.CreateObject<AuditCovItem>();
                item.Name = "before values";
                keys[i] = item.Id;
                await write.CommitChangesAsync();
                clock.Now += TimeSpan.FromSeconds(1);
                item.Name = "still before values";
                await write.CommitChangesAsync();
            }
        }

        clock.Now += TimeSpan.FromMinutes(1);
        using var upgraded = At(SpoAuditLevel.Values, tenantMode, clock);
        await upgraded.ActivateAsync();
        for (var i = 0; i < 2; i++)
        {
            using var current = upgraded.CreateObjectSpace(Of(tenants[i]));
            var saved = (await current.GetObjectByKeyAsync<AuditCovItem>(keys[i]))!;
            clock.Now += TimeSpan.FromMinutes(1);
            saved.Name = "recorded";
            await current.CommitChangesAsync();

            var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => current.Audit.GetStateAtAsync(saved, before));
            Assert.Equal(SpoObjectSpaceException.AuditHistoryIncomplete, failure.Code);
            var early = (await current.Audit.ForObjectAsync(saved)).Last(e => e.Kind == SpoAuditKind.Update).TransactionId;
            var revert = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => current.Audit.RevertAsync(saved, early, force: true));
            Assert.Equal(SpoObjectSpaceException.AuditHistoryIncomplete, revert.Code);
            var latest = await current.Audit.GetStateAtAsync(saved, clock.GetUtcNow().UtcDateTime);
            Assert.Equal("recorded", latest?.GetField(nameof(AuditCovItem.Name))?.Value);
        }
    }

    // Both read before either writes: the second one to write must see what the first wrote.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoInstancesStartingTogetherRecordTheLevelOnce(bool tenantMode)
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using (var prepare = At(SpoAuditLevel.Basic, tenantMode, clock))
            prepare.Migrate();
        using var other = At(SpoAuditLevel.Values, tenantMode, clock);
        using (var schema = At(SpoAuditLevel.Values, tenantMode, clock))
            schema.Migrate();

        var interleaved = false;
        Action? beforeTransaction = null;
        using var factory = At(SpoAuditLevel.Values, tenantMode, clock, () => beforeTransaction?.Invoke());
        beforeTransaction = () =>
        {
            if (interleaved)
                return;
            interleaved = true;
            other.Activate();
        };
        factory.Activate();

        Assert.True(interleaved);
        Assert.Equal(["None -> Values"], await LevelEntries(other, tenantMode));
    }

    [ConformanceFact]
    public async Task ANewTenantHasNoSealUntilAnEntryIsWritten()
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using var factory = At(SpoAuditLevel.Values, tenantMode: true, clock);
        using (var other = factory.CreateSystemObjectSpace("seed another tenant", SpoTenantScope.ForTenant(Guid.CreateVersion7())))
        {
            other.CreateObject<AuditCovItem>().Name = "another tenant";
            await other.CommitChangesAsync();
            Assert.Equal(1, (await other.Audit.SealAsync(ignoreLag: true)).EntriesSealed);
        }

        using var empty = factory.CreateSystemObjectSpace("verify new tenant", SpoTenantScope.ForTenant(Guid.CreateVersion7()));
        Assert.Empty(await empty.Audit.Query().ToListAsync());
        var nothing = await empty.Audit.SealAsync(ignoreLag: true);
        Assert.Equal(0, nothing.EntriesSealed);
        Assert.Null(nothing.SealNumber);

        var verified = await empty.Audit.VerifyAsync();
        Assert.True(verified.IsValid);
        Assert.Equal(0, verified.SealsChecked);
        Assert.Equal(0, verified.EntriesChecked);
        Assert.Equal(SpoAuditKind.AuditVerify, Assert.Single(await empty.Audit.Query().ToListAsync()).Kind);
        Assert.Equal(1L, (await empty.Audit.SealAsync(ignoreLag: true)).SealNumber);
    }

    [ConformanceFact]
    public async Task AChainContainingOnlyPurgedBusinessEntriesCanSealItsPurgeRecord()
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using var factory = At(SpoAuditLevel.Values, tenantMode: true, clock);
        using var tenant = factory.CreateSystemObjectSpace("purge old history", SpoTenantScope.ForTenant(Guid.CreateVersion7()));
        tenant.CreateObject<AuditCovItem>().Name = "expired record";
        await tenant.CommitChangesAsync();
        var original = await tenant.Audit.SealAsync(ignoreLag: true);
        Assert.Equal(1, original.EntriesSealed);

        clock.Now += TimeSpan.FromDays(1);
        var purge = await tenant.Audit.PurgeAsync(clock.GetUtcNow().UtcDateTime);
        Assert.Equal(1, purge.EntriesRemoved);
        var marker = Assert.Single(await tenant.Audit.Query().ToListAsync());
        Assert.Equal((SpoAuditKind.AuditPurge, purge.PurgeEntryId), (marker.Kind, (Guid?)marker.Id));
        var continued = await tenant.Audit.SealAsync(ignoreLag: true);
        Assert.Equal(1, continued.EntriesSealed);
        Assert.Equal(purge.PurgeSealNumber + 1, continued.SealNumber);
        Assert.Equal(original.ToSequence + 1, continued.FromSequence);
        Assert.Equal(0, (await tenant.Audit.SealAsync(ignoreLag: true)).EntriesSealed);
        Assert.True((await tenant.Audit.VerifyAsync()).IsValid);
    }

    [ConformanceFact]
    public async Task AChildMergeProducesOneValueAuditEntryWhenTheRootCommits()
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using var factory = At(SpoAuditLevel.Values, tenantMode: true, clock);
        using var root = factory.CreateSystemObjectSpace("root write", SpoTenantScope.ForTenant(Guid.CreateVersion7()));
        using var child = root.CreateNestedObjectSpace();
        var added = child.CreateObject<AuditCovItem>();
        added.Name = "from child";
        child.AuditReason = "child write";

        await child.CommitChangesAsync();

        Assert.Empty(await root.Audit.Query().ByEntity<AuditCovItem>().ToListAsync());
        root.AuditReason = "root write";
        await root.CommitChangesAsync();
        var audited = Assert.Single(await root.Audit.Query().ByEntity<AuditCovItem>().ToListAsync());
        Assert.Equal(SpoAuditKind.Create, audited.Kind);
        Assert.Equal("root write", audited.Reason);
        Assert.Equal(nameof(AuditCovItem.Name), Assert.Single(audited.Values).FieldName);
    }

    // The entry that says a class's level is the one a later start compares with: a purge keeps what it says.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APurgedLevelEntryLeavesTheLevelRecordedAndNoFalseChangeFollows(bool tenantMode)
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using (var first = At(SpoAuditLevel.Changes, tenantMode, clock))
            await first.ActivateAsync();
        clock.Now += TimeSpan.FromMinutes(1);
        using var factory = At(SpoAuditLevel.Values, tenantMode, clock);
        await factory.ActivateAsync();

        clock.Now += TimeSpan.FromDays(1);
        using (var space = Everything(factory, tenantMode))
        {
            Assert.Equal(2, (await space.Audit.SealAsync(ignoreLag: true)).EntriesSealed);
            var purged = await space.Audit.PurgeAsync(clock.GetUtcNow().UtcDateTime);
            Assert.Equal(2, purged.EntriesRemoved);
        }

        clock.Now += TimeSpan.FromMinutes(1);
        using var restarted = At(SpoAuditLevel.Values, tenantMode, clock);
        await restarted.ActivateAsync();

        Assert.Equal(["Values -> Values"], await LevelEntries(restarted, tenantMode));
        using var verify = Everything(restarted, tenantMode);
        await verify.Audit.SealAsync(ignoreLag: true);
        Assert.True((await verify.Audit.VerifyAsync()).IsValid);
    }

    [ConformanceFact]
    public async Task APurgeOfOneTenantKeepsTheLevelEntries()
    {
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        using var factory = At(SpoAuditLevel.Values, tenantMode: true, clock);
        var tenant = Guid.CreateVersion7();
        using (var write = factory.CreateSystemObjectSpace("write", SpoTenantScope.ForTenant(tenant)))
        {
            write.CreateObject<AuditCovItem>().Name = "a";
            await write.CommitChangesAsync();
        }

        clock.Now += TimeSpan.FromDays(1);
        using (var space = factory.CreateSystemObjectSpace("purge", SpoTenantScope.ForTenant(tenant)))
        {
            await space.Audit.SealAsync(ignoreLag: true);
            Assert.Equal(1, (await space.Audit.PurgeAsync(clock.GetUtcNow().UtcDateTime)).EntriesRemoved);
        }

        Assert.Equal(["None -> Values"], await LevelEntries(factory, tenantMode: true));
    }

    // "system:<reason>" in the actor column means a system ObjectSpace; a user id of the same shape is written apart from it.
    [ConformanceTheory]
    [InlineData("system:nightly-cleanup", "user:system:nightly-cleanup")]
    [InlineData("System:x", "user:System:x")]
    [InlineData(" system:x", "user: system:x")]
    [InlineData("\u0001system:x", "user:system:x")]
    [InlineData("systematic", "systematic")]
    public async Task AUserIdNeverReadsAsASystemActor(string userId, string actor)
    {
        var model = new SpoModelBuilder().AddModule<AuditCoverageModule>().UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider());
        var options = new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(c => c.UserId = userId) };
        using var space = NewProvider().HasConnectionSource ? model.OpenObjectSpace(options) : model.OpenObjectSpace(Db.ConnectionString, options);
        space.CreateObject<AuditCovItem>().Name = "by a user";
        await space.CommitChangesAsync();

        Assert.Equal(actor, Text($"SELECT \"actor\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
    }

    [ConformanceFact]
    public async Task RaisingAuditLevelWritesLevelChangedOnceAndRecordsSystemActor()
    {
        var provider = NewProvider();

        // 1. Activate at Changes -> records initial LevelChanged once.
        var defChanges = new SpoModelBuilder()
            .AddModule<AuditCoverageModule>()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .Define();
        using (var factory1 = SpoDataLayers.Create(d => d.Default(defChanges, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory1.ActivateAsync();
        }
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LevelChanged}"));

        // 2. Re-activate at Changes -> no duplicate LevelChanged.
        using (var factory1b = SpoDataLayers.Create(d => d.Default(defChanges, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory1b.ActivateAsync();
        }
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LevelChanged}"));

        // 3. Raise to Values -> writes exactly one LevelChanged ("Changes -> Values").
        var defValues = new SpoModelBuilder()
            .AddModule<AuditCoverageModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();
        using (var factory2 = SpoDataLayers.Create(d => d.Default(defValues, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true)))
        {
            await factory2.ActivateAsync();

            // Opening a system ObjectSpace without committing writes nothing.
            using (var idleSys = factory2.CreateSystemObjectSpace("nightly-cleanup"))
            {
            }
            Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));

            // Committing in a system ObjectSpace stamps "system:<reason>" as actor.
            using (var sys = factory2.CreateSystemObjectSpace("nightly-cleanup"))
            {
                var item = sys.CreateObject<AuditCovItem>();
                item.Name = "BySystem";
                await sys.CommitChangesAsync();
            }
        }

        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LevelChanged}"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LevelChanged} AND \"reason\" = 'Changes -> Values'"));
        Assert.Equal("system:nightly-cleanup", Text($"SELECT \"actor\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
    }

    // A raw write cannot write the per-row entries a commit writes, so an audited class refuses it. A bulk statement does write them (card P1.F22.3).
    [ConformanceFact]
    public async Task RawWritesOnAnAuditedClassAreRefusedAndWriteNothingWhileABulkCallIsAudited()
    {
        var provider = NewProvider();
        var model = new SpoModelBuilder()
            .AddModule<AuditCoverageModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Build(provider);

        using var space = provider.HasConnectionSource ? model.OpenObjectSpace() : model.OpenObjectSpace(Db.ConnectionString);
        var item = space.CreateObject<AuditCovItem>();
        item.Name = "Seed";
        await space.CommitChangesAsync();
        var entries = Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\"");

        var named = Assert.Throws<SpoObjectSpaceException>(() =>
            space.ExecuteSql($"UPDATE {SpoSql.Table<AuditCovItem>()} SET {SpoSql.Identifier("Name")} = {"Raw"}", new SpoSqlWriteOptions { Tables = [typeof(AuditCovItem)] }));
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, named.Code);
        // Without Tables the statement could change any class, so the audited classes of the model refuse it too.
        var unnamed = Assert.Throws<SpoObjectSpaceException>(() =>
            space.ExecuteSql($"UPDATE {SpoSql.Table<AuditCovItem>()} SET {SpoSql.Identifier("Name")} = {"Raw"}"));
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, unnamed.Code);

        Assert.Equal("Seed", Text($"SELECT \"Name\" FROM \"{model.FindEntity(typeof(AuditCovItem))!.Table.Name}\""));
        Assert.Equal(entries, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\""));

        // The bulk update changes the row and writes its entry in the same transaction.
        Assert.Equal(1, space.Query<AuditCovItem>().ExecuteUpdate(s => s.Set(x => x.Name, "Bulk")));
        Assert.Equal("Bulk", Text($"SELECT \"Name\" FROM \"{model.FindEntity(typeof(AuditCovItem))!.Table.Name}\""));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.BulkUpdate}"));
        Assert.Equal(1, await space.Query<AuditCovItem>().ExecuteDeleteAsync());
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.BulkDelete}"));
    }
}
