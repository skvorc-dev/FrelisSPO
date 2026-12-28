using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f174a001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class ErasePerson : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "erase.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent, Searchable = true)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoField(2)]
    [SpoGdpr(Purpose = "erase.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)]
    public string? FullName { get => field; set => SetPropertyValue(nameof(FullName), ref field, value); }

    [SpoField(3)]
    [SpoGdpr(Purpose = "erase.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true, Searchable = true)]
    public string? TaxId { get => field; set => SetPropertyValue(nameof(TaxId), ref field, value); }

    [SpoField(4)]
    [SpoPrivacy]
    public string? InternalScore { get => field; set => SetPropertyValue(nameof(InternalScore), ref field, value); }

    [SpoField(5)]
    public string Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); } = "";
}

[SpoEntity("f174a001-0000-0000-0000-000000000002")]
[SpoCompanyOwned]
public sealed partial class EraseOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ErasePerson-Orders")]
    public partial ErasePerson? Person { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "erase.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract)]
    public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }

    [SpoField(3)]
    [SpoGdpr(Purpose = "erase.billing", Retention = "P10Y", LegalBasis = SpoLegalBasis.LegalObligation, Retain = true)]
    public string? InvoiceCode { get => field; set => SetPropertyValue(nameof(InvoiceCode), ref field, value); }

    [SpoField(4)]
    public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

public sealed class SubjectEraseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ErasePerson.SpoMetadata, EraseOrder.SpoMetadata];
}

/// <summary>
/// Conformance tests for final subject erasure with rows kept (D-94, card P1.F17.4a).
/// </summary>
public abstract class SubjectEraseTests(ProviderFixture fixture) : ConformanceTests(fixture)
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

    private sealed class AllowAllAuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static byte[] TestRoot()
    {
        var b = new byte[32];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(i + 31);
        return b;
    }

    private static SpoObjectSpaceOptions UserOptions(Guid tenant, Guid company) =>
        new() { Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = tenant; c.CurrentCompanyId = company; }) };

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock)
    {
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<SubjectEraseModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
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
                o.UseAuditAccess(new AllowAllAuditAccess());
            }));
    }

    [ConformanceFact]
    public async Task EraseDestroysPersonalValuesAndHashesKeepsRetainedConfidentialRowsAndAuditIsUnreadable()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userCtx = UserOptions(tenant, company);

        Guid aliceId, bobId, aliceOrderId, bobOrderId;
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = space.CreateObject<ErasePerson>();
            alice.Email = "alice@example.com";
            alice.FullName = "Alice Example";
            alice.TaxId = "TAX-ALICE";
            alice.InternalScore = "A+";
            alice.Status = "active";

            var bob = space.CreateObject<ErasePerson>();
            bob.Email = "bob@example.com";
            bob.FullName = "Bob Control";
            bob.TaxId = "TAX-BOB";
            bob.InternalScore = "B";
            bob.Status = "active";

            var ao = space.CreateObject<EraseOrder>();
            ao.Person = alice;
            ao.DeliveryNote = "Leave at side door";
            ao.InvoiceCode = "INV-ALICE-1";
            ao.Total = 150;

            var bo = space.CreateObject<EraseOrder>();
            bo.Person = bob;
            bo.DeliveryNote = "Front desk";
            bo.InvoiceCode = "INV-BOB-1";
            bo.Total = 200;

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            aliceOrderId = ao.Id;
            bobOrderId = bo.Id;
        }

        // Before erasure: searchable email finds Alice, and audit decrypts Alice's email.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var byEmail = await space.Query<ErasePerson>().Where(p => p.Email == "alice@example.com").ToListAsync();
            Assert.Single(byEmail);
            var aliceObj = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            var entries = await space.Audit.ForObjectAsync(aliceObj!);
            var decrypted = await space.Audit.DecryptAsync(entries);
            Assert.Contains(decrypted.SelectMany(e => e.Values), v => v.FieldName == nameof(ErasePerson.Email) && v.NewValue == "alice@example.com");
        }

        // Erase Alice on a system ObjectSpace (also verify identity map cleanup on the erasing space).
        clock.Advance(TimeSpan.FromMinutes(5));
        using (var sys = factory.CreateSystemObjectSpace("gdpr-erasure", SpoTenantScope.ForTenant(tenant)))
        {
            var loadedBefore = await sys.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            Assert.Equal("alice@example.com", loadedBefore!.Email);

            _ = await sys.PersonalData.ExportSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId));
            var exportEntry = Assert.Single(await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyExport).ToListAsync());
            Assert.Equal(company, exportEntry.CompanyId);

            var result = await sys.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId), "gdpr-art17");
            Assert.False(result.AlreadyErased);
            Assert.True(result.KeysDestroyed >= 1);
            Assert.True(result.HashStatementsRun >= 1);

            // Re-reading on the SAME erasing ObjectSpace sees erased state, not stale identity-map plaintext.
            var loadedAfter = await sys.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            Assert.True(sys.IsErased(loadedAfter!, nameof(ErasePerson.Email)));
            Assert.True(string.IsNullOrEmpty(loadedAfter!.Email));
        }

        // Fresh ObjectSpace: personal fields erased, retained & confidential & unrelated kept, Bob untouched, rows & FKs kept.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            Assert.NotNull(alice);
            Assert.True(space.IsErased(alice!, nameof(ErasePerson.Email)));
            Assert.True(space.IsErased(alice!, nameof(ErasePerson.FullName)));
            Assert.True(string.IsNullOrEmpty(alice!.Email));
            Assert.True(string.IsNullOrEmpty(alice!.FullName));
            Assert.False(space.IsErased(alice!, nameof(ErasePerson.TaxId)));
            Assert.Equal("TAX-ALICE", alice!.TaxId);
            Assert.Equal("A+", alice.InternalScore);
            Assert.Equal("active", alice.Status);

            var ao = await space.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(aliceOrderId));
            Assert.NotNull(ao);
            Assert.Equal(aliceId, ao!.Person?.Id);
            Assert.True(space.IsErased(ao, nameof(EraseOrder.DeliveryNote)));
            Assert.True(string.IsNullOrEmpty(ao.DeliveryNote));
            Assert.False(space.IsErased(ao, nameof(EraseOrder.InvoiceCode)));
            Assert.Equal("INV-ALICE-1", ao.InvoiceCode);
            Assert.Equal(150, ao.Total);

            // Bob untouched.
            var bob = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(bobId));
            Assert.Equal("bob@example.com", bob!.Email);
            Assert.Equal("Bob Control", bob.FullName);
            var bo = await space.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(bobOrderId));
            Assert.Equal("Front desk", bo!.DeliveryNote);

            // Searchable personal field no longer finds Alice; retained searchable field still finds Alice.
            Assert.Empty(await space.Query<ErasePerson>().Where(p => p.Email == "alice@example.com").ToListAsync());
            Assert.Single(await space.Query<ErasePerson>().Where(p => p.TaxId == "TAX-ALICE").ToListAsync());
            Assert.Single(await space.Query<ErasePerson>().Where(p => p.Email == "bob@example.com").ToListAsync());

            // Rows and FKs intact.
            Assert.Equal(2, await space.Query<ErasePerson>().CountAsync());
            Assert.Equal(2, await space.Query<EraseOrder>().CountAsync());

            // Audit: PrivacyErase entry exists; prior personal audit values for Alice are unreadable (erased), Bob's still decrypt.
            var eraseAudit = await space.Audit.Query().ByKind(SpoAuditKind.PrivacyErase).ToListAsync();
            Assert.Single(eraseAudit);
            Assert.Equal("gdpr-art17", eraseAudit[0].Reason);
            Assert.Equal(company, eraseAudit[0].CompanyId);

            var aliceEntries = await space.Audit.ForObjectAsync(alice);
            var aliceDecrypted = await space.Audit.DecryptAsync(aliceEntries);
            var emailAuditVal = aliceDecrypted.SelectMany(e => e.Values).First(v => v.FieldName == nameof(ErasePerson.Email));
            Assert.NotEqual("alice@example.com", emailAuditVal.NewValue);
            Assert.True(emailAuditVal.IsErased || emailAuditVal.NewValue is null);

            var bobEntries = await space.Audit.ForObjectAsync(bob);
            var bobDecrypted = await space.Audit.DecryptAsync(bobEntries);
            Assert.Contains(bobDecrypted.SelectMany(e => e.Values), v => v.FieldName == nameof(ErasePerson.Email) && v.NewValue == "bob@example.com");
        }
    }

    [ConformanceFact]
    public async Task ErasedIsFinalBlocksPersonalWritesAllowsRetainedUnrelatedAndReturningPerson()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userCtx = UserOptions(tenant, company);

        Guid aliceId, orderId;
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = space.CreateObject<ErasePerson>();
            alice.Email = "alice@example.com";
            alice.FullName = "Alice";
            alice.TaxId = "TAX-1";
            alice.InternalScore = "A";
            alice.Status = "active";

            var order = space.CreateObject<EraseOrder>();
            order.Person = alice;
            order.DeliveryNote = "Gate 3";
            order.InvoiceCode = "INV-1";
            order.Total = 50;

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            orderId = order.Id;
        }

        using (var sys = factory.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(tenant)))
            await sys.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId), "request-1");

        // 1. Update personal field on subject (normal ObjectSpace) -> SPO1481, nothing written.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            alice!.FullName = "Alice Returned";
            var ex = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectErasedException.ErrorCode, ex.Code);
            Assert.Equal(ErasePerson.SpoMetadata.ClrName, ex.Entity);
            Assert.Equal(nameof(ErasePerson.FullName), ex.Field);
            Assert.Equal(ErasePerson.SpoMetadata.ClrName, ex.SubjectEntity);
        }

        // 2. Update personal field on subject (system ObjectSpace) -> SPO1481 too.
        using (var sys = factory.CreateSystemObjectSpace("admin-try", SpoTenantScope.ForTenant(tenant)))
        {
            var alice = await sys.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            alice!.Email = "new@example.com";
            var ex = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => sys.CommitChangesAsync());
            Assert.Equal(SpoSubjectErasedException.ErrorCode, ex.Code);
        }

        // 3. Update personal field on related row (1 hop away) -> SPO1481.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var order = await space.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(orderId));
            order!.DeliveryNote = "New note";
            var ex = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectErasedException.ErrorCode, ex.Code);
            Assert.Equal(EraseOrder.SpoMetadata.ClrName, ex.Entity);
            Assert.Equal(nameof(EraseOrder.DeliveryNote), ex.Field);
            Assert.Equal(ErasePerson.SpoMetadata.ClrName, ex.SubjectEntity);
        }

        // 4. Insert new related row with personal non-retained value pointing to erased subject -> SPO1481.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            var newOrder = space.CreateObject<EraseOrder>();
            newOrder.Person = alice;
            newOrder.DeliveryNote = "Back door";
            newOrder.InvoiceCode = "INV-2";
            newOrder.Total = 75;
            var ex = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectErasedException.ErrorCode, ex.Code);
        }

        // 5. Retained, confidential, and unrelated fields remain writable; returning person with new row/key works.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            alice!.TaxId = "TAX-1-UPDATED";
            alice.InternalScore = "A++";
            alice.Status = "archived";

            var order = await space.GetObjectByKeyAsync<EraseOrder>(new SpoKeyValue(orderId));
            order!.InvoiceCode = "INV-1-REV";
            order.Total = 60;

            var returningAlice = space.CreateObject<ErasePerson>();
            returningAlice.Email = "alice@example.com";
            returningAlice.FullName = "Alice New";
            returningAlice.Status = "active";

            await space.CommitChangesAsync();
        }

        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            Assert.Equal("TAX-1-UPDATED", alice!.TaxId);
            Assert.Equal("A++", alice.InternalScore);
            Assert.Equal("archived", alice.Status);
            Assert.True(space.IsErased(alice, nameof(ErasePerson.FullName)));
            Assert.Equal(1, await space.Query<EraseOrder>().CountAsync());
            Assert.Equal(2, await space.Query<ErasePerson>().CountAsync());
        }
    }

    [ConformanceFact]
    public async Task EraseIsIdempotentOverridesRestrictionAndRefusesNonSystemSpace()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 3, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userCtx = UserOptions(tenant, company);

        Guid aliceId;
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = space.CreateObject<ErasePerson>();
            alice.Email = "alice@example.com";
            alice.Status = "active";
            await space.CommitChangesAsync();
            aliceId = alice.Id;
        }

        // Refused outside a system ObjectSpace (SPO1421).
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var err = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                space.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId), "try"));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, err.Code);
        }

        // Missing subject -> SPO1474.
        using (var sys = factory.CreateSystemObjectSpace("missing", SpoTenantScope.ForTenant(tenant)))
        {
            var err = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                sys.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(Guid.CreateVersion7()), "missing"));
            Assert.Equal(SpoObjectSpaceException.SubjectNotFound, err.Code);
        }

        // Pre-seed Restricted state in spo_subject_state; EraseSubject (sync) overrides Restricted to Erased.
        var stateDef = new SpoModelBuilder().AddModule<SubjectEraseModule>().UseTenantMode().UseCompanyMode().Define();
        var model = stateDef.Bind(NewProvider(), stateDef.Options with { TenantKeyProvider = new FixedRoot(TestRoot()) });
        using (var conn = NewProvider().HasConnectionSource ? NewProvider().Open() : NewProvider().Open(Db.ConnectionString))
        using (var tx = await conn.BeginTransactionAsync(CancellationToken.None))
        {
            var version = await SubjectStateStore.LockVersionAsync(true, model, conn, tx, () => new SpoSavepoint(1, 1), tenant,
                SpoLockMode.Exclusive, new SpoLockWait(TimeSpan.FromSeconds(10)), CancellationToken.None);
            await SubjectStateStore.SetStateAsync(
                true, model, conn, tx, tenant, company,
                ErasePerson.SpoMetadata.Id.Value, BoundData.RowKeyText(aliceId),
                SubjectStateKind.Restricted, version, clock.GetUtcNow().UtcDateTime, "dpo", "dispute", CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }

        using (var sys = factory.CreateSystemObjectSpace("erase-override", SpoTenantScope.ForTenant(tenant)))
        {
            var first = sys.PersonalData.EraseSubject<ErasePerson>(new SpoKeyValue(aliceId), "final-erase");
            Assert.False(first.AlreadyErased);

            var second = await sys.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId), "second-erase");
            Assert.True(second.AlreadyErased);
            Assert.Equal(0, second.KeysDestroyed);
            Assert.Equal(0, second.HashStatementsRun);
            Assert.Equal(first.ErasedAtUtc, second.ErasedAtUtc);

            var eraseAudits = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyErase).ToListAsync();
            Assert.Single(eraseAudits);
        }

        using (var conn = NewProvider().HasConnectionSource ? NewProvider().Open() : NewProvider().Open(Db.ConnectionString))
        {
            var states = await SubjectStateStore.ReadTenantStatesAsync(true, model, conn, tenant, null, CancellationToken.None);
            Assert.Single(states);
            Assert.Equal(SubjectStateKind.Erased, states[0].State);
        }
    }

    [ConformanceFact]
    public async Task EraseMidTransactionFailureRollsBackEverythingAndKeepsKeyUsable()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 4, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userCtx = UserOptions(tenant, company);

        Guid aliceId;
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = space.CreateObject<ErasePerson>();
            alice.Email = "alice@example.com";
            alice.FullName = "Alice Rollback";
            alice.Status = "active";
            await space.CommitChangesAsync();
            aliceId = alice.Id;
        }

        using (var sys = factory.CreateSystemObjectSpace("erase-fail", SpoTenantScope.ForTenant(tenant)))
        {
            ((SpoObjectSpace)sys).EraseBeforeAuditHook = _ => throw new InvalidOperationException("simulated mid-erase failure");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sys.PersonalData.EraseSubjectAsync<ErasePerson>(new SpoKeyValue(aliceId), "will-rollback"));
        }

        // Everything rolled back: key is still usable, email searchable, personal field still writable.
        using (var space = factory.CreateObjectSpace(userCtx))
        {
            var alice = await space.GetObjectByKeyAsync<ErasePerson>(new SpoKeyValue(aliceId));
            Assert.False(space.IsErased(alice!, nameof(ErasePerson.Email)));
            Assert.Equal("alice@example.com", alice!.Email);
            Assert.Equal("Alice Rollback", alice.FullName);

            Assert.Single(await space.Query<ErasePerson>().Where(p => p.Email == "alice@example.com").ToListAsync());

            alice.FullName = "Alice Still Writable";
            await space.CommitChangesAsync();

            var eraseAudits = await space.Audit.Query().ByKind(SpoAuditKind.PrivacyErase).ToListAsync();
            Assert.Empty(eraseAudits);
        }
    }
}
