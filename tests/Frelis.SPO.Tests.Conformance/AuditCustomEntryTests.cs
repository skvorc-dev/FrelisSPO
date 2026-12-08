using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f15f0001-0000-0000-0000-000000000001")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditCustomInvoice : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("f15f0002-0000-0000-0000-000000000002")]
public sealed partial class AuditBasicOnlyRow : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AuditCustomModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditCustomInvoice.SpoMetadata];
}

public sealed class AuditBasicOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditBasicOnlyRow.SpoMetadata];
}

/// <summary>Conformance tests for custom application audit entries (card P1.F15.15).</summary>
public abstract class AuditCustomEntryTests(ProviderFixture fixture) : ConformanceTests(fixture)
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
    public async Task PendingCustomEntriesCommitWithTransactionClearOnRollbackAndVerifyInSealChain()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 91);

        var definition = new SpoModelBuilder()
            .AddModule<AuditCustomModule>()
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

        using var sys = factory.CreateSystemObjectSpace("custom-test");

        // 1. Invalid codes throw ArgumentException
        Assert.Throws<ArgumentException>(() => sys.Audit.Write(""));
        Assert.Throws<ArgumentException>(() => sys.Audit.Write("bad code with spaces"));
        Assert.Throws<ArgumentException>(() => sys.Audit.Write("bad;DROP TABLE"));
        Assert.Throws<ArgumentException>(() => sys.Audit.Write(new string('a', 129)));

        // 2. Pending entry tied to an entity commit shares its transaction_id
        var inv = sys.CreateObject<AuditCustomInvoice>();
        inv.Number = "INV-100";
        sys.Audit.Write("invoice.printed", "Printed\x00\x07 for '; DROP TABLE spo_audit; --", inv);
        await sys.CommitChangesAsync();

        var forInv = await sys.Audit.ForObjectAsync(inv);
        var createEntry = Assert.Single(forInv, e => e.Kind == SpoAuditKind.Create);
        var customEntry = Assert.Single(forInv, e => e.Kind == SpoAuditKind.Custom);
        Assert.Equal(createEntry.TransactionId, customEntry.TransactionId);
        Assert.DoesNotContain("\0", customEntry.Reason!, StringComparison.Ordinal);
        Assert.Contains("invoice.printed", customEntry.Reason!, StringComparison.Ordinal);
        Assert.Contains("'; DROP TABLE spo_audit; --", customEntry.Reason!, StringComparison.Ordinal);

        // 3. Rollback discards pending custom entries
        sys.Audit.Write("invoice.cancelled", "should not be written", inv);
        sys.Rollback();
        await sys.CommitChangesAsync();
        Assert.Empty(await sys.Audit.Query().ByCode("invoice.cancelled").ToListAsync());

        // 4. Commit with ONLY a custom entry opens a transaction and writes it
        clock.Advance(TimeSpan.FromSeconds(5));
        sys.Audit.Write("tax.submitted", new string('X', 2000), inv);
        await sys.CommitChangesAsync();
        var taxEntries = await sys.Audit.Query().ByCode("tax.submitted").ToListAsync();
        Assert.Single(taxEntries);
        Assert.True(taxEntries[0].Reason!.Length <= 1000);

        // 5. WriteAsync writes immediately (and joins a transaction block)
        clock.Advance(TimeSpan.FromSeconds(5));
        await sys.Audit.WriteAsync("export.done", "Immediate event", inv);
        var exportEntries = await sys.Audit.Query().ByCode("export.done").ToListAsync();
        Assert.Single(exportEntries);

        // 6. Seals and verifies cleanly in the tamper-evident chain!
        clock.Advance(TimeSpan.FromMinutes(2));
        var sealedResult = await sys.Audit.SealAsync(ignoreLag: true);
        Assert.True(sealedResult.EntriesSealed >= 4);
        var report = await sys.Audit.VerifyAsync();
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => $"{f.Kind}:{f.Detail}")));
    }

    [ConformanceFact]
    public async Task BasicOnlyModelRefusesCustomAuditWriteWithSpo1386()
    {
        var definition = new SpoModelBuilder()
            .AddModule<AuditBasicOnlyModule>()
            .Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        using var sys = factory.CreateSystemObjectSpace("basic-only");

        var ex1 = Assert.Throws<SpoObjectSpaceException>(() => sys.Audit.Write("app.event"));
        Assert.Equal(SpoObjectSpaceException.AuditNotEnabled, ex1.Code);
        var ex2 = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.WriteAsync("app.event"));
        Assert.Equal(SpoObjectSpaceException.AuditNotEnabled, ex2.Code);
    }
}
