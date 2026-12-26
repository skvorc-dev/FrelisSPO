using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f1750001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RetCustomer : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "ret.contact", Retention = "P2Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ClosedOn), Searchable = true)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoField(2)]
    [SpoGdpr(Purpose = "ret.tax", Retention = "P5Y", LegalBasis = SpoLegalBasis.LegalObligation, RetentionFrom = nameof(ClosedOn), Retain = true)]
    public string? TaxNumber { get => field; set => SetPropertyValue(nameof(TaxNumber), ref field, value); }

    [SpoField(3)]
    [SpoGdpr(Purpose = "ret.noperiod", LegalBasis = SpoLegalBasis.Consent, RetentionFrom = nameof(ClosedOn))]
    public string? Notes { get => field; set => SetPropertyValue(nameof(Notes), ref field, value); }

    [SpoField(4)]
    public DateOnly? ClosedOn { get => field; set => SetPropertyValue(nameof(ClosedOn), ref field, value); }

    [SpoField(5)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class RetentionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RetCustomer.SpoMetadata];
}

/// <summary>
/// Conformance tests for retention search and explicit erase of expired data (D-94, card P1.F17.5).
/// </summary>
public abstract class RetentionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Set(DateTimeOffset value) => now = value;
    }

    private sealed class FixedRoot(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(root);
    }

    private sealed class AllowAllAuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static byte[] TestRoot()
    {
        var b = new byte[32];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(i + 71);
        return b;
    }

    private static SpoObjectSpaceOptions UserOptions(Guid tenant, Guid company) =>
        new() { Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = tenant; c.CurrentCompanyId = company; }) };

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock, Action? onBegin = null)
    {
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<RetentionModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();
        var provider = NewProvider();
        if (onBegin is not null)
            provider = provider is IMicrosecondTimestamps
                ? new CommitRetryTests.MicrosecondWriteFaultProvider(provider, onBegin)
                : new CommitRetryTests.WriteFaultProvider(provider, onBegin);
        return SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(TestRoot()));
                o.UseAuditAccess(new AllowAllAuditAccess());
            }));
    }

    [ConformanceFact]
    public async Task CompanySpecificPeriodsPolicyValidityDatesTenantIsolationAndStateFiltersWork()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        var company1 = Guid.CreateVersion7();
        var company2 = Guid.CreateVersion7();

        Guid c1OldId, c2OldId, nullFromId, erasedId, restrictedId, tenantBId;
        using (var s1 = factory.CreateObjectSpace(UserOptions(tenantA, company1)))
        {
            var c1Old = s1.CreateObject<RetCustomer>();
            c1Old.Email = "c1@example.com";
            c1Old.TaxNumber = "T-C1";
            c1Old.ClosedOn = new DateOnly(2024, 1, 1); // 2.4y ago
            c1Old.Label = "c1";

            var nullFrom = s1.CreateObject<RetCustomer>();
            nullFrom.Email = "null@example.com";
            nullFrom.ClosedOn = null; // never expires
            nullFrom.Label = "null-from";

            var erased = s1.CreateObject<RetCustomer>();
            erased.Email = "erased@example.com";
            erased.TaxNumber = "T-ERASED";
            erased.ClosedOn = new DateOnly(2020, 1, 1); // 6.4y ago -> both contact & retained tax expired, only retained tax should appear after erase
            erased.Label = "erased";

            var restricted = s1.CreateObject<RetCustomer>();
            restricted.Email = "restr@example.com";
            restricted.ClosedOn = new DateOnly(2023, 1, 1); // 3.4y ago
            restricted.Label = "restricted";

            await s1.CommitChangesAsync();
            c1OldId = c1Old.Id;
            nullFromId = nullFrom.Id;
            erasedId = erased.Id;
            restrictedId = restricted.Id;
        }

        using (var s2 = factory.CreateObjectSpace(UserOptions(tenantA, company2)))
        {
            var c2Old = s2.CreateObject<RetCustomer>();
            c2Old.Email = "c2@example.com";
            c2Old.ClosedOn = new DateOnly(2024, 1, 1); // 2.4y ago
            c2Old.Label = "c2";
            await s2.CommitChangesAsync();
            c2OldId = c2Old.Id;
        }

        using (var sb = factory.CreateObjectSpace(UserOptions(tenantB, company1)))
        {
            var tb = sb.CreateObject<RetCustomer>();
            tb.Email = "tb@example.com";
            tb.ClosedOn = new DateOnly(2020, 1, 1);
            tb.Label = "tenant-b";
            await sb.CommitChangesAsync();
            tenantBId = tb.Id;
        }

        using var sysA = factory.CreateSystemObjectSpace("ret-search", SpoTenantScope.ForTenant(tenantA));
        // Company 1: P1Y (expires 2024-01-01); Company 2: P3Y (2024-01-01 NOT expired on 2026-06-01), switching to P1Y on 2026-07-01.
        await sysA.PersonalData.Policies.SetAsync(company1, "ret.contact", SpoRetentionPeriod.Parse("P1Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 6, 1), "c1 short");
        await sysA.PersonalData.Policies.SetAsync(company2, "ret.contact", SpoRetentionPeriod.Parse("P3Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 6, 1), "c2 long");
        await sysA.PersonalData.Policies.SetAsync(company2, "ret.contact", SpoRetentionPeriod.Parse("P1Y"), SpoLegalBasis.Contract, null, new DateOnly(2026, 7, 1), "c2 shortened");

        await sysA.PersonalData.EraseSubjectAsync<RetCustomer>(new SpoKeyValue(erasedId), "gdpr-erase");
        await sysA.PersonalData.RestrictSubjectAsync<RetCustomer>(new SpoKeyValue(restrictedId), "gdpr-restrict");

        // On 2026-06-01:
        var june = await sysA.PersonalData.FindExpiredAsync();
        Assert.Equal(new DateOnly(2026, 6, 1), june.AsOfDate);
        Assert.Contains("ret.noperiod", june.PurposesWithoutPeriod);
        Assert.DoesNotContain(june.Items, i => i.Key.ValueAt(0)!.Equals(tenantBId)); // tenant isolation
        Assert.DoesNotContain(june.Items, i => i.Key.ValueAt(0)!.Equals(nullFromId)); // null retention-from never expires
        Assert.DoesNotContain(june.Items, i => i.Key.ValueAt(0)!.Equals(c2OldId)); // company 2 has P3Y on June 1
        Assert.Contains(june.Items, i => i.Key.ValueAt(0)!.Equals(c1OldId) && i.Purpose == "ret.contact" && !i.IsRestricted);
        Assert.Contains(june.Items, i => i.Key.ValueAt(0)!.Equals(restrictedId) && i.IsRestricted);
        // Erased person: non-retained ret.contact excluded; retained ret.tax still appears!
        Assert.DoesNotContain(june.Items, i => i.Key.ValueAt(0)!.Equals(erasedId) && i.Purpose == "ret.contact");
        Assert.Contains(june.Items, i => i.Key.ValueAt(0)!.Equals(erasedId) && i.Purpose == "ret.tax");

        // On 2026-07-02: company 2's P1Y policy is active, so c2Old now expires!
        var july = sysA.PersonalData.FindExpired(asOf: new DateOnly(2026, 7, 2));
        Assert.Contains(july.Items, i => i.Key.ValueAt(0)!.Equals(c2OldId) && i.Purpose == "ret.contact");
    }

    [ConformanceFact]
    public async Task EraseExpiredNullsFieldsAndHashesBumpsVersionAuditsSkipsStaleAndRestrictedAndKeepsKeys()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);

        Guid readyId, staleId, restrictedId, concurrentId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            RetCustomer Make(string email, string tax, string label)
            {
                var c = space.CreateObject<RetCustomer>();
                c.Email = email;
                c.TaxNumber = tax;
                c.ClosedOn = new DateOnly(2023, 1, 1); // expired under P2Y
                c.Label = label;
                return c;
            }
            readyId = Make("ready@example.com", "TAX-READY", "ready").Id;
            staleId = Make("stale@example.com", "TAX-STALE", "stale").Id;
            restrictedId = Make("restr@example.com", "TAX-RESTR", "restricted").Id;
            concurrentId = Make("conc@example.com", "TAX-CONC", "concurrent").Id;
            await space.CommitChangesAsync();
        }

        // Refused outside a system ObjectSpace (SPO1421).
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var e1 = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.PersonalData.FindExpiredAsync());
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, e1.Code);
            var e2 = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.PersonalData.EraseExpiredAsync([], "r"));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, e2.Code);
        }

        using var sys = factory.CreateSystemObjectSpace("ret-erase", SpoTenantScope.ForTenant(tenant));
        await sys.PersonalData.RestrictSubjectAsync<RetCustomer>(new SpoKeyValue(restrictedId), "hold");

        var report = await sys.PersonalData.FindExpiredAsync();
        var contactItems = report.Items.Where(i => i.Purpose == "ret.contact").ToList();
        Assert.Equal(4, contactItems.Count);

        // A report item cannot select the policy of another company for this row.
        var wrongCompany = contactItems.Single(i => i.Key.ValueAt(0)!.Equals(readyId)) with { CompanyId = Guid.CreateVersion7() };
        var wrongErase = await sys.PersonalData.EraseExpiredAsync([wrongCompany], "wrong-company-candidate");
        Assert.Equal(0, wrongErase.ErasedCount);
        Assert.Equal(1, wrongErase.SkippedChangedOrNoLongerExpired);

        // Load concurrentId BEFORE EraseExpiredAsync so it holds the old version.
        using var staleConcurrentSpace = factory.CreateObjectSpace(userOpts);
        var staleConcurrentObj = await staleConcurrentSpace.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(concurrentId));
        var oldVersion = staleConcurrentObj!.Version;

        // Update staleId AFTER FindExpiredAsync so its version moves ahead of the report.
        using (var updater = factory.CreateObjectSpace(userOpts))
        {
            var s = await updater.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(staleId));
            s!.Label = "updated-after-report";
            await updater.CommitChangesAsync();
        }

        // Erase in batches of 2.
        var eraseResult = await sys.PersonalData.EraseExpiredAsync(contactItems, "retention-sweep", batchSize: 2);
        Assert.Equal(2, eraseResult.ErasedCount); // readyId + concurrentId
        Assert.Equal(1, eraseResult.SkippedChangedOrNoLongerExpired); // staleId
        Assert.Equal(1, eraseResult.SkippedRestricted); // restrictedId
        Assert.Equal(2, eraseResult.SkippedItems.Count);

        // Concurrent save with the old version MUST fail with SpoConcurrencyException (not write plain value back!).
        staleConcurrentObj.Email = "conc-back@example.com";
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => staleConcurrentSpace.CommitChangesAsync());

        // Verify stored state: readyId & concurrentId have Email == null, search hash cleared, version incremented,
        // TaxNumber still readable (key NOT destroyed!), staleId & restrictedId untouched, 2 PrivacyRetentionErase audit entries.
        using (var check = factory.CreateObjectSpace(userOpts))
        {
            var ready = await check.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(readyId));
            Assert.Null(ready!.Email);
            Assert.Equal("TAX-READY", ready.TaxNumber); // key intact!
            Assert.Equal(oldVersion + 1, ready.Version);
            Assert.Empty(await check.Query<RetCustomer>().Where(c => c.Email == "ready@example.com").ToListAsync());

            var stale = await check.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(staleId));
            Assert.Equal("stale@example.com", stale!.Email);

            var restr = await check.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(restrictedId));
            Assert.Equal("restr@example.com", restr!.Email);

            var audits = await check.Audit.Query().ByKind(SpoAuditKind.PrivacyRetentionErase).ToListAsync();
            Assert.Equal(2, audits.Count);
            Assert.All(audits, a => { Assert.Equal("retention-sweep", a.Reason); Assert.Equal(company, a.CompanyId); });
        }

        // Clear TaxNumber on readyId too, then verify readyId appears in SubjectsWithNothingLeft!
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ready = await space.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(readyId));
            ready!.TaxNumber = null;
            await space.CommitChangesAsync();
        }
        var afterReport = await sys.PersonalData.FindExpiredAsync();
        Assert.Contains(afterReport.SubjectsWithNothingLeft, s => s.Entity == RetCustomer.SpoMetadata.ClrName && s.SubjectKey == readyId.ToString("D"));
    }

    [ConformanceTheory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task ARestrictionSetWhileTheEraseRunsIsHonored(int batchSize)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        Action? beforeTransaction = null;
        using var factory = CreateFactory(clock, () => beforeTransaction?.Invoke());
        using var other = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        using (var space = factory.CreateObjectSpace(UserOptions(tenant, company)))
        {
            foreach (var label in new[] { "first", "second" })
            {
                var c = space.CreateObject<RetCustomer>();
                c.Email = label + "@example.com";
                c.ClosedOn = new DateOnly(2023, 1, 1);
                c.Label = label;
            }
            await space.CommitChangesAsync();
        }

        using var sys = factory.CreateSystemObjectSpace("ret-erase", SpoTenantScope.ForTenant(tenant));
        var items = (await sys.PersonalData.FindExpiredAsync()).Items.Where(i => i.Purpose == "ret.contact").ToList();
        Assert.Equal(2, items.Count);
        // Restrict the person of the last item from another data layer, right before the transaction that would erase it.
        var held = (Guid)items[1].Key.ValueAt(0)!;
        var transactions = 0;
        beforeTransaction = () =>
        {
            if (++transactions != (batchSize == 1 ? 2 : 1))
                return;
            using var restricting = other.CreateSystemObjectSpace("hold", SpoTenantScope.ForTenant(tenant));
            restricting.PersonalData.RestrictSubject<RetCustomer>(new SpoKeyValue(held), "hold");
        };

        var result = await sys.PersonalData.EraseExpiredAsync(items, "retention-sweep", batchSize);

        Assert.Equal(1, result.ErasedCount);
        Assert.Equal(1, result.SkippedRestricted);
        using var check = factory.CreateObjectSpace(UserOptions(tenant, company));
        Assert.NotNull((await check.GetObjectByKeyAsync<RetCustomer>(new SpoKeyValue(held)))!.Email);
    }
}
