using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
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

[SpoEntity("019b5c00-0001-7000-8000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class RestrFilePerson : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("RestrFilePerson-Photo")]
    public partial SpoFile? Photo { get; set; }

    [SpoField(3), SpoAssociation("RestrFilePerson-Avatar")]
    public partial SpoImage? Avatar { get; set; }
}

[SpoEntity("019b5c00-0002-7000-8000-000000000002")]
[SpoCompanyOwned]
public sealed partial class RestrExcludedNote : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrFilePerson-ExcludedNotes")]
    public partial RestrFilePerson? Person { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "restr.internal", Retention = "P1Y", LegalBasis = SpoLegalBasis.LegalObligation, ExportExclude = true)]
    public string? InternalCode { get => field; set => SetPropertyValue(nameof(InternalCode), ref field, value); }

    [SpoField(3)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("019b5c00-0003-7000-8000-000000000003")]
[SpoCompanyOwned]
public sealed partial class RestrPersonalDoc : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrFilePerson-Docs")]
    public partial RestrFilePerson? Person { get; set; }

    [SpoField(2), SpoAssociation("RestrPersonalDoc-File"), SpoGdpr]
    public partial SpoFile? Document { get; set; }

    [SpoField(3)]
    public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("2fd3ab85-790c-483b-936a-e566490472e4"), SpoDataSubject]
public sealed partial class RestrSharedSubject : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrSharedSubject-Photo")]
    public partial SpoFile? Photo { get; set; }

    [SpoAssociation("RestrLinkedFile-Person"), SpoAggregated]
    public partial SpoCollection<RestrLinkedFile> Files { get; }
}

[SpoEntity("2fd3ab85-790c-483b-936a-e566490472e1"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class RestrLinkedFile : SpoFile
{
    [SpoField(1000), SpoAssociation("RestrLinkedFile-Person")]
    public partial RestrSharedSubject? Person { get; set; }
}

public sealed class SubjectRestrictionHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RestrSharedSubject.SpoMetadata, RestrLinkedFile.SpoMetadata];
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51151"), SpoDataSubject]
public sealed partial class AttachmentSubject : SPOBaseObject
{
    [SpoAssociation("AttachmentSubject-Correspondence"), SpoAggregated]
    public partial SpoCollection<SubjectCorrespondence> Correspondence { get; }

    [SpoAssociation("AttachmentSubject-Receipt"), SpoAggregated]
    public partial SpoCollection<SubjectReceipt> Receipts { get; }
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51152"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SubjectCorrespondence : SpoFile
{
    [SpoField(1000), SpoAssociation("AttachmentSubject-Correspondence")]
    public partial AttachmentSubject? Recipient { get; set; }
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51153"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SubjectReceipt : SpoFile
{
    [SpoField(1000), SpoAssociation("AttachmentSubject-Receipt")]
    public partial AttachmentSubject? Buyer { get; set; }
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51155"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SubjectContract : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SubjectContract-Scan")]
    public partial SpoFile? Scan { get; set; }
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51156"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class SubjectLease : SubjectContract
{
    [SpoField(2)] public int Months { get => field; set => SetPropertyValue(nameof(Months), ref field, value); }
}

public sealed class SubjectContractModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SubjectContract.SpoMetadata, SubjectLease.SpoMetadata];
}

public sealed class SubjectAttachmentModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [AttachmentSubject.SpoMetadata, SubjectCorrespondence.SpoMetadata, SubjectReceipt.SpoMetadata];
}

public sealed class SubjectRestrictionFilesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        RestrFilePerson.SpoMetadata,
        RestrExcludedNote.SpoMetadata,
        RestrPersonalDoc.SpoMetadata,
    ];
}

[SpoEntity("21817bda-d6d9-4c12-94fa-3e81801b5170")]
public sealed partial class RestrPrice : SPOBaseObject
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

[SpoEntity("76b93571-7b08-49af-be2d-2ffb04e83694"), SpoDataSubject]
public sealed partial class RestrPathSubject : SPOBaseObject
{
}

[SpoEntity("f4c92036-0b85-46db-afcd-cbd18d2309f8")]
public sealed partial class RestrSharedOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrPathSubject-Orders")]
    public partial RestrPathSubject? Subject { get; set; }
}

[SpoEntity("50b4d43b-69de-4f69-aba8-1c57234e421c"), SpoCompanyOwned]
public sealed partial class RestrSharedShipment : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RestrSharedOrder-Shipments")]
    public partial RestrSharedOrder? Order { get; set; }

    [SpoField(2), SpoGdpr(SubjectVia = nameof(Order))]
    public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
}

public sealed class RestrSharedPathModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RestrPathSubject.SpoMetadata, RestrSharedOrder.SpoMetadata, RestrSharedShipment.SpoMetadata];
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
        RestrPrice.SpoMetadata,
    ];
}

internal sealed class AfterRestrictionSnapshot(bool beforeGuard, Action<bool> restrict) : ISpoTrace
{
    internal bool GuardObserved { get; private set; }

    public bool IsActive { get; set; }
    internal bool Observed { get; private set; }
    internal Exception? Failure { get; private set; }

    public void CommandFinish(SpoTraceCommand command)
    {
        if (!IsActive || Observed || !command.Sql.Contains("spo_subject_state", StringComparison.OrdinalIgnoreCase))
            return;
        var where = command.Sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
        if (where < 0)
            return;
        var condition = command.Sql.AsSpan(where);
        if (!condition.Contains("\"state\"", StringComparison.OrdinalIgnoreCase)
            && !condition.Contains("[state]", StringComparison.OrdinalIgnoreCase))
            return;
        Restrict(GuardObserved);
    }

    private void Restrict(bool hasGuard)
    {
        Observed = true;
        try
        {
            restrict(hasGuard);
        }
        catch (Exception failure)
        {
            Failure = failure;
        }
    }

    public void CommandStart(SpoTraceCommand command)
    {
        if (!IsActive || Observed || !command.Sql.Contains("spo_subject_state", StringComparison.OrdinalIgnoreCase))
            return;
        if (!command.Sql.Contains("FOR SHARE", StringComparison.OrdinalIgnoreCase)
            && !command.Sql.Contains("REPEATABLEREAD", StringComparison.OrdinalIgnoreCase))
            return;
        if (beforeGuard)
            Restrict(hasGuard: false);
        GuardObserved = true;
    }

    public void FirstRow(SpoTraceCommand command) { }
    public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
    public void Message(SpoTraceEvent id, string message) { }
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

    private ISpoObjectSpaceFactory CreateFactory(FixedClock clock, ISpoTrace? trace = null, bool audit = true, ISpoProvider? wrapped = null,
        bool sharedPath = false)
    {
        var builder = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<SubjectRestrictionModule>()
            .UseTenantMode()
            .UseCompanyMode();
        if (sharedPath)
            builder.AddModule<RestrSharedPathModule>();
        if (audit)
            builder.UseAudit(SpoAuditLevel.Values, a => a.NoSeals());
        if (trace is not null)
            builder.UseTrace(trace);
        var definition = builder.Define();
        var provider = wrapped ?? NewProvider();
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
    public async Task ASharedIntermediateCanBeResolvedFromACompanyOwnedShipment()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock, sharedPath: true);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var options = UserOptions(tenant, company);
        Guid orderId, otherOrderId, restrictedId;
        using (var seed = factory.CreateObjectSpace(options))
        {
            var allowed = seed.CreateObject<RestrPathSubject>();
            var restricted = seed.CreateObject<RestrPathSubject>();
            var order = seed.CreateObject<RestrSharedOrder>();
            order.Subject = allowed;
            var otherOrder = seed.CreateObject<RestrSharedOrder>();
            otherOrder.Subject = restricted;
            await seed.CommitChangesAsync();
            (orderId, otherOrderId, restrictedId) = (order.Id, otherOrder.Id, restricted.Id);
        }
        using (var sys = factory.CreateSystemObjectSpace("apply restriction", SpoTenantScope.ForTenant(tenant)))
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPathSubject>(new SpoKeyValue(restrictedId), "fixture restriction"));

        using var writer = factory.CreateObjectSpace(options);
        var shipment = writer.CreateObject<RestrSharedShipment>();
        writer.SetReference(shipment, row => row.Order, orderId);
        await writer.CommitChangesAsync();
        Assert.Equal(company, writer.GetCompanyOf(shipment));

        writer.SetReference(shipment, row => row.Order, otherOrderId);
        await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => writer.CommitChangesAsync());
    }

    [ConformanceFact]
    public async Task AnInaccessibleIntermediateStillUsesTheCompanyForeignKeyCheck()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var firstCompany = Guid.CreateVersion7();
        var otherCompany = Guid.CreateVersion7();
        Guid restrictedId, otherOrderId;
        using (var seed = factory.CreateObjectSpace(UserOptions(tenant, firstCompany)))
        {
            var restricted = seed.CreateObject<RestrPerson>();
            await seed.CommitChangesAsync();
            restrictedId = restricted.Id;
        }
        using (var seed = factory.CreateObjectSpace(UserOptions(tenant, otherCompany)))
        {
            var order = seed.CreateObject<RestrOrder>();
            order.Person = seed.CreateObject<RestrPerson>();
            await seed.CommitChangesAsync();
            otherOrderId = order.Id;
        }
        using (var sys = factory.CreateSystemObjectSpace("apply restriction", SpoTenantScope.ForTenant(tenant)))
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(restrictedId), "fixture restriction"));

        using var writer = factory.CreateObjectSpace(UserOptions(tenant, firstCompany));
        var line = writer.CreateObject<RestrOrderLine>();
        writer.SetReference(line, item => item.Order, otherOrderId);
        await Assert.ThrowsAsync<SpoForeignKeyViolationException>(() => writer.CommitChangesAsync());
    }

    [ConformanceFact]
    public async Task AShipmentCannotKeepAReferenceToAnOrderPurgedInTheSameSave()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var options = UserOptions(tenant, company);
        Guid orderId, restrictedId;
        using (var seed = factory.CreateObjectSpace(options))
        {
            var restricted = seed.CreateObject<RestrPerson>();
            var order = seed.CreateObject<RestrOrder>();
            order.Person = seed.CreateObject<RestrPerson>();
            await seed.CommitChangesAsync();
            (orderId, restrictedId) = (order.Id, restricted.Id);
        }
        using (var sys = factory.CreateSystemObjectSpace("apply restriction", SpoTenantScope.ForTenant(tenant)))
            Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(restrictedId), "fixture restriction"));

        using var writer = factory.CreateObjectSpace(options);
        var orderToRemove = Assert.IsType<RestrOrder>(await writer.GetObjectByKeyAsync<RestrOrder>(orderId));
        var line = writer.CreateObject<RestrOrderLine>();
        line.Order = orderToRemove;
        writer.Delete(orderToRemove);
        writer.Purge(orderToRemove);
        await Assert.ThrowsAsync<SpoReferencedObjectException>(() => writer.CommitChangesAsync());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOverrideAuditsTheProposedPathAndLocksOnlyToSealAValue(bool seal)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));
        var trace = new RecordingTrace();
        using var factory = CreateFactory(clock, trace);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        Guid personId, orderId;
        using (var seed = factory.CreateObjectSpace(UserOptions(tenant, company)))
        {
            var person = seed.CreateObject<RestrPerson>();
            var order = seed.CreateObject<RestrOrder>();
            order.Person = person;
            await seed.CommitChangesAsync();
            (personId, orderId) = (person.Id, order.Id);
        }
        using var sys = factory.CreateSystemObjectSpace("case review", SpoTenantScope.ForTenant(tenant));
        Assert.True(await sys.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(personId), "fixture restriction"));
        var orderToUse = Assert.IsType<RestrOrder>(await sys.GetObjectByKeyAsync<RestrOrder>(orderId));
        var line = sys.CreateObject<RestrOrderLine>();
        sys.SetCompanyOf(line, company);
        line.Order = orderToUse;
        if (seal)
            line.Recipient = "fixture recipient";

        trace.Clear();
        using (sys.PersonalData.OverrideRestriction("authorised review"))
            await sys.CommitChangesAsync();

        var reads = trace.Entries.Count(entry => entry.Id == SpoTraceEvent.CommandFinish
            && entry.Command is { Operation: SpoTraceOperation.Get, Entity: { } entity, Sql: { } sql }
            && entity == typeof(RestrOrder).FullName && sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
            && sql.Contains(nameof(RestrOrder), StringComparison.OrdinalIgnoreCase)
            && sql.Contains(nameof(RestrOrder.Person), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(seal ? 1 : 0, reads);
        var audit = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyRestrict).ToListAsync();
        Assert.Contains(audit, item => item.Reason == "override: authorised review");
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

    [ConformanceTheory]
    [InlineData("update", true)]
    [InlineData("update", false)]
    [InlineData("delete", true)]
    [InlineData("purge links", true)]
    public async Task ARestrictionCommittedJustBeforeTheWriteTransactionStopsTheSetStatement(string statement, bool async)
    {
        Action? restrict = null;
        var inner = NewProvider();
        Action onBegin = () =>
        {
            var once = restrict;
            restrict = null;
            once?.Invoke();
        };
        ISpoProvider wrapped = inner is IMicrosecondTimestamps
            ? new CommitRetryTests.MicrosecondWriteFaultProvider(inner, onBegin)
            : new CommitRetryTests.WriteFaultProvider(inner, onBegin);
        using var factory = CreateFactory(new FixedClock(new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero)),
            audit: statement != "purge links", wrapped: wrapped); // a set statement never removes the link rows of an audited class
        var tenant = Guid.CreateVersion7();
        var options = UserOptions(tenant, Guid.CreateVersion7());
        Guid personId;
        using (var setup = factory.CreateObjectSpace(options))
        {
            var person = setup.CreateObject<RestrPerson>();
            var order = setup.CreateObject<RestrOrder>();
            order.Person = person;
            var tag = setup.CreateObject<RestrTag>();
            person.Tags.Add(tag);
            await setup.CommitChangesAsync();
            personId = person.Id;
            if (statement == "purge links")
            {
                setup.Delete(tag);
                await setup.CommitChangesAsync();
            }
        }
        using var space = factory.CreateObjectSpace(options);
        restrict = () =>
        {
            using var system = factory.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenant));
            Assert.True(system.PersonalData.RestrictSubject<RestrPerson>(new SpoKeyValue(personId), "disputed"));
        };

        var error = await Assert.ThrowsAsync<SpoSubjectRestrictedException>(async () => _ = (statement, async) switch
        {
            ("update", true) => await space.Query<RestrOrder>().ExecuteUpdateAsync(s => s.Set(o => o.Total, 777)),
            ("update", false) => space.Query<RestrOrder>().ExecuteUpdate(s => s.Set(o => o.Total, 777)),
            ("delete", _) => await space.Query<RestrOrder>().ExecuteDeleteAsync(),
            _ => await space.Query<RestrTag>().OnlyDeleted().ExecuteDeleteAsync(purge: true),
        });

        Assert.Equal(SpoSubjectRestrictedException.ErrorCode, error.Code);
        using var read = factory.CreateObjectSpace(options);
        Assert.Equal(0, (await read.Query<RestrOrder>().SingleAsync()).Total);
        Assert.Equal(1, await read.Query<RestrTag>().IncludeDeleted().CountAsync());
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

    [ConformanceTheory]
    [InlineData(SpoWriteOperation.Update, false)]
    [InlineData(SpoWriteOperation.Update, true)]
    [InlineData(SpoWriteOperation.Delete, false)]
    [InlineData(SpoWriteOperation.Delete, true)]
    [InlineData(SpoWriteOperation.Purge, false)]
    [InlineData(SpoWriteOperation.Purge, true)]
    public async Task KnownBulkRestrictionRefusesBeforeOpeningAWriteTransaction(SpoWriteOperation operation, bool useAsync)
    {
        var queried = new List<string>();
        var starts = 0;
        var queriesAtBegin = 0;
        void OnBegin()
        {
            starts++;
            queriesAtBegin = queried.Count;
        }
        void OnQuery(SpoQuery query) => queried.Add(query.Table.Name);
        var provider = NewProvider();
        var wrapped = provider is IMicrosecondTimestamps
            ? new CommitRetryTests.MicrosecondWriteFaultProvider(provider, OnBegin, OnQuery)
            : new CommitRetryTests.WriteFaultProvider(provider, OnBegin, OnQuery);
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFactory(clock, audit: false, wrapped: wrapped);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var options = UserOptions(tenant, company);
        using var seed = factory.CreateObjectSpace(options);
        var person = seed.CreateObject<RestrPerson>();
        person.Name = "restricted";
        seed.CommitChanges();
        if (operation == SpoWriteOperation.Update)
        {
            // With a warm, unrestricted cache, the write must still consult stored state after beginning its transaction.
            using var unrestricted = factory.CreateObjectSpace(options);
            var rows = unrestricted.Query<RestrPerson>().Where(row => row.Id == person.Id);
            var updated = useAsync
                ? await rows.ExecuteUpdateAsync(s => s.Set(row => row.Name, "allowed"))
                : rows.ExecuteUpdate(s => s.Set(row => row.Name, "allowed"));
            Assert.Equal(1, updated);
            Assert.Contains("spo_subject_state", queried.Skip(queriesAtBegin));
        }
        using (var sys = factory.CreateSystemObjectSpace("restrict subject", SpoTenantScope.ForTenant(tenant)))
            sys.PersonalData.RestrictSubject<RestrPerson>(new SpoKeyValue(person.Id), "hold");

        using var space = factory.CreateObjectSpace(options);
        var query = space.Query<RestrPerson>().Where(row => row.Id == person.Id);
        if (operation == SpoWriteOperation.Purge)
            query = query.OnlyDeleted();
        var before = starts;
        if (useAsync)
        {
            Task<int> WriteAsync() => operation == SpoWriteOperation.Update
                ? query.ExecuteUpdateAsync(s => s.Set(row => row.Name, "changed"))
                : query.ExecuteDeleteAsync(purge: operation == SpoWriteOperation.Purge);
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(WriteAsync);
            Assert.Equal(before, starts);
            await space.ExecuteInTransactionAsync(async _ =>
            {
                await Assert.ThrowsAsync<SpoSubjectRestrictedException>(WriteAsync);
            });
        }
        else
        {
            int Write() => operation == SpoWriteOperation.Update
                ? query.ExecuteUpdate(s => s.Set(row => row.Name, "changed"))
                : query.ExecuteDelete(purge: operation == SpoWriteOperation.Purge);
            Assert.Throws<SpoSubjectRestrictedException>(() => Write());
            Assert.Equal(before, starts);
            space.ExecuteInTransaction(_ => { Assert.Throws<SpoSubjectRestrictedException>(() => Write()); });
        }
        Assert.Equal(before + 1, starts);
    }

    [ConformanceFact]
    public async Task BulkOnAnUnrelatedClassExecutesOnlyItsUpdate()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero));
        var trace = new RecordingTrace();
        using var factory = CreateFactory(clock, trace, audit: false);
        var options = UserOptions(Guid.CreateVersion7(), Guid.CreateVersion7());
        Guid priceId;
        await using (var seed = factory.CreateObjectSpace(options))
        {
            var price = seed.CreateObject<RestrPrice>();
            price.Amount = 10;
            await seed.CommitChangesAsync();
            priceId = price.Id;
        }
        await using var writer = factory.CreateObjectSpace(options);
        trace.Clear();

        var changed = await writer.Query<RestrPrice>().Where(price => price.Id == priceId)
            .ExecuteUpdateAsync(set => set.Set(price => price.Amount, 20));

        Assert.Equal(1, changed);
        var statement = Assert.Single(trace.Entries, entry => entry.Id == SpoTraceEvent.CommandFinish && entry.Command is not null);
        Assert.Contains("UPDATE", statement.Command!.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("spo_subject_state", statement.Command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(20, (await writer.GetObjectByKeyAsync<RestrPrice>(priceId))!.Amount);
    }

    [ConformanceFact]
    public async Task ConcurrentFirstRestrictionsEachAdvanceTheTenantVersion()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero));
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        using var firstFactory = CreateFactory(clock, audit: false);
        using var secondFactory = CreateFactory(clock, audit: false);
        Guid firstId, secondId;
        await using (var seed = firstFactory.CreateObjectSpace(UserOptions(tenant, company)))
        {
            var first = seed.CreateObject<RestrPerson>();
            first.Name = "First person";
            var second = seed.CreateObject<RestrPerson>();
            second.Name = "Second person";
            await seed.CommitChangesAsync();
            (firstId, secondId) = (first.Id, second.Id);
        }
        await using var firstSpace = firstFactory.CreateSystemObjectSpace("first restriction", SpoTenantScope.ForTenant(tenant));
        await using var secondSpace = secondFactory.CreateSystemObjectSpace("second restriction", SpoTenantScope.ForTenant(tenant));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstWrite = Restrict(firstSpace, firstId);
        var secondWrite = Restrict(secondSpace, secondId);

        ready.SetResult();
        var results = await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(results, result => Assert.True(result));
        Assert.Equal(2L, Convert.ToInt64(Db.Scalar("SELECT MAX(\"state_version\") FROM \"spo_subject_state\""),
            System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(await firstSpace.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(firstId), "repeat hold"));
        Assert.False(await secondSpace.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(secondId), "repeat hold"));

        async Task<bool> Restrict(ISpoObjectSpace space, Guid id)
        {
            await ready.Task;
            return await space.PersonalData.RestrictSubjectAsync<RestrPerson>(new SpoKeyValue(id), "hold");
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkUpdateOrdersItsWriteWithAConcurrentRestriction(bool beforeGuard)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.Zero));
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var provider = NewProvider();
        var sqlite = provider.Name == "SQLite";
        using var starting = new ManualResetEventSlim();
        void MarkBeginning() => starting.Set();
        var observedProvider = provider is IMicrosecondTimestamps
            ? new CommitRetryTests.MicrosecondWriteFaultProvider(provider, MarkBeginning)
            : new CommitRetryTests.WriteFaultProvider(provider, MarkBeginning);
        using var other = CreateFactory(clock, audit: false, wrapped: observedProvider);
        await using var restricting = other.CreateSystemObjectSpace("restrict subject", SpoTenantScope.ForTenant(tenant));
        var personId = Guid.Empty;
        Task<bool>? restriction = null;
        var trace = new AfterRestrictionSnapshot(beforeGuard, hasGuard =>
        {
            bool Restrict() => restricting.PersonalData.RestrictSubject<RestrPerson>(new SpoKeyValue(personId), "hold");
            var waitsForWriter = sqlite || hasGuard;
            restriction = waitsForWriter ? Task.Run(Restrict) : Task.FromResult(Restrict());
            if (waitsForWriter && !starting.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The restricting connection did not reach its transaction.");
        });
        using var factory = CreateFactory(clock, trace, audit: false);
        var options = UserOptions(tenant, company);
        await using (var seed = factory.CreateObjectSpace(options))
        {
            var person = seed.CreateObject<RestrPerson>();
            person.Name = "initial";
            await seed.CommitChangesAsync();
            personId = person.Id;
        }
        Assert.NotNull(await restricting.GetObjectByKeyAsync<RestrPerson>(personId));
        starting.Reset();

        await using var writer = factory.CreateObjectSpace(options);
        trace.IsActive = true;
        var changed = 0;
        var error = await Record.ExceptionAsync(async () =>
        {
            changed = await writer.Query<RestrPerson>().Where(person => person.Id == personId)
                .ExecuteUpdateAsync(set => set.Set(person => person.Name, "bulk update"));
        });

        Assert.True(trace.Observed);
        Assert.Null(trace.Failure);
        Assert.True(await Assert.IsAssignableFrom<Task<bool>>(restriction));
        Assert.Equal(!sqlite, trace.GuardObserved);
        var restrictionWins = !sqlite && beforeGuard;
        if (restrictionWins)
        {
            Assert.IsType<SpoSubjectRestrictedException>(error);
            Assert.Equal(0, changed);
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(1, changed);
        }
        await using var inspect = factory.CreateObjectSpace(options);
        Assert.Equal(restrictionWins ? "initial" : "bulk update", (await inspect.GetObjectByKeyAsync<RestrPerson>(personId))!.Name);
    }

    [ConformanceFact]
    public void SubjectMembershipKeepsEachAttachmentClassAndItsReference()
    {
        var model = new SpoModelBuilder().AddModule<SubjectAttachmentModule>()
            .UseFileStorage<RestrFileStores>(files => files.AddDatabase(RestrFileStores.Database).Default(RestrFileStores.Database))
            .Build(NewProvider());

        var membership = model.SubjectPaths.MembershipOf(AttachmentSubject.SpoMetadata.Id);
        Assert.Collection(membership,
            correspondence =>
            {
                Assert.Equal(SubjectCorrespondence.SpoMetadata.Id, correspondence.Holder.Metadata.Id);
                Assert.Equal("AttachmentSubject-Correspondence", Assert.Single(correspondence.Hops).Association.AssociationName);
            },
            receipt =>
            {
                Assert.Equal(SubjectReceipt.SpoMetadata.Id, receipt.Holder.Metadata.Id);
                Assert.Equal("AttachmentSubject-Receipt", Assert.Single(receipt.Hops).Association.AssociationName);
            });
    }

    [ConformanceFact]
    public void AnInheritedFileReferenceIsOneAssociationInTheWholeHierarchy()
    {
        var model = new SpoModelBuilder().AddModule<SubjectContractModule>()
            .UseFileStorage<RestrFileStores>(files => files.AddDatabase(RestrFileStores.Database).Default(RestrFileStores.Database))
            .Build(NewProvider());

        var declared = Assert.Single(model.FindEntity(typeof(SubjectContract))!.Metadata.Associations);
        var inherited = Assert.Single(model.FindEntity(typeof(SubjectLease))!.Metadata.Associations);

        // Re-encryption after a changed reference finds the hop of a path in the changed class by this object.
        Assert.True(declared.IsAggregated);
        Assert.Same(declared, inherited);
    }

    private enum RestrFileStores { Database }

    private ISpoObjectSpaceFactory CreateFileFactory(FixedClock clock, ISpoTrace? trace = null, bool hierarchies = false)
    {
        var builder = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .UseTenantMode()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .UseFileStorage<RestrFileStores>(files => files.AddDatabase(RestrFileStores.Database).Default(RestrFileStores.Database));
        if (hierarchies)
            builder.AddModule<SubjectRestrictionHierarchyModule>();
        else
            builder.AddModule<SubjectRestrictionFilesModule>().UseCompanyMode();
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
                o.UseAuditAccess(new AllowAllAuditAccess());
            }));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnrelatedRowsCanBeSavedWhenAnotherClassInTheirHierarchyHasASubjectPath(bool derived)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero));
        using var factory = CreateFileFactory(clock, hierarchies: true);
        var tenant = Guid.CreateVersion7();
        var user = new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b => { b.TenantId = tenant; b.UserId = "clerk"; }),
        };
        Guid heldId, fileId;
        using (var setup = factory.CreateObjectSpace(user))
        {
            heldId = setup.CreateObject<RestrSharedSubject>().Id;
            using var body = new MemoryStream("photo"u8.ToArray());
            if (derived)
            {
                var other = setup.CreateObject<RestrSharedSubject>();
                var attachment = await SpoFileBase.CreateFromStreamAsync<RestrLinkedFile>(setup, body, "photo.txt", CancellationToken.None);
                attachment.Person = other;
                fileId = attachment.Id;
            }
            else
            {
                var other = setup.CreateObject<RestrSharedSubject>();
                other.Photo = await SpoFile.FromStreamAsync(setup, body, "photo.txt");
                fileId = other.Photo.Id;
            }
            await setup.CommitChangesAsync();
        }

        using (var system = factory.CreateSystemObjectSpace("processing hold", SpoTenantScope.ForTenant(tenant)))
            Assert.True(await system.PersonalData.RestrictSubjectAsync<RestrSharedSubject>(new SpoKeyValue(heldId), "case open"));

        using (var edit = factory.CreateObjectSpace(user))
        {
            var file = derived ? await edit.GetObjectByKeyAsync<RestrLinkedFile>(fileId)
                : await edit.GetObjectByKeyAsync<SpoFile>(fileId);
            Assert.NotNull(file);
            file.FileName = "updated.txt";
            await edit.CommitChangesAsync();
        }
        using var check = factory.CreateObjectSpace(user);
        Assert.Equal("updated.txt", (await check.GetObjectByKeyAsync<SpoFile>(fileId))!.FileName);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestrictionCoversOwnedFilesAndExcludedOrFileOnlyRelatedRows(bool useAsync)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero));
        var trace = new CountingTrace();
        using var factory = CreateFileFactory(clock, trace);
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var userOpts = UserOptions(tenant, company);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==");

        Guid personId, photoId, avatarId, noteId, docId, docFileId;
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var person = space.CreateObject<RestrFilePerson>();
            person.Name = "Alice";
            person.Photo = SpoFile.FromStream(space, new MemoryStream("photo"u8.ToArray()), "photo.txt");
            person.Avatar = SpoImage.FromStream(space, new MemoryStream(png), "avatar.png");

            var note = space.CreateObject<RestrExcludedNote>();
            note.Person = person;
            note.InternalCode = "SECRET-1";
            note.Label = "initial";

            var doc = space.CreateObject<RestrPersonalDoc>();
            doc.Person = person;
            doc.Title = "contract";
            doc.Document = SpoFile.FromStream(space, new MemoryStream("doc-body"u8.ToArray()), "contract.txt");

            if (useAsync)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();

            personId = person.Id;
            photoId = person.Photo.Id;
            avatarId = person.Avatar.Id;
            noteId = note.Id;
            docId = doc.Id;
            docFileId = doc.Document.Id;
        }

        // Warm cache while unrestricted: a plain save on an unrelated note runs 0 restriction queries.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var note = space.GetObjectByKey<RestrExcludedNote>(new SpoKeyValue(noteId))!;
            note.Label = "before-restrict";
            space.CommitChanges();

            note.Label = "before-restrict-2";
            trace.Reset();
            if (useAsync)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
            Assert.Equal(0, trace.QueryCount);
        }

        // Restrict the person.
        using (var sys = factory.CreateSystemObjectSpace("restrict-files", SpoTenantScope.ForTenant(tenant)))
        {
            if (useAsync)
                await sys.PersonalData.RestrictSubjectAsync<RestrFilePerson>(new SpoKeyValue(personId), "hold");
            else
                sys.PersonalData.RestrictSubject<RestrFilePerson>(new SpoKeyValue(personId), "hold");
        }

        // 1. Direct rename / change / delete / purge on owned SpoFile and SpoImage must fail with SPO1482.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var photo = space.GetObjectByKey<SpoFile>(new SpoKeyValue(photoId))!;
            photo.FileName = "renamed.txt";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var avatar = space.GetObjectByKey<SpoImage>(new SpoKeyValue(avatarId))!;
            avatar.FileName = "renamed.png";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var photo = space.GetObjectByKey<SpoFile>(new SpoKeyValue(photoId))!;
            space.Delete(photo);
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var photo = space.GetObjectByKey<SpoFile>(new SpoKeyValue(photoId))!;
            space.Delete(photo);
            space.Purge(photo);
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var docFile = space.GetObjectByKey<SpoFile>(new SpoKeyValue(docFileId))!;
            docFile.FileName = "tampered.txt";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var person = space.GetObjectByKey<RestrFilePerson>(new SpoKeyValue(personId))!;
            person.Photo = SpoFile.FromStream(space, new MemoryStream("replacement"u8.ToArray()), "new.txt");
            await AssertRestrictedAsync(useAsync, space);
        }

        // 2. Related class with only ExportExclude = true personal data must fail on update, insert, delete, and bulk.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var note = space.GetObjectByKey<RestrExcludedNote>(new SpoKeyValue(noteId))!;
            note.Label = "edited";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var extra = space.CreateObject<RestrExcludedNote>();
            extra.Person = space.GetObjectByKey<RestrFilePerson>(new SpoKeyValue(personId));
            extra.Label = "inserted";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ex = useAsync
                ? await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<RestrExcludedNote>().ExecuteUpdateAsync(s => s.Set(n => n.Label, "bulk")))
                : Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<RestrExcludedNote>().ExecuteUpdate(s => s.Set(n => n.Label, "bulk")));
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 3. Related class whose only personal data is a file property must fail on update, insert, and bulk.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var doc = space.GetObjectByKey<RestrPersonalDoc>(new SpoKeyValue(docId))!;
            doc.Title = "edited";
            await AssertRestrictedAsync(useAsync, space);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ex = useAsync
                ? await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<RestrPersonalDoc>().ExecuteUpdateAsync(s => s.Set(d => d.Title, "bulk")))
                : Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<RestrPersonalDoc>().ExecuteUpdate(s => s.Set(d => d.Title, "bulk")));
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 4. Bulk ExecuteUpdate on SpoFile / SpoImage must fail while a file-owning subject is restricted.
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ex = useAsync
                ? await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<SpoFile>().ExecuteUpdateAsync(s => s.Set(f => f.MimeType, "application/octet-stream")))
                : Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<SpoFile>().ExecuteUpdate(s => s.Set(f => f.MimeType, "application/octet-stream")));
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }
        using (var space = factory.CreateObjectSpace(userOpts))
        {
            var ex = useAsync
                ? await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<SpoImage>().ExecuteUpdateAsync(s => s.Set(f => f.MimeType, "application/octet-stream")))
                : Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.MimeType, "application/octet-stream")));
            Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
        }

        // 5. System override allows modifying both owned files and excluded/file-only related rows.
        using (var sys = factory.CreateSystemObjectSpace("override-files", SpoTenantScope.ForTenant(tenant)))
        using (sys.PersonalData.OverrideRestriction("legal-fix"))
        {
            var photo = sys.GetObjectByKey<SpoFile>(new SpoKeyValue(photoId))!;
            photo.FileName = "approved.txt";
            var note = sys.GetObjectByKey<RestrExcludedNote>(new SpoKeyValue(noteId))!;
            note.Label = "approved";
            if (useAsync)
                await sys.CommitChangesAsync();
            else
                sys.CommitChanges();
        }
    }

    private static async Task AssertRestrictedAsync(bool useAsync, ISpoObjectSpace space)
    {
        var ex = useAsync
            ? await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoSubjectRestrictedException>(() => space.CommitChanges());
        Assert.Equal(SpoSubjectRestrictedException.ErrorCode, ex.Code);
    }
}
