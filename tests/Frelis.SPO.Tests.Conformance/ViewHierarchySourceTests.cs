using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// A global filter on the derived class, a view over the base class.
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000a1")]
public partial class VhBelowBase : SPOObject<int>
{
    [SpoField(1)] public bool Open { get => field; set => SetPropertyValue(nameof(Open), ref field, value); }
}

[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000a2"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class VhBelowDerived : VhBelowBase
{
    [SpoGlobalFilter("open")]
    public static SpoFilter OnlyOpen => SpoFilter.FromLambda<VhBelowDerived>(d => d.Open);
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000a3")]
public sealed partial class VhBelowView : SPOBaseView<int>, ISpoView<VhBelowView>
{
    public partial bool Open { get; init; }

    public static IQueryable<VhBelowView> Define(ISpoViewSource s) => s.Query<VhBelowBase>().Select(x => new VhBelowView { Id = x.Id, Open = x.Open });
}

// A global filter on the base class, a view over the derived class.
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000b1")]
public partial class VhAboveBase : SPOObject<int>
{
    [SpoField(1)] public bool Open { get => field; set => SetPropertyValue(nameof(Open), ref field, value); }

    [SpoGlobalFilter("open")]
    public static SpoFilter OnlyOpen => SpoFilter.FromLambda<VhAboveBase>(b => b.Open);
}

[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000b2"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class VhAboveDerived : VhAboveBase
{
    [SpoField(2)] public int Extra { get => field; set => SetPropertyValue(nameof(Extra), ref field, value); }
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000b3")]
public sealed partial class VhAboveView : SPOBaseView<int>, ISpoView<VhAboveView>
{
    public partial bool Open { get; init; }

    public static IQueryable<VhAboveView> Define(ISpoViewSource s) => s.Query<VhAboveDerived>().Select(x => new VhAboveView { Id = x.Id, Open = x.Open });
}

// A hierarchy without global filters, for a registered query filter.
[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000c1")]
public partial class VhBase : SPOObject<int>
{
    [SpoField(1)] public bool Open { get => field; set => SetPropertyValue(nameof(Open), ref field, value); }
}

[SpoEntity("0199e3b0-19a4-7c00-8000-0000000000c2"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class VhDerived : VhBase
{
    [SpoField(2)] public int Extra { get => field; set => SetPropertyValue(nameof(Extra), ref field, value); }
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000c3")]
public sealed partial class VhBaseView : SPOBaseView<int>, ISpoView<VhBaseView>
{
    public partial bool Open { get; init; }

    public static IQueryable<VhBaseView> Define(ISpoViewSource s) => s.Query<VhBase>().Select(x => new VhBaseView { Id = x.Id, Open = x.Open });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000c4")]
public sealed partial class VhDerivedView : SPOBaseView<int>, ISpoView<VhDerivedView>
{
    public partial bool Open { get; init; }

    public static IQueryable<VhDerivedView> Define(ISpoViewSource s) => s.Query<VhDerived>().Select(x => new VhDerivedView { Id = x.Id, Open = x.Open });
}

[SpoView("0199e3b0-19a4-7c00-8000-0000000000c5")]
public sealed partial class VhDeclaredView : SPOBaseView<int>, ISpoView<VhDeclaredView>
{
    public partial bool Open { get; init; }

    [SpoViewFilter]
    public static SpoFilter OnlyOpen => SpoFilter.FromLambda<VhDeclaredView>(v => v.Open);

    public static IQueryable<VhDeclaredView> Define(ISpoViewSource s) => s.Query<VhBase>().Select(x => new VhDeclaredView { Id = x.Id, Open = x.Open });
}

public sealed class ViewHierarchyBelowModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VhBelowBase.SpoMetadata, VhBelowDerived.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VhBelowView.SpoMetadata];
}

public sealed class ViewHierarchyAboveModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VhAboveBase.SpoMetadata, VhAboveDerived.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VhAboveView.SpoMetadata];
}

public sealed class ViewHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VhBase.SpoMetadata, VhDerived.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [VhBaseView.SpoMetadata, VhDerivedView.SpoMetadata, VhDeclaredView.SpoMetadata];
}

/// <summary>A filter that restricts a class above or below the source of a view restricts the view as it restricts a read of the source.</summary>
public abstract class ViewHierarchySourceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void AGlobalFilterOnADerivedClassNeedsARuleOnAViewOverTheBase() =>
        Refused(new SpoModelBuilder().AddModule<ViewHierarchyBelowModule>(), nameof(VhBelowView));

    [ConformanceFact]
    public void AGlobalFilterOnABaseClassNeedsARuleOnAViewOverADerivedClass() =>
        Refused(new SpoModelBuilder().AddModule<ViewHierarchyAboveModule>(), nameof(VhAboveView));

    [ConformanceTheory]
    [InlineData(typeof(VhDerived), nameof(VhBaseView))]
    [InlineData(typeof(VhBase), nameof(VhDerivedView))]
    public void AQueryFilterOnAClassOfTheHierarchyNeedsARuleOnTheViewAtActivation(Type restricted, string view) =>
        Refused(new SpoModelBuilder().AddModule<ViewHierarchyModule>().UseQueryFilter(new OpenRows(restricted) { Views = [view] }), view);

    // A filter may answer by the user: activation cannot see it, so the view is empty when it is read.
    [ConformanceTheory]
    [InlineData(typeof(VhDerived), false)]
    [InlineData(typeof(VhBase), true)]
    public void AQueryFilterThatAnswersByTheUserEmptiesAViewWithoutARule(Type restricted, bool overDerived)
    {
        var model = new SpoModelBuilder().AddModule<ViewHierarchyModule>().UseQueryFilter(new OpenRows(restricted) { User = "alice" }).Build(NewProvider());
        using (var system = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "seed")))
        {
            var row = system.CreateObject<VhBase>(1);
            row.Open = true;
            var derived = system.CreateObject<VhDerived>(2);
            derived.Open = false;
            system.CommitChanges();
        }
        using var user = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));
        Assert.Equal(overDerived ? 0 : 1, overDerived ? user.Query<VhDerived>().Count() : user.Query<VhBase>().Count());
        Assert.Equal(0, overDerived ? user.Query<VhDerivedView>().Count() : user.Query<VhBaseView>().Count());
        // The view's own rule is the declaration, whatever the classes are restricted by.
        Assert.Equal(1, user.Query<VhDeclaredView>().Count());
    }

    private void Refused(SpoModelBuilder builder, string view)
    {
        var error = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewSourceRestricted, error.Code);
        Assert.Contains(view, error.Message, StringComparison.Ordinal);
    }

    // Restricts one class to its open rows, for one user or for everybody.
    private sealed class OpenRows(Type restricted) : ISpoQueryFilter
    {
        public string? User { get; init; }

        // The views the activation test asks about; the other views of the module get a rule, so that the refusal names this one.
        public string[]? Views { get; init; }

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (Views is not null && type.ClrName.EndsWith("View", StringComparison.Ordinal))
                return Views.Any(v => type.ClrName.EndsWith("." + v, StringComparison.Ordinal)) ? null : SpoFilter.True;
            if (User is not null && context.UserId != User)
                return null;
            if (type.ClrName == typeof(VhBase).FullName && restricted == typeof(VhBase))
                return SpoFilter.FromLambda<VhBase>(x => x.Open);
            return type.ClrName == typeof(VhDerived).FullName && restricted == typeof(VhDerived) ? SpoFilter.FromLambda<VhDerived>(x => x.Open) : null;
        }
    }
}
