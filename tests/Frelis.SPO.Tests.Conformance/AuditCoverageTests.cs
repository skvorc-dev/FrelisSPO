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

    [ConformanceFact]
    public async Task RaisingAuditLevelWritesLevelChangedOnceAndSystemWorkRecordsSystemActor()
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

    [ConformanceFact]
    public async Task UnauditedWriteGuardRefusesWithoutAcceptanceAndWritesEntryWhenAccepted()
    {
        var provider = NewProvider();
        var model = new SpoModelBuilder()
            .AddModule<AuditCoverageModule>()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .Build(provider);

        using (var space = provider.HasConnectionSource ? model.OpenObjectSpace() : model.OpenObjectSpace(Db.ConnectionString))
        {
            // Force schema creation by creating one row.
            var item = space.CreateObject<AuditCovItem>();
            item.Name = "Seed";
            await space.CommitChangesAsync();
        }

        var targetInfo = model.FindEntity(typeof(AuditCovItem))!;
        var ctx = SpoExecutionContext.Create(b => b.UserId = "operator");

        using var conn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString);

        // Without acceptance -> SPO1383.
        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            UnauditedWriteGuard.CheckAndRecordAsync(true, model, conn, null, ctx, null, [targetInfo], acceptUnaudited: false, "BulkUpdate", 42).AsTask());
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, ex.Code);
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.SystemWork}"));

        // With acceptance -> writes 1 SystemWork entry naming the target table and row count.
        await UnauditedWriteGuard.CheckAndRecordAsync(true, model, conn, null, ctx, null, [targetInfo], acceptUnaudited: true, "BulkUpdate", 42);
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.SystemWork}"));
        var reason = Text($"SELECT \"reason\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.SystemWork}");
        Assert.Contains(targetInfo.Table.Name, reason!, StringComparison.Ordinal);
        Assert.Contains("rows=42", reason!, StringComparison.Ordinal);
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
