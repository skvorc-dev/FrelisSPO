using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f1720001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RetPolCustomer : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "billing.invoice", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ContractEndedAt))]
    public string TaxId { get => field; set => SetPropertyValue(nameof(TaxId), ref field, value); } = null!;

    [SpoField(2)]
    public DateOnly? ContractEndedAt { get => field; set => SetPropertyValue(nameof(ContractEndedAt), ref field, value); }
}

[SpoEntity("f1720001-0000-0000-0000-000000000002")]
[SpoDataSubject]
public sealed partial class RetPolSharedContact : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "shared.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)]
    public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = null!;
}

public sealed class RetentionPolicyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RetPolCustomer.SpoMetadata, RetPolSharedContact.SpoMetadata];
}

public sealed class RetentionPolicySharedOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RetPolSharedContact.SpoMetadata];
}

/// <summary>
/// Conformance tests for retention policy rows, subject state rows, and the policy API (D-94, card P1.F17.2).
/// </summary>
public abstract class RetentionPolicyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class FixedRoot(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(root);
    }

    private static byte[] TestRoot()
    {
        var b = new byte[32];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(i + 17);
        return b;
    }

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock, bool tenantMode = true, bool companyMode = true, bool audit = true, bool sharedOnly = false)
    {
        var builder = new SpoModelBuilder()
            .UseTimeProvider(clock);
        if (sharedOnly) builder.AddModule<RetentionPolicySharedOnlyModule>();
        else builder.AddModule<RetentionPolicyModule>();
        if (tenantMode) builder.UseTenantMode();
        if (companyMode) builder.UseCompanyMode();
        if (audit) builder.UseAudit(SpoAuditLevel.Changes);
        var definition = builder.Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(TestRoot()));
            }));
    }

    [ConformanceFact]
    public async Task PrecedenceValidityDatesAndRetiredFallbackWork()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        await factory.ActivateAsync();

        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var companyA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var companyB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        using var sys = factory.CreateSystemObjectSpace("policy-precedence", SpoTenantScope.ForTenant(tenantA));

        // Before any policy row: falls back to attribute default (P2Y, Contract).
        var before = await sys.PersonalData.Policies.GetEffectiveAsync(companyA, "billing.invoice", new DateOnly(2026, 5, 15));
        Assert.Equal(SpoRetentionPolicySource.AttributeDefault, before.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P2Y"), before.Retention);
        Assert.Equal(SpoLegalBasis.Contract, before.LegalBasis);
        Assert.Null(before.PolicyRow);

        // Append tenant default row valid from 2026-06-01 (P5Y).
        var tenantRow = await sys.PersonalData.Policies.SetAsync(
            null, "billing.invoice", SpoRetentionPeriod.Parse("P5Y"), SpoLegalBasis.LegalObligation,
            "Tax Act §147", new DateOnly(2026, 6, 1), "statutory default");
        Assert.Null(tenantRow.CompanyId);
        Assert.Equal(SpoRetentionPeriod.Parse("P5Y"), tenantRow.Retention);

        // Append company A override valid from 2026-07-01 (P10Y).
        var companyRow = sys.PersonalData.Policies.Set(
            companyA, "billing.invoice", SpoRetentionPeriod.Parse("P10Y"), SpoLegalBasis.LegalObligation,
            "Local Tax Act §10", new DateOnly(2026, 7, 1), "company A longer retention");
        Assert.Equal(companyA, companyRow.CompanyId);

        // On 2026-05-31: attribute default still wins.
        var may31 = sys.PersonalData.Policies.GetEffective(companyA, "billing.invoice", new DateOnly(2026, 5, 31));
        Assert.Equal(SpoRetentionPolicySource.AttributeDefault, may31.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P2Y"), may31.Retention);

        // On 2026-06-15: tenant default wins for both companies.
        var jun15 = await sys.PersonalData.Policies.GetEffectiveAsync(companyA, "billing.invoice", new DateOnly(2026, 6, 15));
        Assert.Equal(SpoRetentionPolicySource.TenantDefault, jun15.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P5Y"), jun15.Retention);
        Assert.Equal("Tax Act §147", jun15.LawReference);

        // On 2026-07-15: company A gets P10Y, company B gets tenant default P5Y.
        var julA = await sys.PersonalData.Policies.GetEffectiveAsync(companyA, "billing.invoice", new DateOnly(2026, 7, 15));
        var julB = await sys.PersonalData.Policies.GetEffectiveAsync(companyB, "billing.invoice", new DateOnly(2026, 7, 15));
        Assert.Equal(SpoRetentionPolicySource.Company, julA.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P10Y"), julA.Retention);
        Assert.Equal(SpoRetentionPolicySource.TenantDefault, julB.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P5Y"), julB.Retention);

        // Retire company A's policy from 2026-08-01 (retention = null): falls back to attribute default P2Y.
        await sys.PersonalData.Policies.SetAsync(
            companyA, "billing.invoice", null, null, null, new DateOnly(2026, 8, 1), "retire override");
        var augA = await sys.PersonalData.Policies.GetEffectiveAsync(companyA, "billing.invoice", new DateOnly(2026, 8, 1));
        Assert.Equal(SpoRetentionPolicySource.AttributeDefault, augA.Source);
        Assert.Equal(SpoRetentionPeriod.Parse("P2Y"), augA.Retention);

        var history = await sys.PersonalData.Policies.ListAsync();
        Assert.Equal(3, history.Count);
    }

    [ConformanceFact]
    public async Task AppendOnlyBackdateAuditAndCompanyModeEnforcement()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock, tenantMode: true, companyMode: false, audit: true, sharedOnly: true);
        await factory.ActivateAsync();

        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        using var sys = factory.CreateSystemObjectSpace("policy-append-only", SpoTenantScope.ForTenant(tenantA));

        // Company-specific row refused when company mode is off (SPO1480).
        var noCompany = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            sys.PersonalData.Policies.SetAsync(Guid.NewGuid(), "billing.invoice", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 7, 1), "reason"));
        Assert.Equal(SpoObjectSpaceException.RetentionCompanyModeRequired, noCompany.Code);

        // Insert a valid row.
        await sys.PersonalData.Policies.SetAsync(null, "billing.invoice", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 7, 1), "initial");

        // Duplicate (tenant, company, purpose, valid_from) is refused (SPO1478).
        var dup = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            sys.PersonalData.Policies.SetAsync(null, "billing.invoice", SpoRetentionPeriod.Parse("P4Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 7, 1), "overwrite"));
        Assert.Equal(SpoObjectSpaceException.RetentionPolicyExists, dup.Code);

        // Past ValidFrom without backdate is refused (SPO1479).
        var noBackdate = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            sys.PersonalData.Policies.SetAsync(null, "billing.invoice", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 1, 1), "past"));
        Assert.Equal(SpoObjectSpaceException.RetentionBackdateRequired, noBackdate.Code);

        // Past ValidFrom WITH backdate succeeds and writes PrivacyPolicyChanged audit entry.
        var backdated = await sys.PersonalData.Policies.SetAsync(
            null, "billing.invoice", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null,
            new DateOnly(2026, 1, 1), "retroactive law", backdate: "law took effect Jan 1");
        Assert.Equal("law took effect Jan 1", backdated.BackdateReason);

        var auditEntries = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyPolicyChanged).ToListAsync();
        Assert.Equal(2, auditEntries.Count);
        Assert.Contains(auditEntries, e => e.Reason is not null && e.Reason.Contains("law took effect Jan 1", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task CheckReportsAllFourFindings()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        await factory.ActivateAsync();

        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var companyA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var ctx = SpoExecutionContext.Create(b => { b.TenantId = tenantA; b.CurrentCompanyId = companyA; b.UserId = "dpo"; });

        // Seed a RetPolCustomer whose ContractEndedAt (RetentionFrom) is NULL.
        using (var userSpace = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var c = userSpace.CreateObject<RetPolCustomer>();
            c.TaxId = "TX-999";
            c.ContractEndedAt = null;
            await userSpace.CommitChangesAsync();
        }

        using var sys = factory.CreateSystemObjectSpace("policy-check", SpoTenantScope.ForTenant(tenantA));
        // Add an unused policy purpose, and a company policy for a shared (non-company-owned) purpose.
        await sys.PersonalData.Policies.SetAsync(null, "legacy.unused", SpoRetentionPeriod.Parse("P1Y"), SpoLegalBasis.Other, null, new DateOnly(2026, 6, 1), "old", backdate: "imported");
        await sys.PersonalData.Policies.SetAsync(companyA, "shared.contact", SpoRetentionPeriod.Parse("P2Y"), SpoLegalBasis.Consent, null, new DateOnly(2026, 6, 1), "misplaced", backdate: "imported");

        var report = await sys.PersonalData.Policies.CheckAsync();
        Assert.True(report.HasFindings);
        // 1. billing.invoice has no active policy row.
        Assert.Contains("billing.invoice", report.PurposesWithoutPolicies);
        // 2. legacy.unused is not declared on any field.
        Assert.Contains("legacy.unused", report.UnusedPolicyPurposes);
        // 3. shared.contact is only on RetPolSharedContact (not company-owned), yet has a company row.
        Assert.Contains(report.CompanyPoliciesForSharedPurposes, x => x.CompanyId == companyA && x.Purpose == "shared.contact");
        // 4. RetPolCustomer.TaxId has 1 row with NULL ContractEndedAt.
        Assert.Contains(report.NullRetentionFromRows, x => x.Field == nameof(RetPolCustomer.TaxId) && x.RetentionFromField == nameof(RetPolCustomer.ContractEndedAt) && x.NullRowCount == 1);
    }

    [ConformanceFact]
    public async Task TenantIsolationInjectionValidationAndNonSystemRefusal()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        await factory.ActivateAsync();

        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var tenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var companyA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        // 1. Non-system ObjectSpace is refused on every policy call (SPO1421).
        using (var normal = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => { b.TenantId = tenantA; b.CurrentCompanyId = companyA; }) }))
        {
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => normal.PersonalData.Policies.ListAsync())).Code);
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, Assert.Throws<SpoObjectSpaceException>(() => normal.PersonalData.Policies.List()).Code);
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => normal.PersonalData.Policies.CheckAsync())).Code);
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => normal.PersonalData.Policies.GetEffectiveAsync(null, "billing.invoice", new DateOnly(2026, 6, 15)))).Code);
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => normal.PersonalData.Policies.SetAsync(null, "billing.invoice", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 7, 1), "nope"))).Code);
        }

        // 2. Hostile text stays parameters; invalid purpose is refused (SPO1477); tenant isolation holds.
        using (var sysA = factory.CreateSystemObjectSpace("tenant-a", SpoTenantScope.ForTenant(tenantA)))
        {
            foreach (var bad in new[] { "", "bad purpose", "'; DROP TABLE spo_retention_policy; --", new string('a', 65) })
            {
                var err = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                    sysA.PersonalData.Policies.SetAsync(null, bad, SpoRetentionPeriod.Parse("P1Y"), SpoLegalBasis.Other, null, new DateOnly(2026, 7, 1), "r"));
                Assert.Equal(SpoObjectSpaceException.RetentionPurposeInvalid, err.Code);
            }

            var hostileLaw = "' OR 1=1 --; DROP TABLE spo_retention_policy;\r\n\t§42";
            var hostileReason = "'; DELETE FROM spo_retention_policy; --";
            var saved = await sysA.PersonalData.Policies.SetAsync(
                null, "billing.invoice", SpoRetentionPeriod.Parse("P7Y"), SpoLegalBasis.LegalObligation,
                hostileLaw, new DateOnly(2026, 7, 1), hostileReason);
            Assert.DoesNotContain('\r', saved.LawReference!);
            Assert.DoesNotContain('\n', saved.LawReference!);
            Assert.DoesNotContain('\t', saved.LawReference!);
            Assert.Contains("DROP TABLE", saved.LawReference!, StringComparison.Ordinal);
            Assert.Equal(hostileReason, saved.Reason);
        }

        // Tenant B sees ZERO rows from Tenant A.
        using (var sysB = factory.CreateSystemObjectSpace("tenant-b", SpoTenantScope.ForTenant(tenantB)))
        {
            Assert.Empty(await sysB.PersonalData.Policies.ListAsync());
            var effB = await sysB.PersonalData.Policies.GetEffectiveAsync(null, "billing.invoice", new DateOnly(2026, 7, 15));
            Assert.Equal(SpoRetentionPolicySource.AttributeDefault, effB.Source);
            Assert.Equal(SpoRetentionPeriod.Parse("P2Y"), effB.Retention);
        }

        // 3. SubjectStateStore tenant isolation, state_version counter, and lift restriction.
        var stateDef = new SpoModelBuilder().AddModule<RetentionPolicyModule>().UseTenantMode().UseCompanyMode().Define();
        var model = stateDef.Bind(NewProvider(), stateDef.Options with { TenantKeyProvider = new FixedRoot(TestRoot()) });
        using var conn = NewProvider().HasConnectionSource ? NewProvider().Open() : NewProvider().Open(Db.ConnectionString);
        Assert.Equal(0L, await SubjectStateStore.ReadStateVersionAsync(true, model, conn, tenantA, CancellationToken.None));
        Assert.Equal(0L, await SubjectStateStore.ReadStateVersionAsync(true, model, conn, tenantB, CancellationToken.None));

        var subjectId = Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
        using (var tx = await conn.BeginTransactionAsync(CancellationToken.None))
        {
            var version = await SubjectStateStore.LockVersionAsync(true, model, conn, tx, () => new SpoSavepoint(1, 1), tenantA,
                SpoLockMode.Exclusive, new SpoLockWait(TimeSpan.FromSeconds(10)), CancellationToken.None);
            var v1 = await SubjectStateStore.SetStateAsync(true, model, conn, tx, tenantA, companyA, RetPolCustomer.SpoMetadata.Id.Value,
                subjectId, SubjectStateKind.Restricted, version, clock.GetUtcNow().UtcDateTime, "dpo-a", "dispute", CancellationToken.None);
            Assert.Equal(1L, v1);
            await tx.CommitAsync(CancellationToken.None);
        }

        Assert.Equal(1L, await SubjectStateStore.ReadStateVersionAsync(true, model, conn, tenantA, CancellationToken.None));
        Assert.Equal(0L, await SubjectStateStore.ReadStateVersionAsync(true, model, conn, tenantB, CancellationToken.None));
        Assert.Equal(SubjectStateKind.Restricted, (await SubjectStateStore.ReadStateAsync(true, model, conn, tenantA, companyA, RetPolCustomer.SpoMetadata.Id.Value, subjectId, CancellationToken.None))?.State);
        Assert.Null(await SubjectStateStore.ReadStateAsync(true, model, conn, tenantB, companyA, RetPolCustomer.SpoMetadata.Id.Value, subjectId, CancellationToken.None));

        using (var tx = await conn.BeginTransactionAsync(CancellationToken.None))
        {
            var version = await SubjectStateStore.LockVersionAsync(true, model, conn, tx, () => new SpoSavepoint(1, 1), tenantA,
                SpoLockMode.Exclusive, new SpoLockWait(TimeSpan.FromSeconds(10)), CancellationToken.None);
            await SubjectStateStore.LiftRestrictionAsync(true, model, conn, tx, tenantA, companyA, RetPolCustomer.SpoMetadata.Id.Value,
                subjectId, version, clock.GetUtcNow().UtcDateTime, "dpo-a", CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }

        Assert.Equal(2L, await SubjectStateStore.ReadStateVersionAsync(true, model, conn, tenantA, CancellationToken.None));
        Assert.Null(await SubjectStateStore.ReadStateAsync(true, model, conn, tenantA, companyA, RetPolCustomer.SpoMetadata.Id.Value, subjectId, CancellationToken.None));
    }

    [ConformanceFact]
    public async Task PersonalDataStreamMigrationReplayMatchesCreateAndPassesCheckOnly()
    {
        var definition = new SpoModelBuilder()
            .AddModule<RetentionPolicyModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .Define();
        var migrateProvider = NewProvider();
        using (var migrateFactory = SpoDataLayers.Create(d => d.Default(
            definition,
            migrateProvider,
            migrateProvider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.SchemaMode = SpoSchemaMode.Migrate;
                o.UseTenantKeys(new FixedRoot(TestRoot()));
            })))
        {
            await migrateFactory.MigrateAsync();
        }

        var checkProvider = NewProvider();
        using var checkFactory = SpoDataLayers.Create(d => d.Default(
            definition,
            checkProvider,
            checkProvider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.SchemaMode = SpoSchemaMode.CheckOnly;
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(TestRoot()));
            }));
        await checkFactory.ActivateAsync();
        using var s = checkFactory.CreateSystemObjectSpace("check", SpoTenantScope.ForTenant(Guid.NewGuid()));
        Assert.Empty(s.Query<RetPolSharedContact>().ToList());
    }
}
