using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A refused save leaves one <c>Denied</c> entry, locally and when the middle tier refuses it in front of the save (D-92).</summary>
public abstract class AuditRefusedWriteTests(ProviderFixture fixture) : AuditRefusalTests(fixture)
{
    [ConformanceFact]
    public async Task AFieldTheUserMayNotWriteIsRecordedOnceForEachRefusedSave()
    {
        using var factory = Factory(o => o.UseFieldAccess(new DenyProtectedText()));
        using var space = factory.CreateObjectSpace();
        var record = space.CreateObject<AuditSecureRecord>();
        record.ProtectedText = Refused;

        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, Assert.Throws<SpoAccessDeniedException>(space.CommitChanges).ReasonCode);
        AssertDenied(1, SpoAccessDeniedException.FieldNotGranted);
        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, (await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync())).ReasonCode);
        AssertDenied(2, SpoAccessDeniedException.FieldNotGranted);
    }
}
