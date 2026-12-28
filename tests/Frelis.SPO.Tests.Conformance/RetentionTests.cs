using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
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

[SpoEntity("019ba950-6e17-78cd-90c7-b3592546589b"), SpoCompanyOwned]
public sealed partial class RetSharedRecord : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RetSharedRecord-FirstPerson")]
    public partial RetCustomer? FirstPerson { get; set; }

    [SpoField(2), SpoAssociation("RetSharedRecord-SecondPerson")]
    public partial RetCustomer? SecondPerson { get; set; }

    [SpoField(3)]
    public DateOnly ClosedOn { get => field; set => SetPropertyValue(nameof(ClosedOn), ref field, value); }

    [SpoField(4), SpoGdpr(Purpose = "ret.shared", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ClosedOn), SubjectVia = nameof(FirstPerson))]
    public string? FirstValue { get => field; set => SetPropertyValue(nameof(FirstValue), ref field, value); }

    [SpoField(5), SpoGdpr(Purpose = "ret.shared", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ClosedOn), SubjectVia = nameof(SecondPerson))]
    public string? SecondValue { get => field; set => SetPropertyValue(nameof(SecondValue), ref field, value); }

    [SpoField(6), SpoGdpr(Purpose = "ret.shared", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ClosedOn), SubjectVia = nameof(SecondPerson), Retain = true)]
    public string? SecondRetainedValue { get => field; set => SetPropertyValue(nameof(SecondRetainedValue), ref field, value); }
}

public sealed class RetentionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RetCustomer.SpoMetadata, RetSharedRecord.SpoMetadata];
}

[SpoEntity("019b5c00-0006-7000-8000-000000000006")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RetFileCustomer : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "retfile.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, RetentionFrom = nameof(ClosedOn))]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoField(2), SpoAssociation("RetFileCustomer-IdScan"), SpoGdpr]
    public partial SpoFile? IdScan { get; set; }

    [SpoField(3)]
    public DateOnly? ClosedOn { get => field; set => SetPropertyValue(nameof(ClosedOn), ref field, value); }
}

[SpoEntity("019b5c00-0007-7000-8000-000000000007")]
[SpoCompanyOwned]
public sealed partial class RetExcludedChild : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RetFileCustomer-ExcludedChildren")]
    public partial RetFileCustomer? Customer { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "retfile.internal", Retention = "P1Y", LegalBasis = SpoLegalBasis.LegalObligation, ExportExclude = true)]
    public string? InternalTag { get => field; set => SetPropertyValue(nameof(InternalTag), ref field, value); }
}

[SpoEntity("019b5c00-0008-7000-8000-000000000008")]
[SpoCompanyOwned]
public sealed partial class RetFileChild : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RetFileCustomer-FileChildren")]
    public partial RetFileCustomer? Customer { get; set; }

    [SpoField(2), SpoAssociation("RetFileChild-Attachment"), SpoGdpr]
    public partial SpoFile? Attachment { get; set; }
}

public sealed class RetentionFilesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        RetFileCustomer.SpoMetadata,
        RetExcludedChild.SpoMetadata,
        RetFileChild.SpoMetadata,
    ];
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

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock, Action? onBegin = null, ISpoTrace? trace = null)
    {
        var builder = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<RetentionModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals());
        if (trace is not null)
            builder.UseTrace(trace);
        var definition = builder.Define();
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

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetentionOrdersEachBatchWithAConcurrentRestriction(bool beforeGuard)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var sqlite = NewProvider().Name == "SQLite";
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        using var starting = new ManualResetEventSlim();
        using var other = CreateFactory(clock, starting.Set);
        await using var restricting = other.CreateSystemObjectSpace("hold", SpoTenantScope.ForTenant(tenant));
        var personId = Guid.Empty;
        Task<bool>? restriction = null;
        var trace = new AfterRestrictionSnapshot(beforeGuard, hasGuard =>
        {
            bool Restrict() => restricting.PersonalData.RestrictSubject<RetCustomer>(new SpoKeyValue(personId), "hold");
            var waitsForWriter = sqlite || hasGuard;
            restriction = waitsForWriter ? Task.Run(Restrict) : Task.FromResult(Restrict());
            if (waitsForWriter && !starting.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The restricting connection did not reach its transaction.");
        });
        using var factory = CreateFactory(clock, trace: trace);
        var options = UserOptions(tenant, company);
        await using (var seed = factory.CreateObjectSpace(options))
        {
            var person = seed.CreateObject<RetCustomer>();
            person.Email = "expired@example.test";
            person.ClosedOn = new DateOnly(2023, 1, 1);
            await seed.CommitChangesAsync();
            personId = person.Id;
        }
        Assert.NotNull(await restricting.GetObjectByKeyAsync<RetCustomer>(personId));
        await using var system = factory.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(tenant));
        var items = (await system.PersonalData.FindExpiredAsync()).Items.Where(item => item.Purpose == "ret.contact").ToList();
        Assert.Single(items);
        starting.Reset();
        trace.IsActive = true;

        SpoRetentionEraseResult result;
        try
        {
            result = await system.PersonalData.EraseExpiredAsync(items, "retention sweep");
        }
        finally
        {
            if (restriction is not null)
                await restriction.WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.True(trace.Observed);
        Assert.Null(trace.Failure);
        Assert.True(await Assert.IsAssignableFrom<Task<bool>>(restriction));
        Assert.Equal(!sqlite, trace.GuardObserved);
        var restrictionWins = !sqlite && beforeGuard;
        Assert.Equal(restrictionWins ? 0 : 1, result.ErasedCount);
        Assert.Equal(restrictionWins ? 1 : 0, result.SkippedRestricted);
        await using var inspect = factory.CreateObjectSpace(options);
        Assert.Equal(restrictionWins ? "expired@example.test" : null, (await inspect.GetObjectByKeyAsync<RetCustomer>(personId))!.Email);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetentionUsesEachFieldsSubjectWhenTwoPeopleShareARow(bool useAsync)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        using var seed = factory.CreateObjectSpace(UserOptions(tenant, company));
        var first = seed.CreateObject<RetCustomer>();
        var second = seed.CreateObject<RetCustomer>();
        var row = seed.CreateObject<RetSharedRecord>();
        (row.FirstPerson, row.SecondPerson) = (first, second);
        row.ClosedOn = new DateOnly(2024, 6, 15);
        (row.FirstValue, row.SecondValue, row.SecondRetainedValue) = ("first", "second", "retained");
        seed.CommitChanges();

        using var system = factory.CreateSystemObjectSpace("test retention report", SpoTenantScope.ForTenant(tenant));
        system.PersonalData.RestrictSubject<RetCustomer>(new SpoKeyValue(first.Id), "hold");
        system.PersonalData.EraseSubject<RetCustomer>(new SpoKeyValue(second.Id), "erase second subject");
        var report = useAsync ? await system.PersonalData.FindExpiredAsync() : system.PersonalData.FindExpired();
        var items = report.Items.Where(item => item.Key.ValueAt(0)!.Equals(row.Id)).ToArray();

        Assert.Equal(2, items.Length);
        var restricted = Assert.Single(items, item => item.IsRestricted);
        Assert.Equal(first.Id.ToString("D"), restricted.SubjectKey);
        Assert.Equal([nameof(RetSharedRecord.FirstValue)], restricted.Fields);
        var retained = Assert.Single(items, item => !item.IsRestricted);
        Assert.Equal(second.Id.ToString("D"), retained.SubjectKey);
        Assert.Equal([nameof(RetSharedRecord.SecondRetainedValue)], retained.Fields);

        var result = useAsync
            ? await system.PersonalData.EraseExpiredAsync(items, "expired retention")
            : system.PersonalData.EraseExpired(items, "expired retention");
        Assert.Equal(1, result.SkippedRestricted);
        using var read = factory.CreateObjectSpace(UserOptions(tenant, company));
        var reloaded = read.GetObjectByKey<RetSharedRecord>(row.Id)!;
        Assert.Equal("first", reloaded.FirstValue);
        Assert.Null(reloaded.SecondRetainedValue);
    }

    [ConformanceTheory]
    [InlineData(100, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task RetentionContinuesAfterItsOwnUpdateAndStillDetectsAnIndependentWrite(int batchSize, bool independentWrite)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        Action? beforeTransaction = null;
        using var factory = CreateFactory(clock, () => beforeTransaction?.Invoke());
        using var other = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var user = UserOptions(tenant, company);
        Guid rowId;
        using (var seed = factory.CreateObjectSpace(user))
        {
            var row = seed.CreateObject<RetSharedRecord>();
            row.FirstPerson = seed.CreateObject<RetCustomer>();
            row.SecondPerson = seed.CreateObject<RetCustomer>();
            row.ClosedOn = new DateOnly(2024, 6, 15);
            (row.FirstValue, row.SecondValue) = ("first", "second");
            await seed.CommitChangesAsync();
            rowId = row.Id;
        }

        using var system = factory.CreateSystemObjectSpace("test retention", SpoTenantScope.ForTenant(tenant));
        var items = (await system.PersonalData.FindExpiredAsync()).Items
            .Where(item => item.Key.ValueAt(0)!.Equals(rowId))
            .OrderBy(item => Assert.Single(item.Fields), StringComparer.Ordinal).ToArray();
        Assert.Equal(2, items.Length);
        Assert.Equal(items[0].RowVersion, items[1].RowVersion);
        if (independentWrite)
        {
            var transaction = 0;
            beforeTransaction = () =>
            {
                if (++transaction != 2)
                    return;
                using var independent = other.CreateObjectSpace(user);
                independent.GetObjectByKey<RetSharedRecord>(rowId)!.ClosedOn = new DateOnly(2024, 1, 1);
                independent.CommitChanges();
            };
        }

        var result = await system.PersonalData.EraseExpiredAsync(items, "scheduled retention", batchSize);
        Assert.Equal(independentWrite ? 1 : 2, result.ErasedCount);
        Assert.Equal(independentWrite ? 1 : 0, result.SkippedChangedOrNoLongerExpired);

        using var read = factory.CreateObjectSpace(user);
        var reloaded = read.GetObjectByKey<RetSharedRecord>(rowId)!;
        Assert.Null(reloaded.FirstValue);
        Assert.Equal(independentWrite ? "second" : null, reloaded.SecondValue);
    }

    private enum RetFileStores { Database }

    private ISpoObjectSpaceFactory CreateFileFactory(FixedClock clock)
    {
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<RetentionFilesModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseFileStorage<RetFileStores>(files => files.AddDatabase(RetFileStores.Database).Default(RetFileStores.Database))
            .Define();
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

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubjectsWithNothingLeftExcludesOwnFilesChildFilesAndExportExcludedChildFields(bool useAsync)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFileFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);

        Guid ownFileId, childFileId, childExcludedId, trulyEmptyId;
        Guid childFileRowId, childExcludedRowId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var withOwnFile = space.CreateObject<RetFileCustomer>();
            withOwnFile.Email = null;
            withOwnFile.IdScan = SpoFile.FromStream(space, new MemoryStream("own-scan"u8.ToArray()), "scan.txt");

            var withChildFile = space.CreateObject<RetFileCustomer>();
            withChildFile.Email = null;
            var fileChild = space.CreateObject<RetFileChild>();
            fileChild.Customer = withChildFile;
            fileChild.Attachment = SpoFile.FromStream(space, new MemoryStream("child-doc"u8.ToArray()), "doc.txt");

            var withChildExcluded = space.CreateObject<RetFileCustomer>();
            withChildExcluded.Email = null;
            var exclChild = space.CreateObject<RetExcludedChild>();
            exclChild.Customer = withChildExcluded;
            exclChild.InternalTag = "CONF-1";

            var empty = space.CreateObject<RetFileCustomer>();
            empty.Email = null;

            space.CommitChanges();
            ownFileId = withOwnFile.Id;
            childFileId = withChildFile.Id;
            childExcludedId = withChildExcluded.Id;
            trulyEmptyId = empty.Id;
            childFileRowId = fileChild.Id;
            childExcludedRowId = exclChild.Id;
        }

        using var sys = factory.CreateSystemObjectSpace("ret-check", SpoTenantScope.ForTenant(tenant));
        var report = useAsync
            ? await sys.PersonalData.FindExpiredAsync()
            : sys.PersonalData.FindExpired();

        Assert.DoesNotContain(report.SubjectsWithNothingLeft, s => s.SubjectKey == ownFileId.ToString("D"));
        Assert.DoesNotContain(report.SubjectsWithNothingLeft, s => s.SubjectKey == childFileId.ToString("D"));
        Assert.DoesNotContain(report.SubjectsWithNothingLeft, s => s.SubjectKey == childExcludedId.ToString("D"));
        Assert.Contains(report.SubjectsWithNothingLeft, s => s.SubjectKey == trulyEmptyId.ToString("D"));

        // Clear all remaining personal files and ExportExclude fields: now all four appear in SubjectsWithNothingLeft.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            space.GetObjectByKey<RetFileCustomer>(new SpoKeyValue(ownFileId))!.IdScan = null;
            space.GetObjectByKey<RetFileChild>(new SpoKeyValue(childFileRowId))!.Attachment = null;
            space.GetObjectByKey<RetExcludedChild>(new SpoKeyValue(childExcludedRowId))!.InternalTag = null;
            space.CommitChanges();
        }

        var afterClear = useAsync
            ? await sys.PersonalData.FindExpiredAsync()
            : sys.PersonalData.FindExpired();

        Assert.Contains(afterClear.SubjectsWithNothingLeft, s => s.SubjectKey == ownFileId.ToString("D"));
        Assert.Contains(afterClear.SubjectsWithNothingLeft, s => s.SubjectKey == childFileId.ToString("D"));
        Assert.Contains(afterClear.SubjectsWithNothingLeft, s => s.SubjectKey == childExcludedId.ToString("D"));
        Assert.Contains(afterClear.SubjectsWithNothingLeft, s => s.SubjectKey == trulyEmptyId.ToString("D"));
    }
}
