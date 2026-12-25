using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f15b0001-0000-0000-0000-000000000001")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditTamperItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

public sealed class AuditTamperTestModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditTamperItem.SpoMetadata];
}

/// <summary>Conformance tests for tamper-evident sealing, verification, and tamper detection (card P1.F15.13).</summary>
public abstract class AuditTamperTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current += delta;
    }

    private sealed class FixedRoot(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])root.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])root.Clone());
    }

    [ConformanceFact]
    public void ActivationRefusesAuditWithoutKeyProviderUnlessNoSealsIsSet()
    {
        var definition = new SpoModelBuilder()
            .AddModule<AuditTamperTestModule>()
            .UseAudit(SpoAuditLevel.Values)
            .Define();

        var provider = Db.CreateProvider();
        var ex = Assert.Throws<SpoModelException>(() =>
        {
            using var _ = SpoDataLayers.Create(d => d.Default(
                definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        });
        Assert.Equal(SpoModelException.AuditSealKeysRequired, ex.Code);

        // With NoSeals(), activation succeeds and Verify reports NoSeals finding.
        var noSealsDef = new SpoModelBuilder()
            .AddModule<AuditTamperTestModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(
            noSealsDef, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        using var sys = factory.CreateSystemObjectSpace("check");
        var report = sys.Audit.Verify();
        Assert.False(report.IsValid);
        Assert.Contains(report.Findings, f => f.Kind == SpoAuditVerifyFindingKind.NoSeals);
    }

    [ConformanceFact]
    public async Task SealRespectsLagVerifyPassesAndDetectsChangedDeletedReorderedAndUnsealedEntries()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 55);

        var definition = new SpoModelBuilder()
            .AddModule<AuditTamperTestModule>()
            .UseTimeProvider(clock)
            // The background sealer runs on a real timer: out of the way, or it seals what the test is about to seal (card P1.F12.19c).
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(30)).SealInterval(TimeSpan.FromDays(1)))
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        using var sys = factory.CreateSystemObjectSpace("tamper-test");
        var item = sys.CreateObject<AuditTamperItem>();
        item.Name = "Alpha";
        item.Amount = 10;
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(5));
        item.Name = "Beta";
        item.Amount = 20;
        await sys.CommitChangesAsync();

        // Within SealLag: Seal(ignoreLag: false) seals nothing
        var earlySeal = await sys.Audit.SealAsync(ignoreLag: false);
        Assert.Equal(0, earlySeal.EntriesSealed);

        // The first entry is exactly at the lag boundary, then seven ticks older than it.
        clock.Advance(TimeSpan.FromSeconds(25));
        var exactReport = await sys.Audit.VerifyAsync();
        Assert.DoesNotContain(exactReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.UnsealedPastLag);
        clock.Advance(TimeSpan.FromTicks(7));
        var unsealedReport = await sys.Audit.VerifyAsync();
        Assert.False(unsealedReport.IsValid);
        Assert.Contains(unsealedReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.UnsealedPastLag);

        // Seal all pending entries
        var sealedResult = await sys.Audit.SealAsync(ignoreLag: true);
        Assert.True(sealedResult.EntriesSealed >= 2);
        Assert.Equal(1L, sealedResult.SealNumber);

        // Untouched log verifies OK and writes AuditVerify entry
        var okReport = await sys.Audit.VerifyAsync();
        Assert.True(okReport.IsValid, string.Join("; ", okReport.Findings.Select(f => $"{f.Kind}:{f.Detail}")));
        Assert.Equal(1, okReport.SealsChecked);
        Assert.True(okReport.EntriesChecked >= 2);

        // Concurrent sealing produces contiguous seals without gaps
        clock.Advance(TimeSpan.FromMinutes(2));
        item.Amount = 30;
        await sys.CommitChangesAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
        var t1 = Task.Run(async () =>
        {
            using var s1 = factory.CreateSystemObjectSpace("seal-1");
            return await s1.Audit.SealAsync(ignoreLag: true);
        });
        var t2 = Task.Run(async () =>
        {
            using var s2 = factory.CreateSystemObjectSpace("seal-2");
            return await s2.Audit.SealAsync(ignoreLag: true);
        });
        await Task.WhenAll(t1, t2);
        var afterConcurrent = await sys.Audit.VerifyAsync();
        Assert.True(afterConcurrent.IsValid, string.Join("; ", afterConcurrent.Findings.Select(f => $"{f.Kind}:{f.Detail}")));

        var dialect = ((ISqlDialectProvider)provider).Dialect;
        var auditTable = dialect.QuoteTable(AuditTables.AuditName);
        var valueTable = dialect.QuoteTable(AuditTables.ValueName);
        var sealTable = dialect.QuoteTable(AuditTables.SealName);

        // Now tamper with a stored value row via raw SQL (guard off on PG) -> Verify MUST detect EntryHashMismatch + EntriesHashMismatch!
        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            if (rawConn is IRawWriteConnection rawWrite)
            {
                using var tx = rawConn.BeginTransaction();
                if (rawConn is IAuditLockConnection guard)
                    await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {valueTable} SET new_value = 'TAMPERED' WHERE field_name = 'Name'")]);
                tx.Commit();
            }
        }

        var tamperedValueReport = await sys.Audit.VerifyAsync();
        Assert.False(tamperedValueReport.IsValid);
        Assert.Contains(tamperedValueReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.EntryHashMismatch);
        Assert.Contains(tamperedValueReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.EntriesHashMismatch);

        // Delete a sealed entry via raw SQL -> Verify MUST detect EntryMissing!
        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            if (rawConn is IRawWriteConnection rawWrite)
            {
                using var tx = rawConn.BeginTransaction();
                if (rawConn is IAuditLockConnection guard)
                    await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
                rawWrite.ExecuteRaw(tx, [new RawText($"DELETE FROM {auditTable} WHERE seq = 1")]);
                tx.Commit();
            }
        }

        var deletedEntryReport = await sys.Audit.VerifyAsync();
        Assert.False(deletedEntryReport.IsValid);
        Assert.Contains(deletedEntryReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.EntryMissing);

        // Tamper with a seal's seal_hash (simulating re-hash without sealing key) -> Verify MUST detect SealHashMismatch!
        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            if (rawConn is IRawWriteConnection rawWrite)
            {
                using var tx = rawConn.BeginTransaction();
                if (rawConn is IAuditLockConnection guard)
                    await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {sealTable} SET seal_hash = entries_hash WHERE seal_number = 1")]);
                tx.Commit();
            }
        }

        var tamperedSealReport = await sys.Audit.VerifyAsync();
        Assert.False(tamperedSealReport.IsValid);
        Assert.Contains(tamperedSealReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.SealHashMismatch);
    }

    [ConformanceFact]
    public async Task VerifyDetectsEntriesWhoseNewestSealWasRemoved()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 11);
        var definition = new SpoModelBuilder()
            .AddModule<AuditTamperTestModule>()
            .UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(30)).SealInterval(TimeSpan.FromDays(1)))
            .Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        using var sys = factory.CreateSystemObjectSpace("removed-seal");
        await SaveAndSealAsync();
        await SaveAndSealAsync();
        var before = await sys.Audit.VerifyAsync();
        Assert.True(before.IsValid, string.Join("; ", before.Findings.Select(f => $"{f.Kind}:{f.Detail}")));

        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            using var tx = rawConn.BeginTransaction();
            if (rawConn is IAuditLockConnection guard)
                await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
            ((IRawWriteConnection)rawConn).ExecuteRaw(tx, [new RawText($"DELETE FROM {((ISqlDialectProvider)provider).Dialect.QuoteTable(AuditTables.SealName)} WHERE seal_number = 2")]);
            tx.Commit();
        }

        var after = await sys.Audit.VerifyAsync();
        Assert.False(after.IsValid);
        Assert.Contains(after.Findings, f => f.Kind == SpoAuditVerifyFindingKind.SequenceGap && f.EntryId is not null);

        async Task SaveAndSealAsync()
        {
            sys.CreateObject<AuditTamperItem>().Name = "Item";
            await sys.CommitChangesAsync();
            await sys.Audit.SealAsync(ignoreLag: true);
            clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    [ConformanceFact]
    public async Task VerifyDetectsReorderedAndInsertedEntries()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 77);

        var definition = new SpoModelBuilder()
            .AddModule<AuditTamperTestModule>()
            .UseTimeProvider(clock)
            // The background sealer runs on a real timer: out of the way, or it seals what the test is about to seal (card P1.F12.19c).
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(30)).SealInterval(TimeSpan.FromDays(1)))
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        using var sys = factory.CreateSystemObjectSpace("reorder-test");
        var item = sys.CreateObject<AuditTamperItem>();
        item.Name = "First";
        item.Amount = 1;
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(5));
        item.Name = "Second";
        item.Amount = 2;
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromMinutes(2));
        var sealedResult = await sys.Audit.SealAsync(ignoreLag: true);
        Assert.True(sealedResult.EntriesSealed >= 2);

        var auditTable = ((ISqlDialectProvider)provider).Dialect.QuoteTable(AuditTables.AuditName);

        // 1. Reorder: swap seq=1 and seq=2 -> Verify MUST detect EntriesHashMismatch!
        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            if (rawConn is IRawWriteConnection rawWrite)
            {
                using var tx = rawConn.BeginTransaction();
                if (rawConn is IAuditLockConnection guard)
                    await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 99999 WHERE seq = 1")]);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 1 WHERE seq = 2")]);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 2 WHERE seq = 99999")]);
                tx.Commit();
            }
        }

        var reorderedReport = await sys.Audit.VerifyAsync();
        Assert.False(reorderedReport.IsValid);
        Assert.Contains(reorderedReport.Findings, f => f.Kind == SpoAuditVerifyFindingKind.EntriesHashMismatch);

        // 2. Inserted entry: swap back, then assign a seq inside the sealed range to an unsealed entry (e.g. the AuditVerify entry) -> Verify MUST detect EntryMissing / EntriesHashMismatch!
        using (var rawConn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        {
            if (rawConn is IRawWriteConnection rawWrite)
            {
                using var tx = rawConn.BeginTransaction();
                if (rawConn is IAuditLockConnection guard)
                    await guard.EnableAuditPurgeAsync(true, tx, CancellationToken.None);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 99999 WHERE seq = 1")]);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 1 WHERE seq = 2")]);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 2 WHERE seq = 99999")]);
                rawWrite.ExecuteRaw(tx, [new RawText($"UPDATE {auditTable} SET seq = 1 WHERE seq IS NULL")]);
                tx.Commit();
            }
        }

        var insertedReport = await sys.Audit.VerifyAsync();
        Assert.False(insertedReport.IsValid);
        Assert.Contains(insertedReport.Findings, f => f.Kind is SpoAuditVerifyFindingKind.EntryMissing or SpoAuditVerifyFindingKind.EntriesHashMismatch);
    }
}
