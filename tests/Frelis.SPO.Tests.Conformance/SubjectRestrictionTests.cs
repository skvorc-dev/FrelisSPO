using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f174b001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RestrPerson : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)]
    [SpoGdpr(Purpose = "restr.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoAssociation("RestrPerson-Tags")]
    public SpoCollection<RestrTag> Tags => GetCollection<RestrTag>(nameof(Tags));
}

[SpoEntity("f174b001-0000-0000-0000-000000000002")]
[SpoCompanyOwned]
public sealed partial class RestrTag : SPOBaseObject
{
    [SpoField(1)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("RestrPerson-Tags")]
    public SpoCollection<RestrPerson> People => GetCollection<RestrPerson>(nameof(People));
}

[SpoEntity("f174b001-0000-0000-0000-000000000003")]
[SpoCompanyOwned]
public sealed partial class RestrOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrPerson-Orders")]
    public partial RestrPerson? Person { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "restr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract)]
    public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    [SpoField(3)]
    public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

[SpoEntity("f174b001-0000-0000-0000-000000000004")]
[SpoCompanyOwned]
public sealed partial class RestrOrderLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrOrder-Lines")]
    public partial RestrOrder? Order { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "restr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract)]
    public string? Recipient { get => field; set => SetPropertyValue(nameof(Recipient), ref field, value); }

    [SpoField(3)]
    public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
}

[SpoEntity("f174b001-0000-0000-0000-000000000005")]
[SpoCompanyOwned]
public sealed partial class RestrHookTrigger : SPOBaseObject
{
    [SpoField(1)]
    public Guid TargetPersonId { get => field; set => SetPropertyValue(nameof(TargetPersonId), ref field, value); }

    [SpoField(2)]
    public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext context)
    {
        if (TargetPersonId != Guid.Empty)
        {
            var person = context.Space.GetObjectByKey<RestrPerson>(new SpoKeyValue(TargetPersonId));
            var order = context.Space.CreateObject<RestrOrder>();
            order.Person = person;
            order.Total = 42;
        }
    }
}

[SpoEntity("f174b001-0000-0000-0000-000000000006")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RestrAgent : SPOBaseObject
{
    [SpoField(1)]
    [SpoGdpr(Purpose = "restr.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
}

/// <summary>A row on the path of two data-subject classes.</summary>
[SpoEntity("f174b001-0000-0000-0000-000000000007")]
[SpoCompanyOwned]
public sealed partial class RestrDeal : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrPerson-Deals")]
    public partial RestrPerson? Person { get; set; }

    [SpoField(2), SpoAssociation("RestrAgent-Deals")]
    public partial RestrAgent? Agent { get; set; }

    [SpoField(3)]
    [SpoGdpr(Purpose = "restr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, SubjectVia = nameof(Person))]
    public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    [SpoField(4)]
    [SpoGdpr(Purpose = "restr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract, SubjectVia = nameof(Agent))]
    public string? AgentNote { get => field; set => SetPropertyValue(nameof(AgentNote), ref field, value); }
}

public sealed class SubjectRestrictionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        RestrPerson.SpoMetadata,
        RestrTag.SpoMetadata,
        RestrOrder.SpoMetadata,
        RestrOrderLine.SpoMetadata,
        RestrHookTrigger.SpoMetadata,
        RestrAgent.SpoMetadata,
        RestrDeal.SpoMetadata,
    ];
}

/// <summary>
/// Conformance tests for processing restriction, lift, override, and the state_version fast path (D-94, card P1.F17.4b).
/// </summary>
public abstract class SubjectRestrictionTests(ProviderFixture fixture) : ConformanceTests(fixture)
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

    private sealed class CountingTrace : ISpoTrace
    {
        public int QueryCount;
        public bool IsActive => true;
        public void CommandStart(SpoTraceCommand command)
        {
            if (command.Operation == SpoTraceOperation.Query)
                Interlocked.Increment(ref QueryCount);
        }
        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent @event, SpoTraceCommand? command, Type exceptionType) { }
        public void Message(SpoTraceEvent @event, string message) { }
        public void Reset() => Interlocked.Exchange(ref QueryCount, 0);
    }

    private static byte[] TestRoot()
    {
        var b = new byte[32];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(i + 53);
        return b;
    }

    private static SpoObjectSpaceOptions UserOptions(Guid tenant, Guid company) =>
        new() { Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = tenant; c.CurrentCompanyId = company; }) };

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock, ISpoTrace? trace = null, bool audit = true)
    {
        var builder = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<SubjectRestrictionModule>()
            .UseTenantMode()
            .UseCompanyMode();
        if (audit)
            builder.UseAudit(SpoAuditLevel.Values, a => a.NoSeals());
        if (trace is not null)
            builder.UseTrace(trace);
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
                if (audit)
                    o.UseAuditAccess(new AllowAllAuditAccess());
            }));
    }

    [ConformanceFact]
    public async Task RestrictedSubjectBlocksAllWritesAcrossPathsLinksHooksChildAndRevert()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);

        Guid aliceId, bobId, tagId, orderId, lineId, updateTxId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = space.CreateObject<RestrPerson>();
            alice.Name = "Alice v1";
            alice.Email = "alice@example.com";

            var bob = space.CreateObject<RestrPerson>();
            bob.Name = "Bob Control";
            bob.Email = "bob@example.com";

            var tag = space.CreateObject<RestrTag>();
            tag.Label = "VIP";

            var order = space.CreateObject<RestrOrder>();
            order.Person = alice;
            order.Note = "Ring bell";
            order.Total = 100;

            var line = space.CreateObject<RestrOrderLine>();
            line.Order = order;
            line.Recipient = "Alice Desk";
            line.Qty = 2;

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            tagId = tag.Id;
            orderId = order.Id;
            lineId = line.Id;
        }

        // Create a prior Update entry for Audit.Revert testing.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            alice!.Name = "Alice v2";
            await space.CommitChangesAsync();
            var history = await space.Audit.ForObjectAsync(alice);
            updateTxId = history.First(e => e.Kind == SpoAuditKind.Update).TransactionId;
        }

        // Restrict Alice (idempotent, audited).
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var sys = factory.CreateSystemObjectSpace("restrict-alice", SpoTenantScope.ForTenant(tenant)))
        {
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "gdpr-art18"));
            Assert.False(sys.PersonalData.RestrictSubject<RestrPerson>(new SpoKeyValue(aliceId), "gdpr-art18-again"));
            var audits = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyRestrict).ToListAsync();
            Assert.Single(audits);
            Assert.Equal("gdpr-art18", audits[0].Reason);
            Assert.Equal(company, audits[0].CompanyId);
        }

        // 1. Update subject's own row -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            alice!.Name = "Alice v3";
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 2. Update row 1 hop away -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var order = await space.GetObjectByKeyAsync<RestrOrder>(new SpoKeyValue(orderId));
            order!.Total = 999;
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 3. Update row 2 hops away -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var line = await space.GetObjectByKeyAsync<RestrOrderLine>(new SpoKeyValue(lineId));
            line!.Qty = 99;
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 4. Insert new row in the restricted subject's set -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            var newOrder = space.CreateObject<RestrOrder>();
            newOrder.Person = alice;
            newOrder.Total = 55;
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 5. Delete row in the restricted subject's set -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var line = await space.GetObjectByKeyAsync<RestrOrderLine>(new SpoKeyValue(lineId));
            space.Delete(line!);
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 6. Many-to-many link change -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            var tag = await space.GetObjectByKeyAsync<RestrTag>(new SpoKeyValue(tagId));
            alice!.Tags.Add(tag!);
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 7. Hook-created row pointing to restricted subject -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var trigger = space.CreateObject<RestrHookTrigger>();
            trigger.TargetPersonId = aliceId;
            trigger.Title = "hook-test";
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 8. Child ObjectSpace merged change -> SPO1482 at root commit.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            using (var child = space.CreateNestedObjectSpace())
            {
                var alice = await child.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
                alice!.Name = "Alice from child";
                await child.CommitChangesAsync();
            }
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 9. Audit.Revert on restricted subject -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            space.Audit.Revert(alice!, updateTxId);
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 10. Bulk ExecuteUpdate on restricted subject's table -> SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() =>
                space.Query<RestrOrder>().Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.Set(o => o.Total, 777)));
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // Control: unrestricted subject Bob can still be updated freely, and nothing changed for Alice.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var bob = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(bobId));
            bob!.Name = "Bob Updated";
            await space.CommitChangesAsync();

            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            Assert.Equal("Alice v2", alice!.Name);
            Assert.Equal(1, await space.Query<RestrOrder>().CountAsync());
            Assert.Equal(1, await space.Query<RestrOrderLine>().CountAsync());
        }
    }

    [ConformanceFact]
    public async Task TheReportedSubjectIsTheOneWhoseSetHoldsTheRow()
    {
        using var factory = CreateFactory(new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero)));
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var options = UserOptions(tenant, company);
        Guid personId, agentId, personDeal, agentDeal;
        using (var space = factory.CreateObjectSpace(options))
        {
            var person = space.CreateObject<RestrPerson>();
            var agent = space.CreateObject<RestrAgent>();
            var first = space.CreateObject<RestrDeal>();
            first.Person = person;
            var second = space.CreateObject<RestrDeal>();
            second.Agent = agent;
            await space.CommitChangesAsync();
            (personId, agentId, personDeal, agentDeal) = (person.Id, agent.Id, first.Id, second.Id);
        }
        using (var sys = factory.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenant)))
        {
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(personId), "disputed"));
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrAgent>(new SpoKeyValue(agentId), "disputed"));
        }

        foreach (var (deal, subject) in new[] { (personDeal, typeof(RestrPerson).FullName), (agentDeal, typeof(RestrAgent).FullName) })
        {
            using var space = factory.CreateObjectSpace(options);
            // A delete is checked against the stored row; an update is already checked in memory, per subject.
            space.Delete((await space.GetObjectByKeyAsync<RestrDeal>(new SpoKeyValue(deal)))!);
            var error = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(async () => await space.CommitChangesAsync());
            Assert.Equal(subject, error.SubjectEntity);
        }
    }

    [ConformanceFact]
    public async Task SystemSpaceRefusedWithoutOverrideAndSucceedsWithAuditedOverrideAndLiftRestoresWrites()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 2, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);

        Guid aliceId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = space.CreateObject<RestrPerson>();
            alice.Name = "Alice";
            alice.Email = "alice@example.com";
            await space.CommitChangesAsync();
            aliceId = alice.Id;
        }

        // Non-system space refused for Restrict, Lift, Override (SPO1421).
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var e1 = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "r"));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, e1.Code);
            var e2 = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.PersonalData.LiftRestrictionAsync<RestrPerson>(new SpoKeyValue(aliceId), "l"));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, e2.Code);
            var e3 = Assert.Throws<SpoObjectSpaceException>(() => space.PersonalData.OverrideRestriction("o"));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, e3.Code);
        }

        // Restrict Alice, verify reads & export stay allowed, system space without override is refused, with override succeeds & audits.
        using (var sys = factory.CreateSystemObjectSpace("dpo", SpoTenantScope.ForTenant(tenant)))
        {
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "dispute"));

            // Export stays allowed while restricted.
            var export = await sys.PersonalData.ExportSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId));
            Assert.Equal(1, export.RowCount);

            // System space without override is refused.
            var alice = await sys.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            alice!.Name = "Alice Admin";
            var ex = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => sys.CommitChangesAsync());
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);

            // With audited override, write succeeds and override is audited.
            using (sys.PersonalData.OverrideRestriction("court-order"))
            {
                await sys.CommitChangesAsync();
            }

            var restrictAudits = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyRestrict).ToListAsync();
            Assert.Contains(restrictAudits, a => a.Reason == "override: court-order");

            // After disposing override, refused again.
            alice.Name = "Alice After Override";
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => sys.CommitChangesAsync());
            sys.Rollback();

            // Lift restriction -> audited, writes work again.
            Assert.True(await sys.PersonalData.LiftRestrictionAsync<RestrPerson>(new SpoKeyValue(aliceId), "resolved"));
            Assert.False(sys.PersonalData.LiftRestriction<RestrPerson>(new SpoKeyValue(aliceId), "resolved-again"));

            var liftAudits = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyLift).ToListAsync();
            Assert.Single(liftAudits);
            Assert.Equal("resolved", liftAudits[0].Reason);
            Assert.Equal(company, liftAudits[0].CompanyId);
        }

        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(aliceId));
            Assert.Equal("Alice Admin", alice!.Name);
            alice.Name = "Alice Free Again";
            await space.CommitChangesAsync();
        }

        // Restricting an erased subject is refused with SPO1481.
        using (var sys = factory.CreateSystemObjectSpace("erase-then-restrict", SpoTenantScope.ForTenant(tenant)))
        {
            await sys.PersonalData.EraseSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "erase");
            var ex = await Assert.ThrowsAsync<SpoSubjectErasedException>(() =>
                sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "too-late"));
            Assert.Equal(SpoSubjectErasedException.ErrorCode, ex.Code);
        }
    }

    [ConformanceFact]
    public async Task FastPathRunsZeroExtraStatementsWhenUnrestrictedAndOneExistsPerChangedTypeWhenRestricted()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero));
        var trace = new CountingTrace();
        using var factory = CreateFactory(clock, trace: trace, audit: false);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);

        Guid aliceId, bobId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var alice = space.CreateObject<RestrPerson>();
            alice.Name = "Alice";
            var bob = space.CreateObject<RestrPerson>();
            bob.Name = "Bob";
            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
        }

        // Cache is now warm with state_version == 0: committing an update on Bob runs ZERO query statements.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var bob = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(bobId));
            bob!.Name = "Bob 2";
            trace.Reset();
            await space.CommitChangesAsync();
            Assert.Equal(0, trace.QueryCount);
        }

        // Restrict Alice: now committing an update on Bob (1 changed type) runs 1 EXISTS query (after cache refresh).
        using (var sys = factory.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenant)))
            await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(aliceId), "hold");

        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var bob = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(bobId));
            bob!.Name = "Bob 3";
            await space.CommitChangesAsync(); // warms cache with state_version = 1

            bob.Name = "Bob 4";
            trace.Reset();
            await space.CommitChangesAsync();
            Assert.Equal(1, trace.QueryCount); // exactly one EXISTS statement for the one changed type
        }

        // Lift Alice: after cache refresh, commits run ZERO extra query statements again.
        using (var sys = factory.CreateSystemObjectSpace("lift", SpoTenantScope.ForTenant(tenant)))
            await sys.PersonalData.LiftRestrictionAsync<RestrPerson>(new SpoKeyValue(aliceId), "done");

        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var bob = await space.GetObjectByKeyAsync<RestrPerson>(new SpoKeyValue(bobId));
            bob!.Name = "Bob 5";
            await space.CommitChangesAsync(); // refreshes cache (0 restricted)

            bob.Name = "Bob 6";
            trace.Reset();
            await space.CommitChangesAsync();
            Assert.Equal(0, trace.QueryCount);
        }
    }
}
