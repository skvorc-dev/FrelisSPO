using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoCompanyOwned]
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000d1")]
public partial class VcParent : SPOObject<int>
{
    [SpoAssociation("VcChild-Parent")] public partial SpoCollection<VcChild> Children { get; }
    [SpoAssociation("VcParent-Tags")] public partial SpoCollection<VcTag> Tags { get; }
}

[SpoCompanyOwned]
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000d2")]
public partial class VcChild : SPOObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("VcChild-Parent")] public partial VcParent? Parent { get; set; }
}

[SpoCompanyOwned]
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000d3")]
public partial class VcTag : SPOObject<int>
{
    [SpoAssociation("VcParent-Tags")] public partial SpoCollection<VcParent> Parents { get; }
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000d4")]
public sealed partial class VcAnyView : SPOBaseView<int>, ISpoView<VcAnyView>
{
    public static IQueryable<VcAnyView> Define(ISpoViewSource s) =>
        s.Query<VcParent>().Where(p => p.Children.Any(c => c.Amount > 5)).Select(p => new VcAnyView { Id = p.Id });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000d5")]
public sealed partial class VcCountView : SPOBaseView<int>, ISpoView<VcCountView>
{
    public static IQueryable<VcCountView> Define(ISpoViewSource s) =>
        s.Query<VcParent>().Where(p => p.Children.Count() > 1).Select(p => new VcCountView { Id = p.Id });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000d6")]
public sealed partial class VcSumView : SPOBaseView<int>, ISpoView<VcSumView>
{
    public static IQueryable<VcSumView> Define(ISpoViewSource s) =>
        s.Query<VcParent>().Where(p => p.Children.Sum(c => c.Amount) > 15).Select(p => new VcSumView { Id = p.Id });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000d7")]
public sealed partial class VcTagView : SPOBaseView<int>, ISpoView<VcTagView>
{
    public static IQueryable<VcTagView> Define(ISpoViewSource s) => s.Query<VcParent>().Where(p => p.Tags.Any()).Select(p => new VcTagView { Id = p.Id });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000d8")]
public sealed partial class VcRefView : SPOBaseView<int>, ISpoView<VcRefView>
{
    public partial int? ParentKey { get; init; }

    public static IQueryable<VcRefView> Define(ISpoViewSource s) =>
        s.Query<VcChild>().Select(c => new VcRefView { Id = c.Id, ParentKey = (int?)c.Parent!.Version });
}

public sealed class ViewChildScopeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcParent.SpoMetadata, VcChild.SpoMetadata, VcTag.SpoMetadata];

    public IEnumerable<ViewMetadata> Views =>
        [VcAnyView.SpoMetadata, VcCountView.SpoMetadata, VcSumView.SpoMetadata, VcTagView.SpoMetadata, VcRefView.SpoMetadata];
}

// A shared (not company-owned) owner of company-owned children: a view cannot say whose children to count.
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000d9")]
public partial class VcShared : SPOObject<int>
{
    [SpoAssociation("VcSharedChild-Parent")] public partial SpoCollection<VcSharedChild> Children { get; }
}

[SpoCompanyOwned]
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000da")]
public partial class VcSharedChild : SPOObject<int>
{
    [SpoField(1), SpoAssociation("VcSharedChild-Parent")] public partial VcShared? Parent { get; set; }
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000db")]
public sealed partial class VcSharedView : SPOBaseView<int>, ISpoView<VcSharedView>
{
    public static IQueryable<VcSharedView> Define(ISpoViewSource s) =>
        s.Query<VcShared>().Where(p => p.Children.Any()).Select(p => new VcSharedView { Id = p.Id });
}

public sealed class ViewChildScopeSharedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcShared.SpoMetadata, VcSharedChild.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VcSharedView.SpoMetadata];
}

/// <summary>A condition over children in a view definition counts the children a direct query of the row's company counts.</summary>
public abstract class ViewChildScopeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0199e3b0-19a4-7c00-8000-00000000a0d1");
    private static readonly Guid TenantB = new("0199e3b0-19a4-7c00-8000-00000000a0d2");
    private static readonly Guid Co1 = new("0199e3b0-19a4-7c00-8000-00000000c0d1");
    private static readonly Guid Co2 = new("0199e3b0-19a4-7c00-8000-00000000c0d2");

    private static ISpoExecutionContext Ctx(Guid tenant, params Guid[] companies) =>
        SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
            b.CurrentCompanyId = companies[0];
            foreach (var company in companies)
                b.ActiveCompanyIds.Add(company);
        });

    // Parents 1 to 4 of tenant A in company 1. Each but the last has one small child there; a big child that must not count is added in
    // another company (1), in another tenant (2) or soft-deleted (3). Parent 4 has two children that do count.
    private SpoModel Seeded()
    {
        var model = new SpoModelBuilder().AddModule<ViewChildScopeModule>().UseTenantMode().UseCompanyMode().Build(NewProvider());
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1, Co2)))
        {
            var parents = Enumerable.Range(1, 4).Select(id => s.CreateObject<VcParent>(id)).ToList();
            var key = 0;
            VcChild Child(VcParent parent, int amount, Guid company)
            {
                var child = s.CreateObject<VcChild>(++key);
                (child.Parent, child.Amount) = (parent, amount);
                s.SetCompanyOf(child, company);
                return child;
            }
            foreach (var parent in parents.Take(3))
                Child(parent, 1, Co1);
            var gone = Child(parents[2], 100, Co1);
            Child(parents[3], 10, Co1);
            Child(parents[3], 10, Co1);
            // Company 2 has rows of its own that would match.
            var theirs = s.CreateObject<VcParent>(5);
            s.SetCompanyOf(theirs, Co2);
            Child(theirs, 100, Co2);
            Child(theirs, 100, Co2);
            var tag = s.CreateObject<VcTag>(5);
            s.SetCompanyOf(tag, Co2);
            theirs.Tags.Add(tag);
            parents[3].Tags.Add(s.CreateObject<VcTag>(2));
            s.CommitChanges();
            s.Delete(gone);
            s.CommitChanges();
        }
        using (var s = Db.OpenObjectSpace(model, Ctx(TenantB, Co1)))
        {
            var child = s.CreateObject<VcChild>(100);
            (child.Parent, child.Amount) = (s.CreateObject<VcParent>(2), 100);
            var second = s.CreateObject<VcChild>(101);
            (second.Parent, second.Amount) = (child.Parent, 100);
            child.Parent.Tags.Add(s.CreateObject<VcTag>(1));
            s.CommitChanges();
        }
        return model;
    }

    [ConformanceFact]
    public void ADirectQueryCountsOnlyTheChildrenInScope()
    {
        var model = Seeded();
        using var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1));
        Assert.Equal([4], s.Query<VcParent>().Where(p => p.Children.Any(c => c.Amount > 5)).Select(p => p.Id).ToList());
        Assert.Equal([4], s.Query<VcParent>().Where(p => p.Children.Count() > 1).Select(p => p.Id).ToList());
        Assert.Equal([4], s.Query<VcParent>().Where(p => p.Children.Sum(c => c.Amount) > 15).Select(p => p.Id).ToList());
        Assert.Equal([4], s.Query<VcParent>().Where(p => p.Tags.Any()).Select(p => p.Id).ToList());
    }

    [ConformanceFact]
    public void AViewCountsTheSameChildren()
    {
        var model = Seeded();
        foreach (var (companies, expected) in new (Guid[], int[])[] { ([Co1], [4]), ([Co2], [5]), ([Co1, Co2], [4, 5]) })
        {
            using var s = Db.OpenObjectSpace(model, Ctx(TenantA, companies));
            Assert.Equal(expected, s.Query<VcAnyView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
            Assert.Equal(expected, s.Query<VcCountView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
            Assert.Equal(expected, s.Query<VcSumView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
            Assert.Equal(expected, s.Query<VcTagView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
        }
    }

    // The reason a child of another company cannot make an owner match: the database refuses the reference.
    [ConformanceFact]
    public void TheDatabaseRefusesAChildOfAnotherCompany()
    {
        var model = Seeded();
        using var s = Db.OpenObjectSpace(model, Ctx(TenantA, Co1, Co2));
        var child = s.CreateObject<VcChild>(200);
        child.Parent = s.GetObjectByKey<VcParent>(1);
        s.SetCompanyOf(child, Co2);
        Assert.Throws<SpoForeignKeyViolationException>(s.CommitChanges);
    }

    [ConformanceFact]
    public void AViewJoinsAReferenceWithinItsTenantAndCompany()
    {
        var model = Seeded();
        using var first = Db.OpenObjectSpace(model, Ctx(TenantA, Co1));
        // Not the children of company 2 or of the other tenant, and not the soft-deleted one.
        Assert.Equal([1, 2, 3, 5, 6], first.Query<VcRefView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
        using var second = Db.OpenObjectSpace(model, Ctx(TenantA, Co2));
        Assert.Equal([7, 8], second.Query<VcRefView>().OrderBy(v => v.Id).ToList().Select(v => v.Id));
    }

    [ConformanceFact]
    public void AViewOfASharedClassCannotCountCompanyOwnedChildren()
    {
        var error = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ViewChildScopeSharedModule>().UseTenantMode().UseCompanyMode().Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
    }
}
