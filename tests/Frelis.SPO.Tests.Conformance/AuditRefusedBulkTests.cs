using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A refused set statement leaves one <c>Denied</c> entry (D-92). A remote ObjectSpace has no set statements, so only the local fixtures run it.</summary>
public abstract class AuditRefusedBulkTests(ProviderFixture fixture) : AuditRefusalTests(fixture)
{
    private sealed class DenyBulk : ISpoWriteGate, ISpoBulkWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

        public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context) => SpoBulkGateResult.Deny("policy.bulk");
    }

    private static void Seed(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateObjectSpace();
        space.CreateObject<AuditSecureRecord>().Label = "kept";
        space.CommitChanges();
    }

    [ConformanceFact]
    public async Task ASetStatementAGateRefusesIsRecorded()
    {
        using var factory = Factory(o => o.UseWriteGate(new DenyBulk()));
        Seed(factory);
        using var space = factory.CreateObjectSpace();

        Assert.Equal("policy.bulk", Assert.Throws<SpoAccessDeniedException>(
            () => space.Query<AuditSecureRecord>().ExecuteUpdate(x => x.Set(r => r.Label, Refused))).ReasonCode);
        AssertDenied(1, "policy.bulk");
        Assert.Equal("policy.bulk", (await Assert.ThrowsAsync<SpoAccessDeniedException>(
            () => space.Query<AuditSecureRecord>().ExecuteDeleteAsync())).ReasonCode);
        AssertDenied(2, "policy.bulk");
        Assert.Equal("kept", space.Query<AuditSecureRecord>().Single().Label);
    }

    [ConformanceFact]
    public void ASetStatementOnAFieldTheUserMayNotWriteIsRecordedAlsoWhenTheBlockRollsBack()
    {
        using var factory = Factory(o => o.UseFieldAccess(new DenyProtectedText()));
        Seed(factory);
        using var space = factory.CreateObjectSpace();

        Assert.Throws<SpoAccessDeniedException>(() => space.ExecuteInTransaction(_ =>
            space.Query<AuditSecureRecord>().ExecuteUpdate(x => x.Set(r => r.ProtectedText, Refused))));

        AssertDenied(1, SpoAccessDeniedException.FieldNotGranted);
    }
}
