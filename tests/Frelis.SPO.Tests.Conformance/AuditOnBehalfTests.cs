using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001565")]
[SpoAudit(SpoAuditLevel.Changes)]
public sealed partial class AuditOnBehalfItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AuditOnBehalfModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditOnBehalfItem.SpoMetadata];
}

/// <summary>
/// Conformance tests for acting on behalf (fail closed without ISpoAuditAccess or Impersonate permission),
/// causation sanitization/truncation, and CaptureClientInfo opt-in (D-92, card P1.F15.6).
/// </summary>
public abstract class AuditOnBehalfTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class TestAuditAccess(bool allowImpersonate) : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission == SpoAuditPermission.Impersonate && allowImpersonate);
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task OnBehalfFailsClosedWithoutAccessOrPermissionAndRecordsBothActorsWhenAllowed()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditOnBehalfModule>()
            .UseAudit(SpoAuditLevel.Changes, o => o.CaptureClientInfo(true).NoSeals())
            .Define();

        var targetUserId = Guid.CreateVersion7();
        var impersonatingCtx = SpoExecutionContext.Create(b =>
        {
            b.UserId = "support-agent";
            b.WithOnBehalf("customer-bob", targetUserId);
            b.WithCausation("import\r\n\0-job-" + new string('z', 250));
            b.SetItem(AuditEntryBuilder.ClientInfoItemKey, "10.0.0.42");
        });

        // 1. No ISpoAuditAccess registered -> fails closed with SPO1382, nothing written.
        using (var noAccessFactory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await noAccessFactory.ActivateAsync();
            using var space = noAccessFactory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = impersonatingCtx });
            var item = space.CreateObject<AuditOnBehalfItem>();
            item.Name = "Blocked1";
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoObjectSpaceException.AuditImpersonationNotAllowed, ex.Code);
        }
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));

        // 2. ISpoAuditAccess registered but denies Impersonate -> fails closed with SPO1382, nothing written.
        using (var deniedFactory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.UseAuditAccess(new TestAuditAccess(allowImpersonate: false)))))
        {
            await deniedFactory.ActivateAsync();
            using var space = deniedFactory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = impersonatingCtx });
            var item = space.CreateObject<AuditOnBehalfItem>();
            item.Name = "Blocked2";
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoObjectSpaceException.AuditImpersonationNotAllowed, ex.Code);
        }
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));

        // 3. ISpoAuditAccess grants Impersonate -> actor is still support-agent, on_behalf is customer-bob, causation is cleaned & capped, client_info captured.
        using (var allowedFactory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.UseAuditAccess(new TestAuditAccess(allowImpersonate: true)))))
        {
            await allowedFactory.ActivateAsync();
            using var space = allowedFactory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = impersonatingCtx });
            var item = space.CreateObject<AuditOnBehalfItem>();
            item.Name = "Allowed";
            await space.CommitChangesAsync();
        }

        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
        Assert.Equal("support-agent", Text($"SELECT \"actor\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
        Assert.Equal("customer-bob", Text($"SELECT \"on_behalf\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
        Assert.Equal("10.0.0.42", Text($"SELECT \"client_info\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
        var causation = Text($"SELECT \"causation_id\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}");
        Assert.NotNull(causation);
        Assert.Equal(AuditTables.CorrelationLength, causation!.Length);
        Assert.StartsWith("import-job-", causation, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", causation, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", causation, StringComparison.Ordinal);
    }
}
