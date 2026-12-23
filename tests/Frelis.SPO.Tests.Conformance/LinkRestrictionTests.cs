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
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f174c001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoCompanyOwned]
public sealed partial class LrPerson : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)]
    [SpoGdpr(Purpose = "lr.contact", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoAssociation("LrPerson-Tags")]
    public SpoCollection<LrTag> Tags => GetCollection<LrTag>(nameof(Tags));

    [SpoAssociation("LrPerson-Keeps")]
    public SpoCollection<LrKeep> Keeps => GetCollection<LrKeep>(nameof(Keeps));
}

/// <summary>A class without soft delete on the far end of two links.</summary>
[SpoEntity("f174c001-0000-0000-0000-000000000002")]
[SpoCompanyOwned]
[SpoSoftDelete(false)]
public sealed partial class LrTag : SPOBaseObject
{
    [SpoField(1)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(2), SpoAssociation("LrGroup-Tags")]
    public partial LrGroup? Group { get; set; }

    [SpoAssociation("LrPerson-Tags")]
    public SpoCollection<LrPerson> People => GetCollection<LrPerson>(nameof(People));

    [SpoAssociation("LrOrder-Tags")]
    public SpoCollection<LrOrder> Orders => GetCollection<LrOrder>(nameof(Orders));

    [SpoAssociation("LrLine-Tags")]
    public SpoCollection<LrLine> Lines => GetCollection<LrLine>(nameof(Lines));
}

/// <summary>A class with soft delete on the far end of a link: only a purge removes its link rows.</summary>
[SpoEntity("f174c001-0000-0000-0000-000000000003")]
[SpoCompanyOwned]
public sealed partial class LrKeep : SPOBaseObject
{
    [SpoField(1)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("LrPerson-Keeps")]
    public SpoCollection<LrPerson> People => GetCollection<LrPerson>(nameof(People));
}

/// <summary>A row of a person's set (one hop) that has links of its own.</summary>
[SpoEntity("f174c001-0000-0000-0000-000000000004")]
[SpoCompanyOwned]
public sealed partial class LrOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("LrPerson-Orders")]
    public partial LrPerson? Person { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "lr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract)]
    public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    [SpoAssociation("LrOrder-Tags")]
    public SpoCollection<LrTag> Tags => GetCollection<LrTag>(nameof(Tags));
}

/// <summary>A row of a person's set two hops away.</summary>
[SpoEntity("f174c001-0000-0000-0000-000000000006")]
[SpoCompanyOwned]
public sealed partial class LrLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("LrOrder-Lines")]
    public partial LrOrder? Order { get; set; }

    [SpoField(2)]
    [SpoGdpr(Purpose = "lr.shipping", Retention = "P1Y", LegalBasis = SpoLegalBasis.Contract)]
    public string? Recipient { get => field; set => SetPropertyValue(nameof(Recipient), ref field, value); }

    [SpoAssociation("LrLine-Tags")]
    public SpoCollection<LrTag> Tags => GetCollection<LrTag>(nameof(Tags));
}

/// <summary>Owns tags, so its delete cascades to them.</summary>
[SpoEntity("f174c001-0000-0000-0000-000000000005")]
[SpoCompanyOwned]
[SpoSoftDelete(false)]
public sealed partial class LrGroup : SPOBaseObject
{
    [SpoField(1)]
    public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("LrGroup-Tags"), SpoAggregated]
    public partial SpoCollection<LrTag> Tags { get; }
}

public sealed class LinkRestrictionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [LrPerson.SpoMetadata, LrTag.SpoMetadata, LrKeep.SpoMetadata, LrOrder.SpoMetadata, LrLine.SpoMetadata, LrGroup.SpoMetadata];
}

[SpoEntity("f174c001-0000-0000-0000-000000000011")]
[SpoSoftDelete(false)]
public sealed partial class LrPlainItem : SPOBaseObject
{
    [SpoAssociation("LrPlain-Link")]
    public SpoCollection<LrPlainLabel> Labels => GetCollection<LrPlainLabel>(nameof(Labels));
}

[SpoEntity("f174c001-0000-0000-0000-000000000012")]
[SpoSoftDelete(false)]
public sealed partial class LrPlainLabel : SPOBaseObject
{
    [SpoAssociation("LrPlain-Link")]
    public SpoCollection<LrPlainItem> Items => GetCollection<LrPlainItem>(nameof(Items));
}

public sealed class LinkRestrictionPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LrPlainItem.SpoMetadata, LrPlainLabel.SpoMetadata];
}

/// <summary>
/// A hard delete of the far end of a many-to-many link removes the link rows of a restricted person's set, so it is refused like every other
/// change of that set (D-94, SPO1482).
/// </summary>
public abstract class LinkRestrictionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static async Task AssertRefused(Func<Task> commit) =>
        Assert.Equal(SpoSubjectRestrictedException.ErrorCode, (await Assert.ThrowsAsync<SpoSubjectRestrictedException>(commit)).Code);

    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        private static readonly byte[] Root = [.. Enumerable.Range(71, 32).Select(static i => (byte)i)];
        public byte[]? GetRootKey(Guid tenantId) => Root;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(Root);
    }

    private sealed class AllowAllAuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class QueryCounter : ISpoTrace
    {
        private int queries;
        public int Queries => queries;
        public bool IsActive => true;
        public void CommandStart(SpoTraceCommand command)
        {
            if (command.Operation == SpoTraceOperation.Query)
                Interlocked.Increment(ref queries);
        }
        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent @event, SpoTraceCommand? command, Type exceptionType) { }
        public void Message(SpoTraceEvent @event, string message) { }
        public void Reset() => Interlocked.Exchange(ref queries, 0);
    }

    private sealed record Ids(Guid Alice, Guid Bob, Guid Order, Guid Shared, Guid OrderTag, Guid BobTag, Guid FreeTag, Guid Keep, Guid Group, Guid LineTag);

    private sealed class Setup(ISpoObjectSpaceFactory factory, FixedClock clock) : IDisposable
    {
        public ISpoObjectSpaceFactory Factory { get; } = factory;
        public FixedClock Clock { get; } = clock;
        public Guid Tenant { get; } = Guid.CreateVersion7();
        public Guid Company { get; } = Guid.CreateVersion7();

        public ISpoObjectSpace Open() => Factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = Tenant; c.CurrentCompanyId = Company; }),
        });

        public ISpoObjectSpace System() => Factory.CreateSystemObjectSpace("dpo", SpoTenantScope.ForTenant(Tenant));

        public async Task Restrict(Guid person)
        {
            using (var sys = System())
                Assert.True(await sys.PersonalData.RestrictSubjectAsync<LrPerson>(new SpoKeyValue(person), "hold"));
            Clock.Advance(TimeSpan.FromMinutes(1)); // past the state cache of a second layer (the middle tier's)
        }

        public void Dispose() => Factory.Dispose();
    }

    // Without audit for the bulk statements: a bulk delete of a class with an audited link is refused anyway (SPO1383).
    private Setup Create(ISpoTrace? trace = null, bool audit = true)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero));
        var builder = new SpoModelBuilder().UseTimeProvider(clock).AddModule<LinkRestrictionModule>().UseTenantMode().UseCompanyMode();
        if (audit)
            builder.UseAudit(SpoAuditLevel.Values, a => a.NoSeals());
        if (trace is not null)
            builder.UseTrace(trace);
        var factory = Db.CreateFactory(builder.Define(), o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot());
            if (audit)
                o.UseAuditAccess(new AllowAllAuditAccess());
        });
        return new Setup(factory, clock);
    }

    private static async Task<Ids> Seed(Setup setup)
    {
        using var space = setup.Open();
        var alice = space.CreateObject<LrPerson>();
        alice.Name = "Alice";
        var bob = space.CreateObject<LrPerson>();
        bob.Name = "Bob";
        var order = space.CreateObject<LrOrder>();
        order.Person = alice;
        order.Note = "door";
        var group = space.CreateObject<LrGroup>();
        var shared = space.CreateObject<LrTag>();
        shared.Label = "shared";
        shared.Group = group;
        var orderTag = space.CreateObject<LrTag>();
        orderTag.Label = "order";
        var bobTag = space.CreateObject<LrTag>();
        bobTag.Label = "bob";
        var freeTag = space.CreateObject<LrTag>();
        freeTag.Label = "free";
        var keep = space.CreateObject<LrKeep>();
        keep.Label = "keep";
        var line = space.CreateObject<LrLine>();
        line.Order = order;
        line.Recipient = "desk";
        var lineTag = space.CreateObject<LrTag>();
        lineTag.Label = "line";
        line.Tags.Add(lineTag);
        alice.Tags.Add(shared);
        bob.Tags.Add(shared);
        bob.Tags.Add(bobTag);
        order.Tags.Add(orderTag);
        alice.Keeps.Add(keep);
        await space.CommitChangesAsync();
        return new Ids(alice.Id, bob.Id, order.Id, shared.Id, orderTag.Id, bobTag.Id, freeTag.Id, keep.Id, group.Id, lineTag.Id);
    }

    private static async Task<T> Get<T>(ISpoObjectSpace space, Guid id)
        where T : SPOLiteObject => (await space.GetObjectByKeyAsync<T>(new SpoKeyValue(id)))!;

    // Alice still has the shared tag, her order its tag: no link row and no tag went.
    private static async Task AssertLinksKept(Setup setup, Ids ids)
    {
        using var space = setup.Open();
        var alice = await Get<LrPerson>(space, ids.Alice);
        await alice.Tags.LoadAsync();
        Assert.Equal(ids.Shared, Assert.Single(alice.Tags).Id);
        var order = await Get<LrOrder>(space, ids.Order);
        await order.Tags.LoadAsync();
        Assert.Equal(ids.OrderTag, Assert.Single(order.Tags).Id);
    }

    [ConformanceFact]
    public async Task HardDeleteOfATagLinkedToARestrictedPersonIsRefused()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        foreach (var id in new[] { ids.Shared, ids.OrderTag, ids.LineTag }) // linked to the person, and to rows of the person's set
        {
            using var space = setup.Open();
            space.Delete(await Get<LrTag>(space, id));
            await AssertRefused(() => space.CommitChangesAsync());
        }
        await AssertLinksKept(setup, ids);
    }

    [ConformanceFact]
    public async Task SynchronousHardDeleteIsRefused()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var space = setup.Open())
        {
            space.Delete(space.GetObjectByKey<LrTag>(new SpoKeyValue(ids.Shared))!);
            await AssertRefused(() =>
            {
                space.CommitChanges();
                return Task.CompletedTask;
            });
        }
        await AssertLinksKept(setup, ids);
    }

    [ConformanceFact]
    public async Task CascadedDeleteThatReachesALinkedTagIsRefused()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var space = setup.Open())
        {
            space.Delete(await Get<LrGroup>(space, ids.Group));
            await AssertRefused(() => space.CommitChangesAsync());
        }
        await AssertLinksKept(setup, ids);
    }

    [ConformanceFact]
    public async Task DeleteInsideATransactionBlockIsRefused()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var space = setup.Open())
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                space.Delete(await Get<LrTag>(space, ids.Shared));
                await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
            });
        }
        await AssertLinksKept(setup, ids);
    }

    [ConformanceFact]
    public async Task SoftDeleteKeepsTheLinkRowsAndIsAllowedButPurgeIsRefused()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var space = setup.Open())
        {
            space.Delete(await Get<LrKeep>(space, ids.Keep));
            await space.CommitChangesAsync();
        }
        using (var space = setup.Open())
        {
            var keep = await space.Query<LrKeep>().OnlyDeleted().SingleAsync(k => k.Id == ids.Keep);
            space.Purge(keep);
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.CommitChangesAsync());
        }
        using (var space = setup.Open())
        {
            var keep = await space.Query<LrKeep>().OnlyDeleted().SingleAsync(k => k.Id == ids.Keep);
            space.Restore(keep);
            await space.CommitChangesAsync();
            var alice = await Get<LrPerson>(space, ids.Alice);
            await alice.Keeps.LoadAsync();
            Assert.Single(alice.Keeps);
        }
    }

    [ConformanceFact]
    public async Task BulkDeleteIsRefused()
    {
        using var setup = Create(audit: false);
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var space = setup.Open())
        {
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<LrTag>().Where(t => t.Id == ids.Shared).ExecuteDeleteAsync());
            Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<LrTag>().Where(t => t.Id == ids.OrderTag).ExecuteDelete());
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<LrTag>().Where(t => t.Id == ids.LineTag).ExecuteDeleteAsync());
            // One matching row with such a link refuses the whole statement.
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<LrTag>().ExecuteDeleteAsync());
        }
        await AssertLinksKept(setup, ids);

        using var sys = setup.System();
        using (sys.PersonalData.OverrideRestriction("court order"))
            Assert.Equal(1, await sys.Query<LrTag>().Where(t => t.Id == ids.OrderTag).ExecuteDeleteAsync());
    }

    [ConformanceFact]
    public async Task BulkSoftDeleteIsAllowedButBulkPurgeIsRefused()
    {
        using var setup = Create(audit: false);
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using var space = setup.Open();
        Assert.Equal(1, await space.Query<LrKeep>().Where(k => k.Id == ids.Keep).ExecuteDeleteAsync());
        await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => space.Query<LrKeep>().OnlyDeleted().ExecuteDeleteAsync(purge: true));
        Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<LrKeep>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(1, await space.Query<LrKeep>().OnlyDeleted().CountAsync());
    }

    [ConformanceFact]
    public async Task TagsOutsideTheRestrictedSetCanStillBeDeleted()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using var space = setup.Open();
        space.Delete(await Get<LrTag>(space, ids.FreeTag));
        space.Delete(await Get<LrTag>(space, ids.BobTag));
        await space.CommitChangesAsync();
        Assert.Equal(3, await space.Query<LrTag>().CountAsync()); // shared, order, line
    }

    [ConformanceFact]
    public async Task BulkDeleteOfTagsOutsideTheRestrictedSetRuns()
    {
        using var setup = Create(audit: false);
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using var space = setup.Open();
        Assert.Equal(2, await space.Query<LrTag>().Where(t => t.Id == ids.FreeTag || t.Id == ids.BobTag).ExecuteDeleteAsync());
    }

    [ConformanceFact]
    public async Task TheSameKeyInAnotherTenantCanStillBeDeleted()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);
        using var other = new Setup(setup.Factory, setup.Clock);
        Guid carl;
        using (var space = other.Open())
        {
            var person = space.CreateObject<LrPerson>();
            person.Name = "Carl";
            var tag = space.CreateObject<LrTag>();
            tag.OwnId = ids.Shared;
            var keep = space.CreateObject<LrPerson>();
            keep.Name = "Dora";
            keep.Tags.Add(tag);
            await space.CommitChangesAsync();
            carl = person.Id;
        }
        await other.Restrict(carl); // so the check runs in the other tenant too

        using (var space = other.Open())
        {
            space.Delete(await Get<LrTag>(space, ids.Shared));
            await space.CommitChangesAsync();
        }
        await AssertLinksKept(setup, ids);
    }

    [ConformanceFact]
    public async Task OverrideAllowsTheDeleteAndLiftAllowsItAgain()
    {
        using var setup = Create();
        var ids = await Seed(setup);
        await setup.Restrict(ids.Alice);

        using (var sys = setup.System())
        using (sys.PersonalData.OverrideRestriction("court order"))
        {
            sys.Delete(await Get<LrTag>(sys, ids.Shared));
            await sys.CommitChangesAsync();
            var audits = await sys.Audit.Query().ByKind(SpoAuditKind.PrivacyRestrict).ToListAsync();
            Assert.Contains(audits, a => a.Reason == "override: court order");
        }
        using (var sys = setup.System())
            await sys.PersonalData.LiftRestrictionAsync<LrPerson>(new SpoKeyValue(ids.Alice), "done");
        setup.Clock.Advance(TimeSpan.FromMinutes(1));

        using var space = setup.Open();
        space.Delete(await Get<LrTag>(space, ids.OrderTag));
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task OnlyAHardDeleteWhileSomebodyIsRestrictedRunsOneStatementPerLinkTableOfASubjectPath()
    {
        var trace = new QueryCounter();
        using var setup = Create(trace, audit: false);
        var ids = await Seed(setup);

        async Task<(int Commit, int Bulk)> Count(string label)
        {
            Guid first, second;
            using (var space = setup.Open())
            {
                var one = space.CreateObject<LrTag>();
                one.Label = label;
                var two = space.CreateObject<LrTag>();
                two.Label = label;
                await space.CommitChangesAsync();
                (first, second) = (one.Id, two.Id);
            }
            using var other = setup.Open();
            other.Delete(await Get<LrTag>(other, first));
            trace.Reset();
            await other.CommitChangesAsync();
            var commit = trace.Queries;
            trace.Reset();
            Assert.Equal(1, await other.Query<LrTag>().Where(t => t.Id == second).ExecuteDeleteAsync());
            return (commit, trace.Queries);
        }

        var open = await Count("open");
        await setup.Restrict(ids.Alice);
        using (var warm = setup.Open())
        {
            (await Get<LrTag>(warm, ids.FreeTag)).Label = "warm";
            await warm.CommitChangesAsync(); // reads the new state
        }
        var restricted = await Count("restricted");

        // Person-Tags, Order-Tags and Line-Tags lead from a tag into a person's set; Person-Keeps is another class's.
        Assert.Equal(open.Commit + 3, restricted.Commit);
        Assert.Equal(open.Bulk + 3, restricted.Bulk);
    }

    [ConformanceFact]
    public async Task AModelWithoutPersonalDataRunsNoStatementForALinkedHardDelete()
    {
        var trace = new QueryCounter();
        var model = new SpoModelBuilder().AddModule<LinkRestrictionPlainModule>().UseTrace(trace);
        using var factory = Db.CreateFactory(model.Define());
        Guid first, second;
        using (var space = factory.CreateObjectSpace())
        {
            var label = space.CreateObject<LrPlainLabel>();
            var one = space.CreateObject<LrPlainItem>();
            one.Labels.Add(label);
            var two = space.CreateObject<LrPlainLabel>();
            two.Items.Add(one);
            await space.CommitChangesAsync();
            (first, second) = (label.Id, two.Id);
        }
        using var other = factory.CreateObjectSpace();
        other.Delete(await Get<LrPlainLabel>(other, first));
        trace.Reset();
        await other.CommitChangesAsync();
        Assert.Equal(1, await other.Query<LrPlainLabel>().Where(l => l.Id == second).ExecuteDeleteAsync());
        Assert.Equal(0, trace.Queries);
    }
}
