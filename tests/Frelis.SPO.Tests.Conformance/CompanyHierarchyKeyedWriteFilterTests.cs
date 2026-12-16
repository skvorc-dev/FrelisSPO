using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class CompanyHierarchyKeyedWriteFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = new("9743112a-0bf3-4ee2-aa29-80c2d2982f05");
    private static readonly Guid Company = new("7e1d1919-9db6-47c0-be79-c49f4b996862");

    private sealed class RefundFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == HwRefund.SpoMetadata.Id && operation is SpoOperation.Read or SpoOperation.Update or SpoOperation.Delete
                ? SpoFilter.FromLambda<HwRefund>(row => row.Days < 90)
                : null;
    }

    private SpoModel Model(bool tenantMode, bool filtered)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyWiringModule>().UseCompanyMode();
        if (tenantMode)
            builder.UseTenantMode();
        if (filtered)
            builder.UseQueryFilter(new RefundFilter());
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenCompany(bool tenantMode, bool filtered = true) =>
        Db.OpenObjectSpace(Model(tenantMode, filtered), SpoExecutionContext.Create(context =>
        {
            context.TenantId = tenantMode ? Tenant : null;
            context.CurrentCompanyId = Company;
        }));

    private (Guid Hidden, Guid Visible) Seed(bool tenantMode)
    {
        using var space = OpenCompany(tenantMode, filtered: false);
        var hidden = space.CreateObject<HwRefund>();
        (hidden.Number, hidden.Reason, hidden.Days) = ("pending", "late", 14);
        var visible = space.CreateObject<HwRefund>();
        (visible.Number, visible.Reason, visible.Days) = ("visible", "late", 12);
        space.CommitChanges();
        return (hidden.Id, visible.Id);
    }

    // Change the stored filter operand while leaving the tracked object and root's version as they were.
    private void Hide(Guid id) =>
        Db.Execute($"UPDATE \"HwRefund\" SET \"Days\" = 99 WHERE \"Id\" = {Db.GuidLiteral(id)} AND \"CompanyId\" = {Db.GuidLiteral(Company)}");

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheDerivedFilterRefusesAKeyedUpdateOfARootOrOwnColumn(bool tenantMode, bool ownColumn)
    {
        var (hidden, _) = Seed(tenantMode);
        using (var space = OpenCompany(tenantMode))
        {
            var refund = Assert.IsType<HwRefund>(space.GetObjectByKey<HwRefund>(hidden));
            Hide(hidden);
            if (ownColumn)
                refund.Days = 5;
            else
                refund.Number = "changed";
            Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        }

        using var check = OpenCompany(tenantMode, filtered: false);
        var stored = Assert.IsType<HwRefund>(check.GetObjectByKey<HwRefund>(hidden));
        Assert.Equal(("pending", 99), (stored.Number, stored.Days));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDerivedFilterRefusesAKeyedDelete(bool tenantMode)
    {
        var (hidden, _) = Seed(tenantMode);
        using (var space = OpenCompany(tenantMode))
        {
            var refund = Assert.IsType<HwRefund>(space.GetObjectByKey<HwRefund>(hidden));
            Hide(hidden);
            space.Delete(refund);
            Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        }

        using var check = OpenCompany(tenantMode, filtered: false);
        var stored = Assert.IsType<HwRefund>(check.GetObjectByKey<HwRefund>(hidden));
        Assert.Equal(("pending", 99), (stored.Number, stored.Days));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDerivedFilterRefusesAKeyedLockEvenWhenAskedForTheRoot(bool tenantMode)
    {
        var (hidden, visible) = Seed(tenantMode);
        Hide(hidden);
        using var space = OpenCompany(tenantMode);
        space.ExecuteInTransaction(_ =>
        {
            Assert.Null(space.GetForUpdate<HwRefund>(hidden, SpoLockMode.Exclusive, SpoLockWait.NoWait));
            Assert.Null(space.GetForUpdate<HwDocument>(hidden, SpoLockMode.Shared, SpoLockWait.NoWait));
            Assert.IsType<HwRefund>(space.GetForUpdate<HwDocument>(visible, SpoLockMode.Exclusive, SpoLockWait.NoWait));
        });
    }
}
