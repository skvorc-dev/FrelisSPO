using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public interface IAuditFilteredRow
{
    string Name { get; set; }
    bool Visible { get; set; }
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de5")]
public partial class AuditIgnorableRoot : SPOLiteObject<Guid>, IAuditFilteredRow
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }
    [SpoGlobalFilter("visible", CanIgnore = true)]
    public static SpoFilter OnlyVisible { get; } = SpoFilter.FromLambda<AuditIgnorableRoot>(row => row.Visible);
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de6"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class AuditIgnorableChild : AuditIgnorableRoot
{
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de7")]
public partial class AuditMandatoryRoot : SPOLiteObject<Guid>, IAuditFilteredRow
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }
    [SpoGlobalFilter("visible")]
    public static SpoFilter OnlyVisible { get; } = SpoFilter.FromLambda<AuditMandatoryRoot>(row => row.Visible);
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de8"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class AuditMandatoryChild : AuditMandatoryRoot
{
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class AuditGlobalFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [AuditIgnorableRoot.SpoMetadata, AuditIgnorableChild.SpoMetadata, AuditMandatoryRoot.SpoMetadata, AuditMandatoryChild.SpoMetadata];
}

public abstract class AuditClassGateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class AuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission is SpoAuditPermission.Read or SpoAuditPermission.Decrypt);
    }

    private sealed class BaseReadFilter(bool currentRowAllowed) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.Id == HaDocument.SpoMetadata.Id
                ? currentRowAllowed ? SpoFilter.FromLambda<HaDocument>(d => d.Number == "after") : SpoFilter.False
                : null;
    }

    private ISpoObjectSpaceFactory Factory(bool currentRowAllowed)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyAssociationModule>().UseAudit(SpoAuditLevel.Reads, a => a.NoSeals());
        return Db.CreateFactory(builder.Define(), o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseAuditAccess(new AuditAccess());
            o.UseQueryFilter(new BaseReadFilter(currentRowAllowed));
        });
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InheritedReadRestrictionsApplyToOrdinaryHistoryAndReads(bool currentRowAllowed)
    {
        using var factory = Factory(currentRowAllowed);
        await factory.ActivateAsync();
        using var sys = factory.CreateSystemObjectSpace("class-gate-seed");
        var invoice = sys.CreateObject<HaInvoice>(Guid.NewGuid());
        invoice.Number = "before";
        await sys.CommitChangesAsync();
        invoice.Number = "after";
        await sys.CommitChangesAsync();
        var credit = sys.CreateObject<HaCreditNote>(Guid.NewGuid());
        credit.Number = "deleted";
        await sys.CommitChangesAsync();
        sys.Delete(credit);
        await sys.CommitChangesAsync();
        using var physical = factory.CreateSystemObjectSpace("class-gate-physical-read");
        Assert.NotNull(await physical.GetObjectByKeyAsync<HaInvoice>(invoice.Id));
        var invoiceEntries = await sys.Audit.Query().ByEntity<HaInvoice>().IncludeValues().ToListAsync();
        Assert.Contains(invoiceEntries, e => e.Kind == SpoAuditKind.Create && e.Values.Count != 0);
        var update = Assert.Single(invoiceEntries, e => e.Kind == SpoAuditKind.Update);
        Assert.Contains(await sys.Audit.Query().ByEntity<HaCreditNote>().ToListAsync(), e => e.Kind == SpoAuditKind.Delete);
        Assert.NotEmpty(await sys.Audit.ReadsOfAsync<HaInvoice>(invoice.Id));

        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "class-gate-auditor") });
        var visible = await space.GetObjectByKeyAsync<HaInvoice>(invoice.Id);
        Assert.Equal(currentRowAllowed, visible is not null);
        Assert.Empty(await space.Audit.Query().ByEntity<HaInvoice>().IncludeValues().Take(1).ToListAsync());
        Assert.Equal(0L, await space.Audit.Query().ByEntity<HaInvoice>().CountAsync());
        Assert.Empty(await space.Audit.Query().ByEntity<HaCreditNote>().ToListAsync());
        Assert.Empty(await space.Audit.ReadsOfAsync<HaInvoice>(invoice.Id));
        Assert.Empty(await space.Audit.ForObjectAsync(invoice));
        // An object of another ObjectSpace is refused, whether its row is visible here or not; one loaded here gives no state.
        var foreign = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.GetStateAtAsync(invoice, DateTime.UtcNow));
        Assert.Equal(SpoObjectSpaceException.NotTracked, foreign.Code);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.DecryptAsync(invoiceEntries));
        if (visible is not null)
        {
            Assert.Null(await space.Audit.GetStateAtAsync(visible, DateTime.UtcNow));
            await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.RevertAsync(visible, update.TransactionId, force: true));
            Assert.Equal("after", visible.Number);
        }
    }

    [ConformanceFact]
    public async Task DeclaredRawWriteTablesHonorInheritedReadRestrictionsEvenBelowAnUnrestrictedPrimaryClass()
    {
        using var factory = Factory(false);
        await factory.ActivateAsync();
        using var sys = factory.CreateSystemObjectSpace("class-gate-raw-seed");
        var tag = sys.CreateObject<HaTag>(Guid.NewGuid());
        tag.Label = "before";
        await sys.CommitChangesAsync();
        // The trusted declaration may be conservative; the audit records every named table under the first audited class.
        var options = new SpoSqlWriteOptions
        {
            Tables = [typeof(HaTag), typeof(HaCreditNote)], AcceptUnaudited = true, AcceptUnfiltered = true, Reason = "class-gate check"
        };
        Assert.Equal(1, sys.ExecuteSql($"UPDATE {SpoSql.Table<HaTag>()} SET {SpoSql.Identifier("Label")} = {"after"}", options));
        var entry = Assert.Single(await sys.Audit.Query().ByKind(SpoAuditKind.RawWrite).ToListAsync());
        Assert.Equal(HaTag.SpoMetadata.Id.Value, entry.EntityId);
        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "class-gate-auditor") });
        Assert.NotNull(await space.GetObjectByKeyAsync<HaTag>(tag.Id));
        var query = space.Audit.Query().ByKind(SpoAuditKind.RawWrite);
        Assert.Empty(await query.ToListAsync());
        Assert.Equal(0L, await query.CountAsync());
    }


    private sealed class RegisteredRootRestriction : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata metadata, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && metadata.Id == AuditIgnorableRoot.SpoMetadata.Id
                ? SpoFilter.FromLambda<AuditIgnorableRoot>(row => row.Name != "unavailable") : null;
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyMandatoryGlobalFiltersAndRegisteredRulesRestrictHistory(bool registeredRule)
    {
        var definition = new SpoModelBuilder().AddModule<AuditGlobalFilterModule>().UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        using var factory = Db.CreateFactory(definition, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseAuditAccess(new AuditAccess());
            if (registeredRule) o.UseQueryFilter(new RegisteredRootRestriction());
        });
        await factory.ActivateAsync();
        await Check<AuditIgnorableRoot>(factory, shouldSeeHistory: !registeredRule);
        await Check<AuditIgnorableChild>(factory, shouldSeeHistory: !registeredRule);
        await Check<AuditMandatoryRoot>(factory, shouldSeeHistory: false);
        await Check<AuditMandatoryChild>(factory, shouldSeeHistory: false);
    }

    private static async Task Check<T>(ISpoObjectSpaceFactory factory, bool shouldSeeHistory) where T : SPOLiteObject<Guid>, IAuditFilteredRow
    {
        using var sys = factory.CreateSystemObjectSpace("global-audit-filter-seed");
        var row = sys.CreateObject<T>(Guid.NewGuid());
        row.Name = "before";
        row.Visible = true;
        await sys.CommitChangesAsync();
        row.Name = "after";
        await sys.CommitChangesAsync();
        var update = Assert.Single(await sys.Audit.Query().ByEntity<T>().ByEntityKey(row.Id.ToString("D")).ByKind(SpoAuditKind.Update).IncludeValues().ToListAsync());
        using var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "global-filter-auditor") });
        var tracked = await reader.GetObjectByKeyAsync<T>(row.Id);
        Assert.NotNull(tracked); // This row is readable even when the class has a mandatory or registered row rule.
        var history = reader.Audit.Query().ByEntity<T>().ByEntityKey(row.Id.ToString("D"));
        Assert.Equal(shouldSeeHistory ? 2L : 0L, await history.CountAsync());
        Assert.Equal(shouldSeeHistory ? 2 : 0, (await history.ToListAsync()).Count);
        Assert.Equal(shouldSeeHistory ? 2 : 0, (await reader.Audit.ForObjectAsync(tracked)).Count);
        var snapshot = await reader.Audit.GetStateAtAsync(tracked, update.OccurredAtUtc.AddTicks(7));
        if (shouldSeeHistory)
        {
            Assert.NotNull(snapshot);
            Assert.Equal("after", snapshot.GetField(nameof(IAuditFilteredRow.Name))!.Value);
            Assert.Single(await reader.Audit.DecryptAsync([update]));
            await reader.Audit.RevertAsync(tracked, update.TransactionId, force: true);
            Assert.Equal("before", tracked.Name);
        }
        else
        {
            Assert.Null(snapshot);
            Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
                (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => reader.Audit.DecryptAsync([update]))).Code);
            Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
                (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => reader.Audit.RevertAsync(tracked, update.TransactionId, force: true))).Code);
        }
    }

}
