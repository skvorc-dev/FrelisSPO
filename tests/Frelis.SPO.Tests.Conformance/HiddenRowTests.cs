using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b0-19a4-7c00-8000-00000000fe11")]
public partial class HrOwner : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoAssociation("HrItem-Owner")] public partial SpoCollection<HrItem> Items { get; }
    [SpoAlias] public int Flag => Items.Count > 0 ? 1 : 0;
}

[SpoEntity("0199e3b0-19a4-7c00-8000-00000000fe12")]
public partial class HrItem : SPOObject<int>
{
    [SpoField(1)] public int Amount { get => GetPropertyValue(nameof(Amount), ref field); set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("HrItem-Owner")] public partial HrOwner? Owner { get; set; }
}

[SpoView("0199e3b0-19a4-7c00-8000-00000000fe13")]
public sealed partial class HrFlagView : SPOBaseView<int>, ISpoView<HrFlagView>
{
    public partial int Flag { get; init; }

    public static IQueryable<HrFlagView> Define(ISpoViewSource s) => s.Query<HrOwner>().Select(o => new HrFlagView { Id = o.Id, Flag = o.Flag });
}

[SpoView("0199e3b0-19a4-7c00-8000-00000000fe14")]
public sealed partial class HrSumView : SPOBaseView<int>, ISpoView<HrSumView>
{
    public static IQueryable<HrSumView> Define(ISpoViewSource s) => s.Query<HrOwner>().Where(o => o.Items.Sum(i => i.Amount) > 15).Select(o => new HrSumView { Id = o.Id });
}

[SpoView("0199e3b0-19a4-7c00-8000-00000000fe15")]
public sealed partial class HrPointsView : SPOBaseView<int>, ISpoView<HrPointsView>
{
    public partial int Points { get; init; }

    public static IQueryable<HrPointsView> Define(ISpoViewSource s) => s.Query<FgCredit>().Select(c => new HrPointsView { Id = c.Id, Points = c.Points });
}

public sealed class HiddenRowModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HrOwner.SpoMetadata, HrItem.SpoMetadata];
}

public sealed class HiddenRowFlagModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HrOwner.SpoMetadata, HrItem.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [HrFlagView.SpoMetadata];
}

public sealed class HiddenRowSumModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HrOwner.SpoMetadata, HrItem.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [HrSumView.SpoMetadata];
}

public sealed class HiddenRowPointsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FgDoc.SpoMetadata, FgCredit.SpoMetadata, FgPartial.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [HrPointsView.SpoMetadata];
}

/// <summary>
/// What a read filter, a tenant or a field access hides stays unknown: a calculation in the caller's own condition is not evaluated for a hidden
/// row, so its overflow or its division by zero says nothing about it, and a view asks the rules of everything it reads.
/// </summary>
public abstract class HiddenRowTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int HiddenTotal = 7000;

    // Fits 64 bits for the visible values (below 1000), and for no hidden one.
    private static readonly long Factor = long.MaxValue / 1000;

    private static readonly Guid TenantA = new("aaaaaaaa-0000-7000-8000-0000000000e1");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-7000-8000-0000000000e2");

    private sealed class Rules : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            context.UserId != "alice" ? null
            : type.Id.Value == HrOwner.SpoMetadata.Id.Value ? SpoFilter.FromLambda<HrOwner>(o => o.Name != "hidden")
            : type.Id.Value == HrItem.SpoMetadata.Id.Value ? SpoFilter.FromLambda<HrItem>(i => i.Amount < 100)
            : null;
    }

    private sealed class Deny(EntityMetadata of, string property) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id.Value == of.Id.Value && field.ClrName == property && operation == SpoOperation.Read && context.UserId == "alice" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private ISpoObjectSpace OpenAs(SpoModel model, string user, Guid? tenant = null) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
    {
        b.UserId = user;
        b.TenantId = tenant;
    }));

    private static void Seed(ISpoObjectSpace space)
    {
        var open = space.CreateObject<HrOwner>(1);
        (open.Name, open.Total) = ("open", 3);
        var hidden = space.CreateObject<HrOwner>(2);
        (hidden.Name, hidden.Total) = ("hidden", HiddenTotal);
        foreach (var (id, amount, owner) in new[] { (11, 3, open), (12, HiddenTotal, open), (13, 5, hidden) })
        {
            var item = space.CreateObject<HrItem>(id);
            (item.Amount, item.Owner) = (amount, owner);
        }
        space.CommitChanges();
    }

    private SpoModel Guarded()
    {
        var model = new SpoModelBuilder().AddModule<HiddenRowModule>().UseQueryFilter(new Rules()).Build(NewProvider());
        using var seed = OpenAs(model, "system");
        Seed(seed);
        return model;
    }

    [ConformanceFact]
    public async Task ACalculationInAFilterIsNotEvaluatedForAHiddenRow()
    {
        var model = Guarded();
        var factor = Factor;
        using (var all = OpenAs(model, "system"))
            Assert.Throws<SpoValueException>(() => all.Query<HrOwner>().Count(o => (long)o.Total * factor > 0));

        using var space = OpenAs(model, "alice");
        Assert.Equal(1, space.Query<HrOwner>().Count(o => (long)o.Total * factor > 0));
        Assert.Equal(0, space.Query<HrOwner>().Count(o => o.Id == 2 && (long)o.Total * factor > 0));
        Assert.Equal(1, space.Query<HrOwner>().Count(o => (long)o.Total * factor > 0 || o.Id == 2));
        Assert.Equal(1, space.Query<HrOwner>().Count(o => 100 / (o.Total - HiddenTotal) > -50));
        Assert.Equal(1, await space.Query<HrOwner>().CountAsync(o => o.Name != "x" && (long)o.Total * factor > 0));
        Assert.Equal([1], (await space.Query<HrOwner>().Where(o => (long)o.Total * factor > 0).OrderBy(o => o.Id).Take(5).ToListAsync()).Select(o => o.Id));
        Assert.Equal(3, space.Query<HrOwner>().Where(o => (long)o.Total * factor > 0).Sum(o => o.Total));
    }

    [ConformanceFact]
    public void ACalculatedSortOrSelectionIsNotEvaluatedForAHiddenRow()
    {
        var model = Guarded();
        var factor = Factor;
        using var space = OpenAs(model, "alice");
        Assert.Equal([1], space.Query<HrOwner>().OrderBy(o => (long)o.Total * factor).ToList().Select(o => o.Id));
        Assert.Equal([3 * factor], space.Query<HrOwner>().Select(o => (long)o.Total * factor).ToList());
    }

    [ConformanceFact]
    public void ACalculationOverChildrenIsNotEvaluatedForAHiddenChild()
    {
        var model = Guarded();
        var factor = Factor;
        using var space = OpenAs(model, "alice");
        Assert.Equal([1], space.Query<HrOwner>().Where(o => o.Items.Any(i => (long)i.Amount * factor > 0)).ToList().Select(o => o.Id));
        Assert.Equal([1], space.Query<HrOwner>().Where(o => o.Items.All(i => (long)i.Amount * factor > 0)).ToList().Select(o => o.Id));
    }

    [ConformanceFact]
    public void ACalculationInTheFilterOfASetStatementIsNotEvaluatedForAHiddenRow()
    {
        var model = Guarded();
        var factor = Factor;
        using var space = OpenAs(model, "alice");
        Assert.Equal(1, space.Query<HrOwner>().Where(o => (long)o.Total * factor > 0).ExecuteUpdate(s => s.Set(o => o.Total, 4)));
        Assert.Equal(1, space.Query<HrItem>().Where(i => (long)i.Amount * factor > 0 && i.Id < 13).ExecuteDelete());
        using var all = OpenAs(model, "system");
        Assert.Equal([4, HiddenTotal], all.Query<HrOwner>().OrderBy(o => o.Id).ToList().Select(o => o.Total));
        Assert.Equal([12, 13], all.Query<HrItem>().OrderBy(i => i.Id).ToList().Select(i => i.Id));
    }

    [ConformanceFact]
    public void ACalculationIsNotEvaluatedForARowOfAnotherTenant()
    {
        var model = new SpoModelBuilder().AddModule<HiddenRowModule>().UseTenantMode().Build(NewProvider());
        using (var a = OpenAs(model, "system", TenantA))
        {
            a.CreateObject<HrOwner>(1).Total = 3;
            a.CommitChanges();
        }
        using (var b = OpenAs(model, "system", TenantB))
        {
            b.CreateObject<HrOwner>(2).Total = HiddenTotal;
            b.CommitChanges();
        }
        var factor = Factor;
        using var space = OpenAs(model, "alice", TenantA);
        Assert.Equal(1, space.Query<HrOwner>().Count(o => (long)o.Total * factor > 0));
        Assert.Equal(0, space.Query<HrOwner>().Count(o => o.Id == 2 && 100 / (o.Total - HiddenTotal) > -50));
        Assert.Equal([1], space.Query<HrOwner>().OrderBy(o => (long)o.Total * factor).ToList().Select(o => o.Id));
    }

    [ConformanceFact]
    public void AViewThatReadsChildrenOnlyThroughAnAliasIsRefusedWhenTheChildrenAreRestricted()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HiddenRowFlagModule>().UseQueryFilter(new ItemsOfEverybody()).Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, error.Code);
    }

    private sealed class ItemsOfEverybody : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id.Value == HrItem.SpoMetadata.Id.Value ? SpoFilter.FromLambda<HrItem>(i => i.Amount < 100) : null;
    }

    [ConformanceFact]
    public void AViewWhoseFilterTotalsAFieldNeedsTheReadGrantOfThatField()
    {
        var model = new SpoModelBuilder().AddModule<HiddenRowSumModule>().UseFieldAccess(new Deny(HrItem.SpoMetadata, nameof(HrItem.Amount))).Build(NewProvider());
        using (var all = OpenAs(model, "system"))
        {
            Seed(all);
            Assert.Equal([1], all.Query<HrSumView>().ToList().Select(v => v.Id));
        }
        using var space = OpenAs(model, "alice");
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HrSumView>().ToList());
    }

    [ConformanceFact]
    public void AViewOverABaseClassWithholdsAFieldDeniedOnADerivedClass()
    {
        var model = new SpoModelBuilder().AddModule<HiddenRowPointsModule>().UseFieldAccess(new Deny(FgPartial.SpoMetadata, nameof(FgCredit.Points))).Build(NewProvider());
        using (var all = OpenAs(model, "system"))
        {
            all.CreateObject<FgPartial>(1).Points = 4711;
            all.CommitChanges();
            Assert.Equal([4711], all.Query<HrPointsView>().Select(v => v.Points).ToList());
        }
        using var space = OpenAs(model, "alice");
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HrPointsView>().Select(v => v.Points).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HrPointsView>().Count(v => v.Points > 1));
    }
}
