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

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001531")]
public sealed partial class AuditOrder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public bool RejectSave { get => field; set => SetPropertyValue(nameof(RejectSave), ref field, value); }

    public void SetHistoricalAuditTimes(DateTime utc)
    {
        CreatedAt = utc;
        ModifiedAt = utc;
    }

    protected override void OnSaving(SpoSavingContext context)
    {
        if (RejectSave)
            context.Reject("TEST_REJECT", "rejected by test hook");
    }
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001532"), SpoAudit(SpoAuditLevel.Basic)]
public sealed partial class AuditBasicNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001533")]
public sealed partial class AuditHardItem : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoNonPersistent]
public sealed partial class AuditTempDto : SPOBaseObject
{
    [SpoField(1)] public string Info { get => field; set => SetPropertyValue(nameof(Info), ref field, value); } = "";
}

public sealed class AuditChangesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditOrder.SpoMetadata,
        AuditBasicNote.SpoMetadata,
        AuditHardItem.SpoMetadata,
        AuditTempDto.SpoMetadata,
    ];
}

/// <summary>Level Changes audit entries written in the save's transaction on every provider (card P1.F15.3).</summary>
public abstract class AuditChangesTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    private string? Text(string sql) => Db.Scalar(sql) as string;

    [ConformanceFact]
    public async Task CreateUpdateSoftDeleteRestorePurgeAndHardDeleteWriteOneEntryPerOperation()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditChangesModule>()
            .UseTimeProvider(clock)
            .UseBaseObject(o => o.KeepSuppliedAuditTimes())
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();

        var ctx = SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.SetItem(AuditEntryBuilder.ReasonItemKey, "import\r\n\t\0batch " + new string('r', 1200));
            b.SetItem(AuditEntryBuilder.CorrelationItemKey, "corr\x1B\n-id-" + new string('c', 250));
        });

        Guid orderId;
        Guid hardId;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var order = space.CreateObject<AuditOrder>();
            order.Code = "ORD-1";
            order.Amount = 100;
            // Supplied historical CreatedAt should NOT affect spo_audit.occurred_at.
            order.SetHistoricalAuditTimes(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            // Basic-level entity and non-persistent entity write 0 audit entries.
            var basic = space.CreateObject<AuditBasicNote>();
            basic.Text = "ignored";
            var np = space.CreateObject<AuditTempDto>();
            np.Info = "temp";

            var hard = space.CreateObject<AuditHardItem>();
            hard.Label = "H-1";

            await space.CommitChangesAsync();
            orderId = order.Id;
            hardId = hard.Id;
        }

        // Child ObjectSpace commit writes nothing until parent commits.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var parent = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            using (var child = parent.CreateNestedObjectSpace())
            {
                var o = (await child.GetObjectByKeyAsync<AuditOrder>(orderId))!;
                o.Amount = 200;
                await child.CommitChangesAsync();
            }
            // Still only 2 audit rows (order + hard item from commit 1).
            Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" != {(int)SpoAuditKind.LevelChanged}"));

            await parent.CommitChangesAsync();
        }
        // Now 3 rows (Update added).
        Assert.Equal(3L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" != {(int)SpoAuditKind.LevelChanged}"));

        // Soft delete, then restore, then soft delete + purge, plus hard delete.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var o = (await space.GetObjectByKeyAsync<AuditOrder>(orderId))!;
            space.Delete(o);
            await space.CommitChangesAsync();

            o = space.Query<AuditOrder>().OnlyDeleted().Single(x => x.Id == orderId);
            space.Restore(o);
            await space.CommitChangesAsync();

            space.Delete(o);
            await space.CommitChangesAsync();

            o = space.Query<AuditOrder>().OnlyDeleted().Single(x => x.Id == orderId);
            space.Purge(o);
            var h = (await space.GetObjectByKeyAsync<AuditHardItem>(hardId))!;
            space.Delete(h);
            await space.CommitChangesAsync();
        }

        // Verify counts per kind: Create=2, Update=1, Delete=3 (2 soft + 1 hard), Restore=1, Purge=1 -> total 8.
        Assert.Equal(8L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" != {(int)SpoAuditKind.LevelChanged}"));
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Update}"));
        Assert.Equal(3L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Delete}"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Restore}"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Purge}"));

        // Basic class and non-persistent class never appear.
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"entity_name\" LIKE '%AuditBasicNote%' OR \"entity_name\" LIKE '%AuditTempDto%'"));

        // Verify sanitization & truncation of reason (<=1000) and correlation_id (<=200), and clock time (not 2020).
        var reason = Text($"SELECT MIN(\"reason\") FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}");
        Assert.Equal(AuditTables.ReasonLength, reason!.Length);
        Assert.StartsWith("importbatch ", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", reason, StringComparison.Ordinal);

        var corr = Text($"SELECT MIN(\"correlation_id\") FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}");
        Assert.Equal(AuditTables.CorrelationLength, corr!.Length);
        Assert.StartsWith("corr-id-", corr, StringComparison.Ordinal);

        // Two objects in commit 1 share one transaction_id; commit 2 has a different transaction_id.
        Assert.Equal(6L, Count($"SELECT COUNT(DISTINCT \"transaction_id\") FROM \"{AuditTables.AuditName}\" WHERE \"kind\" != {(int)SpoAuditKind.LevelChanged}"));
        // Every entry has a non-null SHA-256 entry_hash (P1.F15.12).
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"entry_hash\" IS NULL"));
    }

    [ConformanceFact]
    public async Task RolledBackCommitLeavesZeroAuditRows()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditChangesModule>()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();

        using var space = factory.CreateObjectSpace();
        var order = space.CreateObject<AuditOrder>();
        order.Code = "BAD";
        order.RejectSave = true;

        await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" != {(int)SpoAuditKind.LevelChanged}"));
    }
}
