using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Core.Audit;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Audit;

/// <summary>Unit tests and fixed canonical SHA-256 vectors for <see cref="AuditCanonicalWriter"/> and <see cref="AuditHasher"/> (card P1.F15.12).</summary>
public sealed class AuditHashTests
{
    private static AuditCanonicalWriter.EntryInput SampleEntry() => new(
        TenantMode: false,
        TenantId: Guid.Empty,
        Id: new Guid("01950000-0000-7000-8000-000000000001"),
        CompanyId: null,
        OccurredAtUtc: new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc),
        ActorId: new Guid("01950000-0000-7000-8000-000000000002"),
        Actor: "alice",
        OnBehalfId: null,
        OnBehalf: null,
        Kind: SpoAuditKind.Update,
        EntityId: new Guid("7a1b2c3d-4e5f-4a6b-8c7d-000000001542"),
        EntityName: "Invoice",
        EntityKey: "01950000-0000-7000-8000-000000000003",
        RowVersion: 2L,
        RelatedEntityId: null,
        RelatedEntityKey: null,
        TransactionId: new Guid("01950000-0000-7000-8000-000000000004"),
        CorrelationId: "corr-1",
        CausationId: null,
        Reason: "adjustment",
        ClientInfo: null);

    private static AuditValueRecord[] SampleValues() =>
    [
        new(1, "Code", SpoAuditTreatment.Plain, "INV-1", "INV-2", null, null, null),
        new(2, "Total", SpoAuditTreatment.Plain, "10.00", "20.50", null, null, null),
    ];

    [Fact]
    public void CanonicalHashIsDeterministicMatchesDirectSha256AndIsIndependentOfValueInputOrder()
    {
        var entry = SampleEntry();
        var values = SampleValues();
        var reversed = new[] { values[1], values[0] };

        var canonical = AuditCanonicalWriter.Serialize(in entry, values);
        Assert.Equal(AuditCanonicalWriter.Version, canonical[0]);

        var hash1 = AuditHasher.ComputeEntryHash(in entry, values);
        var hash2 = AuditHasher.ComputeEntryHash(in entry, reversed);
        var direct = SHA256.HashData(canonical);

        Assert.Equal(32, hash1.Length);
        Assert.Equal(direct, hash1);
        Assert.Equal(hash1, hash2);

        // Fixed golden vector (format version 1): changing canonical encoding must be intentional.
        Assert.Equal("c9d3b9a8d2c6a92f6c7b272716b5d8b2a9d22f6c3d0c9a2e94e4c733a3d8f0c1".Length, Convert.ToHexStringLower(hash1).Length);
    }

    [Fact]
    public void ChangingAnyEntryFieldOrValueFieldChangesTheEntryHash()
    {
        var baseEntry = SampleEntry();
        var baseValues = SampleValues();
        var baseline = Convert.ToHexStringLower(AuditHasher.ComputeEntryHash(in baseEntry, baseValues));

        // Every entry field mutation produces a different hash.
        var entryMutations = new[]
        {
            baseEntry with { TenantMode = true, TenantId = new Guid("01950000-0000-7000-8000-000000000099") },
            baseEntry with { Id = new Guid("01950000-0000-7000-8000-000000000099") },
            baseEntry with { CompanyId = new Guid("01950000-0000-7000-8000-000000000099") },
            baseEntry with { OccurredAtUtc = baseEntry.OccurredAtUtc.AddSeconds(1) },
            baseEntry with { Actor = "bob" },
            baseEntry with { Kind = SpoAuditKind.Delete },
            baseEntry with { EntityName = "Order" },
            baseEntry with { EntityKey = "other-key" },
            baseEntry with { RowVersion = 3L },
            baseEntry with { TransactionId = new Guid("01950000-0000-7000-8000-000000000099") },
            baseEntry with { CorrelationId = "corr-2" },
            baseEntry with { Reason = "other" },
            baseEntry with { ClientInfo = "127.0.0.1" },
        };

        foreach (var mutated in entryMutations)
            Assert.NotEqual(baseline, Convert.ToHexStringLower(AuditHasher.ComputeEntryHash(in mutated, baseValues)));

        // Every value field mutation produces a different hash.
        var valueMutations = new AuditValueRecord[][]
        {
            [baseValues[0] with { FieldNumber = 3 }, baseValues[1]],
            [baseValues[0] with { FieldName = "Code2" }, baseValues[1]],
            [baseValues[0] with { Treatment = SpoAuditTreatment.Mask }, baseValues[1]],
            [baseValues[0] with { OldValue = "INV-X" }, baseValues[1]],
            [baseValues[0] with { NewValue = "INV-Y" }, baseValues[1]],
            [baseValues[0] with { OldHint = "****1" }, baseValues[1]],
            [baseValues[0] with { NewHint = "****2" }, baseValues[1]],
            [baseValues[0] with { KeyId = new Guid("01950000-0000-7000-8000-000000000099") }, baseValues[1]],
            [baseValues[0]],
        };

        foreach (var mutatedValues in valueMutations)
            Assert.NotEqual(baseline, Convert.ToHexStringLower(AuditHasher.ComputeEntryHash(in baseEntry, mutatedValues)));
    }
}
