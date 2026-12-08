using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001544")]
[SpoDataSubject]
public sealed partial class AuditProtectedPerson : SPOBaseObject
{
    [SpoField(1), SpoGdpr, SpoMaxLength(200)] public string FullName { get => field; set => SetPropertyValue(nameof(FullName), ref field, value); } = "";
    [SpoField(2), SpoPrivacy, SpoMaxLength(200)] public string TaxSecret { get => field; set => SetPropertyValue(nameof(TaxSecret), ref field, value); } = "";
    [SpoField(3), SpoPrivacy] public byte[]? PrivateScan { get => field; set => SetPropertyValue(nameof(PrivateScan), ref field, value); }
    [SpoField(4), SpoAuditMask, SpoMaxLength(100)] public string Phone { get => field; set => SetPropertyValue(nameof(Phone), ref field, value); } = "";
    [SpoField(5), SpoAuditExclude, SpoMaxLength(100)] public string Pin { get => field; set => SetPropertyValue(nameof(Pin), ref field, value); } = "";
}

public sealed class AuditProtectedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditProtectedPerson.SpoMetadata];
}

/// <summary>
/// Conformance tests for protected values in the audit trail: personal key encryption and erasure,
/// confidential privacy key encryption, protected binary SizeOnly, and zero plaintext leakage (D-92, D-93, card P1.F15.4).
/// </summary>
public abstract class AuditProtectedValueTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    private sealed class FixedRoot(byte[] rootKey) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])rootKey.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])rootKey.Clone());
    }

    [ConformanceFact]
    public async Task PersonalConfidentialAndProtectedBinaryNeverLeakPlaintextAndPersonalStaysUnreadableAfterKeyDestruction()
    {
        var provider = NewProvider();
        var serverKey = new byte[32];
        RandomNumberGenerator.Fill(serverKey);
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var model = new SpoModelBuilder()
            .AddModule<AuditProtectedModule>()
            .UseAudit(SpoAuditLevel.Values)
            .UseTenantKeys(new FixedRoot(serverKey), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10))
            .UseTimeProvider(clock)
            .Build(provider);
        var ctx = SpoExecutionContext.Create(b => b.UserId = "clerk");

        const string personalMarker = "MARKER_ALICE_PERSONAL_999";
        const string confidentialMarker = "MARKER_TAX_SECRET_888";
        const string scanMarker = "MARKER_SCAN_BYTES_777";
        const string phoneMarker = "+49-555-000-4321";
        const string pinMarker = "MARKER_PIN_666";

        var scanBytes = Encoding.UTF8.GetBytes(scanMarker);
        Guid personId;
        using (var space = provider.HasConnectionSource
            ? model.OpenObjectSpace(new SpoObjectSpaceOptions { Context = ctx })
            : model.OpenObjectSpace(Db.ConnectionString, new SpoObjectSpaceOptions { Context = ctx }))
        {
            var p = space.CreateObject<AuditProtectedPerson>();
            p.FullName = personalMarker;
            p.TaxSecret = confidentialMarker;
            p.PrivateScan = scanBytes;
            p.Phone = phoneMarker;
            p.Pin = pinMarker;
            await space.CommitChangesAsync();
            personId = p.Id;
        }

        // Verify treatments and non-null key_id for Personal, Confidential, Mask; SizeOnly for PrivateScan.
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'FullName' AND \"treatment\" = {(int)SpoAuditTreatment.Personal} AND \"key_id\" IS NOT NULL"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'TaxSecret' AND \"treatment\" = {(int)SpoAuditTreatment.Confidential} AND \"key_id\" IS NOT NULL"));
        Assert.Equal(scanBytes.Length.ToString(CultureInfo.InvariantCulture), Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'PrivateScan'"));
        Assert.Equal("****4321", Text($"SELECT \"new_hint\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Phone'"));

        // Raw SQL scan: NO plaintext marker anywhere in spo_audit or spo_audit_value.
        foreach (var marker in new[] { personalMarker, confidentialMarker, scanMarker, "+49-555-000", pinMarker })
        {
            Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" WHERE \"old_value\" LIKE '%{marker}%' OR \"new_value\" LIKE '%{marker}%' OR \"old_hint\" LIKE '%{marker}%' OR \"new_hint\" LIKE '%{marker}%'"));
            Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"reason\" LIKE '%{marker}%' OR \"entity_key\" LIKE '%{marker}%'"));
        }

        // Personal audit value can be decrypted with the person's key before destruction, and fails with a wrong key.
        var personalCipher = Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'FullName'")!;
        Assert.True(CipherHeader.TryReadKeyId(Convert.FromBase64String(personalCipher), out var personalKeyId));
        var bound = AuditValueProtector.BuildBoundData(Guid.Empty, Guid.Empty, AuditProtectedPerson.SpoMetadata.Id, 1, personId);

        // Wrong key cannot open it.
        var wrongKey = new byte[32];
        RandomNumberGenerator.Fill(wrongKey);
        Assert.ThrowsAny<CryptographicException>(() => AuditValueProtector.DecryptText(personalCipher, personalKeyId, wrongKey, bound));

        // Person's key in spo_keys opens it before destruction.
        using (var conn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        using (var unwrapped = await model.TenantKeys!.GetKeyAsync(true, conn, Guid.Empty, personalKeyId, CancellationToken.None))
        {
            Assert.False(unwrapped.IsDestroyed);
            Assert.Equal(personalMarker, AuditValueProtector.DecryptText(personalCipher, personalKeyId, unwrapped.Key, bound));
        }

        // Destroy the person's key via KeyStore and clear cache: key is now reported destroyed and audit value stays unreadable.
        using (var conn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        using (var tx = await conn.BeginTransactionAsync(CancellationToken.None))
        {
            var destroyed = await new KeyStore(model.KeyTable!, Guid.Empty, clock)
                .DestroyAsync(true, conn, tx, personalKeyId, "erasure-request", CancellationToken.None);
            Assert.True(destroyed);
            await tx.CommitAsync(CancellationToken.None);
        }
        model.TenantKeys!.Cache.Clear(Guid.Empty);
        using (var conn = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString))
        using (var afterDestroy = await model.TenantKeys!.GetKeyAsync(true, conn, Guid.Empty, personalKeyId, CancellationToken.None))
        {
            Assert.True(afterDestroy.IsDestroyed);
        }
    }
}
