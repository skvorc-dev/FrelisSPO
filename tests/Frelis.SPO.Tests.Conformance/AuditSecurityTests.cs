using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001551")]
[SpoAudit(SpoAuditLevel.Security)]
public sealed partial class AuditSecureRecord : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(200)] public string ProtectedText { get => field; set => SetPropertyValue(nameof(ProtectedText), ref field, value); } = "";
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001552")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditValuesOnlyRecord : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class AuditSecurityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditSecureRecord.SpoMetadata,
        AuditValuesOnlyRecord.SpoMetadata,
    ];
}

/// <summary>
/// Conformance tests for level Security: denied saves (write gate and field access) outside and inside transaction blocks,
/// no refused values recorded, level gating, and resilience when the audit write fails (D-92, card P1.F15.5).
/// </summary>
public abstract class AuditSecurityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class DenyLabelGate : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
        {
            if (change.Object is AuditSecureRecord r && r.Label.StartsWith("FORBIDDEN", StringComparison.Ordinal))
                return SpoGateResult.Deny("policy.forbidden-label");
            if (change.Object is AuditValuesOnlyRecord v && v.Label.StartsWith("FORBIDDEN", StringComparison.Ordinal))
                return SpoGateResult.Deny("policy.forbidden-values-only");
            return SpoGateResult.Allow;
        }
    }

    private sealed class DenyProtectedField : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation != SpoOperation.Read && field.ClrName == nameof(AuditSecureRecord.ProtectedText) && context.UserId == "restricted"
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private sealed class ErrorTrace : ISpoTrace
    {
        public List<Type> Errors { get; } = [];
        public bool IsActive => true;
        public void CommandStart(SpoTraceCommand command) { }
        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) => Errors.Add(exception);
        public void Message(SpoTraceEvent id, string message) { }
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    private sealed class CompanyRecordWriteGate : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            change.Object is CompanyReadRecord { Code: "needs approval" }
                ? SpoGateResult.Deny("policy.approval-required")
                : SpoGateResult.Allow;
    }

    [ConformanceFact]
    public async Task ARefusedWriteUsesTheCompanyOfTheRowThatNeedsApproval()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyReadAuditModule>().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Security, o => o.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o => o.UseWriteGate(new CompanyRecordWriteGate())));
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        ISpoObjectSpace Open(Guid current, Guid? alsoActive = null) => factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.CurrentCompanyId = current;
                b.UserId = "editor";
                if (alsoActive is { } other)
                    b.ActiveCompanyIds.Add(other);
            }),
        });

        Guid firstId;
        Guid secondId;
        using (var seed = Open(first))
        {
            var row = seed.CreateObject<CompanyReadRecord>();
            row.Code = "first";
            await seed.CommitChangesAsync();
            firstId = row.Id;
        }
        using (var seed = Open(second))
        {
            var row = seed.CreateObject<CompanyReadRecord>();
            row.Code = "second";
            await seed.CommitChangesAsync();
            secondId = row.Id;
        }
        using (var edit = Open(first, second))
        {
            (await edit.GetObjectByKeyAsync<CompanyReadRecord>(firstId))!.Code = "approved";
            (await edit.GetObjectByKeyAsync<CompanyReadRecord>(secondId))!.Code = "needs approval";
            var refused = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => edit.CommitChangesAsync());
            Assert.Equal("policy.approval-required", refused.ReasonCode);
        }

        Assert.Equal(1L, Count($"""
            SELECT COUNT(*) FROM "{AuditTables.AuditName}"
            WHERE "kind" = {(int)SpoAuditKind.Denied}
              AND "company_id" = {Db.GuidLiteral(second)} AND "reason" = 'policy.approval-required'
            """));
    }

    private sealed class AllowAuditReads : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission == SpoAuditPermission.Read);
    }

    [ConformanceFact]
    public async Task ACompanyDenialWithoutRowScopeIsVisibleToSystemAuditOnly()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyReadAuditModule>().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Security, o => o.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseAuditAccess(new AllowAuditReads());
            }));
        var model = definition.Bind(provider);
        await factory.ActivateAsync();
        var company = Guid.CreateVersion7();
        var context = SpoExecutionContext.Create(b =>
        {
            b.UserId = "editor";
            b.CurrentCompanyId = company;
        });
        var metadata = CompanyReadRecord.SpoMetadata;
        using (var connection = Db.OpenConnection(provider))
        {
            var unknown = new AuditWriter.SecurityEvent(SpoAuditKind.Denied, metadata.Id.Value, metadata.ClrName,
                null, null, "policy.scope-unknown", null);
            var known = unknown with { CompanyId = company, ReasonCode = "policy.scope-known" };
            await AuditWriter.WriteSecurityEventAsync(true, model, connection, context, null, unknown);
            await AuditWriter.WriteSecurityEventAsync(true, model, connection, context, null, known);
        }

        using var system = factory.CreateSystemObjectSpace("administrative audit");
        Assert.Equal(2, (await system.Audit.Query().ByKind(SpoAuditKind.Denied).ToListAsync()).Count);
        using var scoped = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        var visible = Assert.Single(await scoped.Audit.Query().ByKind(SpoAuditKind.Denied).ToListAsync());
        Assert.Equal(company, visible.CompanyId);
    }

    private sealed class DenyCompanyRecordCode : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == CompanyReadRecord.SpoMetadata.Id && field.ClrName == nameof(CompanyReadRecord.Code) && operation != SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public async Task ARefusedNewRowRecordsItsDefaultCompany()
    {
        var definition = new SpoModelBuilder().AddModule<CompanyReadAuditModule>().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Security, o => o.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseFieldAccess(new DenyCompanyRecordCode());
            }));
        var company = Guid.CreateVersion7();
        var context = SpoExecutionContext.Create(b =>
        {
            b.UserId = "editor";
            b.CurrentCompanyId = company;
        });

        using (var edit = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context }))
        {
            edit.CreateObject<CompanyReadRecord>().Code = "draft";
            var refused = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => edit.CommitChangesAsync());
            Assert.Equal(SpoAccessDeniedException.FieldNotGranted, refused.ReasonCode);
        }

        using var system = factory.CreateSystemObjectSpace("administrative audit");
        var entry = Assert.Single(await system.Audit.Query().ByKind(SpoAuditKind.Denied).ToListAsync());
        Assert.Equal(company, entry.CompanyId);
    }

    private sealed class NumberAuditFieldAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == VtCustomer.SpoMetadata.Id && field.ClrName.StartsWith("ShipTo.", StringComparison.Ordinal)
                && operation == SpoOperation.Read && context.UserId == "limited"
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceTheory]
    [InlineData("reader", "number series advanced")]
    [InlineData("limited", "[denied]")]
    public async Task NumberAuditReasonsUseTheGrantsOfComplexMembers(string user, string expectedReason)
    {
        var definition = new SpoModelBuilder().AddModule<ValueTypeModule>()
            .UseAudit(SpoAuditLevel.Changes, o => o.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o =>
            {
                o.UseAuditAccess(new AllowAuditReads());
                o.UseFieldAccess(new NumberAuditFieldAccess());
            }));
        var context = SpoExecutionContext.Create(b => b.UserId = user);
        var model = definition.Bind(provider);
        await factory.ActivateAsync();
        var metadata = VtCustomer.SpoMetadata;
        using (var connection = Db.OpenConnection(provider))
            await AuditWriter.WriteAdminEntryAsync(true, model, connection, null, context, null, SpoAuditKind.NumberAdministration,
                metadata.Id.Value, metadata.ClrName, null, "number series advanced", default);

        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        var entry = Assert.Single(await space.Audit.Query().ByKind(SpoAuditKind.NumberAdministration).ToListAsync());
        Assert.Equal(expectedReason, entry.Reason);
    }

    [ConformanceFact]
    public async Task DeniedSaveByGateAndFieldAccessWritesEntryOutsideRollbackAndInsideTransactionBlocks()
    {
        var provider = NewProvider();
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder()
            .AddModule<AuditSecurityModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals())
            .UseTimeProvider(clock)
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.UseWriteGate(new DenyLabelGate());
                o.UseFieldAccess(new DenyProtectedField());
            }));
        await factory.ActivateAsync();

        var normalCtx = SpoExecutionContext.Create(b => b.UserId = "alice");
        var restrictedCtx = SpoExecutionContext.Create(b => b.UserId = "restricted");

        // 1. Standalone denied save by write gate: row not written, 1 AccessDenied entry with reason code, 0 value rows, no refused value leaked.
        const string refusedSecret = "REFUSED_SECRET_VALUE_XYZ";
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = normalCtx }))
        {
            var rec = space.CreateObject<AuditSecureRecord>();
            rec.Label = "FORBIDDEN-1";
            rec.ProtectedText = refusedSecret;
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("policy.forbidden-label", ex.ReasonCode);
        }

        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));
        Assert.Equal("policy.forbidden-label", Text($"SELECT MIN(\"reason\") FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\""));
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"reason\" LIKE '%{refusedSecret}%'"));
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"entry_hash\" IS NULL"));

        // 2. Denied save by field access writes 1 more AccessDenied entry (spo.field-not-granted).
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = restrictedCtx }))
        {
            var rec = space.CreateObject<AuditSecureRecord>();
            rec.Label = "ALLOWED";
            rec.ProtectedText = refusedSecret;
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoAccessDeniedException.FieldNotGranted, ex.ReasonCode);
        }
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));

        // 3. Class at level Values (below Security) writes 0 AccessDenied entries when denied.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = normalCtx }))
        {
            var v = space.CreateObject<AuditValuesOnlyRecord>();
            v.Label = "FORBIDDEN-VALUES";
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));

        // 4. Inside a TransactionBlock that ROLLS BACK: AccessDenied entry is still written after the block ends.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = normalCtx }))
        {
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                var rec = space.CreateObject<AuditSecureRecord>();
                rec.Label = "FORBIDDEN-BLOCK-ROLLBACK";
                await space.CommitChangesAsync();
            }));
        }
        Assert.Equal(3L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));

        // 5. Inside a TransactionBlock that COMMITS (catches the inner denial, commits a valid row): both the Create and AccessDenied entries exist.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = normalCtx }))
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                var bad = space.CreateObject<AuditSecureRecord>();
                bad.Label = "FORBIDDEN-BLOCK-COMMIT";
                await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
                space.Delete(bad);

                var ok = space.CreateObject<AuditSecureRecord>();
                ok.Label = "OK-IN-BLOCK";
                await space.CommitChangesAsync();
            });
        }
        Assert.Equal(4L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Denied}"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
    }

    [ConformanceFact]
    public async Task FailingSecurityAuditWriteDoesNotReplaceOriginalAccessDeniedException()
    {
        var provider = NewProvider();
        var trace = new ErrorTrace();
        var definition = new SpoModelBuilder()
            .AddModule<AuditSecurityModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals())
            .UseTrace(trace)
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.UseWriteGate(new DenyLabelGate())));
        await factory.ActivateAsync();

        // Simulate audit table write failure by dropping spo_audit before the denied save.
        Db.Execute($"DROP TABLE \"{AuditTables.AuditName}\"");

        var ctx = SpoExecutionContext.Create(b => b.UserId = "alice");
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var rec = space.CreateObject<AuditSecureRecord>();
            rec.Label = "FORBIDDEN-NO-TABLE";
            // Original SpoAccessDeniedException must still be thrown to the caller, not a database error.
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("policy.forbidden-label", ex.ReasonCode);
        }

        Assert.NotEmpty(trace.Errors);
    }
}
