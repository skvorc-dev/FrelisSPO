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

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e01")]
public partial class FgDoc : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class FgCredit : FgDoc
{
    [SpoField(2)] public int Points { get => GetPropertyValue(nameof(Points), ref field); set => SetPropertyValue(nameof(Points), ref field, value); }
}

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e03"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class FgPartial : FgCredit
{
    [SpoField(3)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

[SpoValueType]
public readonly record struct FgPlace([property: SpoField(1)] string? City, [property: SpoField(2)] int Floor);

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e04")]
public partial class FgSite : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public FgPlace Place { get => GetPropertyValue(nameof(Place), ref field); set => SetPropertyValue(nameof(Place), ref field, value); }
}

[SpoEntity("5e0c9a14-2b7d-4c35-9f1e-7a6b3d2c8e05"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class FgBranch : FgSite
{
    [SpoField(3)] public int Staff { get => field; set => SetPropertyValue(nameof(Staff), ref field, value); }
}

public sealed class FieldGrantValueModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FgSite.SpoMetadata, FgBranch.SpoMetadata];
}

public sealed class FieldGrantHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FgDoc.SpoMetadata, FgCredit.SpoMetadata, FgPartial.SpoMetadata];
}

/// <summary>
/// A field a context may not read, declared on a class and denied on the rows of a class two levels below it: the read withholds it and its
/// getter throws SPO1169, locally and through the middle tier alike (card P1.F10.9).
/// </summary>
public abstract class HierarchyFieldAccessTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class NoPoints : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(FgCredit.Points) && operation == SpoOperation.Read ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private readonly bool remote = fixture.IsRemote;

    // Denied on the grandchild alone, for reading and writing: the field of its base class stays open.
    private sealed class NoPointsOfAPartial : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(FgCredit.Points) && type.Id.Value == FgPartial.SpoMetadata.Id.Value ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel GuardedBelow() => new SpoModelBuilder().AddModule<FieldGrantHierarchyModule>().UseFieldAccess(new NoPointsOfAPartial()).Build(NewProvider());

    private SpoModel Plain() => new SpoModelBuilder().AddModule<FieldGrantHierarchyModule>().Build(NewProvider());

    private SpoModel Guarded() => new SpoModelBuilder().AddModule<FieldGrantHierarchyModule>().UseFieldAccess(new NoPoints()).Build(NewProvider());

    private ISpoObjectSpace OpenAs(SpoModel model) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));

    private void Seed()
    {
        using var space = OpenAs(Plain());
        var partial = space.CreateObject<FgPartial>(1);
        (partial.Title, partial.Points, partial.Share) = ("p", 4711, 50);
        space.CommitChanges();
    }

    private static void AssertWithheld(FgPartial partial)
    {
        var error = Assert.Throws<SpoFieldNotGrantedException>(() => partial.Points);
        Assert.Equal(SpoFieldNotGrantedException.ErrorCode, error.Code);
        Assert.DoesNotContain("4711", error.Message, StringComparison.Ordinal);
        Assert.Equal(50, partial.Share);
    }

    [ConformanceFact]
    public void AFieldDeniedOnAGrandchildIsWithheldByAQueryAndByKey()
    {
        Seed();
        var model = Guarded();
        using var space = OpenAs(model);

        var queried = Assert.IsType<FgPartial>(space.Query<FgDoc>().ToList().Single());
        AssertWithheld(queried);
        using var other = OpenAs(model);
        AssertWithheld(Assert.IsType<FgPartial>(other.GetObjectByKey<FgDoc>(1)));
        using var narrow = OpenAs(model);
        AssertWithheld(narrow.GetObjectByKey<FgPartial>(1)!);
    }

    [ConformanceFact]
    public async Task AnAggregateOnTheBaseClassAsksEveryClassBelowIt()
    {
        Seed();
        using var space = OpenAs(GuardedBelow());

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgCredit>().Max(c => c.Points));
        await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() => space.Query<FgCredit>().Where(c => c.Id == 1).SumAsync(c => c.Points));
        var below = SpoFilter.Parse(typeof(FgDoc), "is(FgCredit, Points gt 1)", new SpoFilterOptions { Subtypes = [typeof(FgCredit)] }, null);
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgDoc>().Where(below).ToList());
    }

    [ConformanceFact]
    public void ASetStatementOnTheBaseClassAsksEveryClassBelowIt()
    {
        if (remote)
            return; // a remote ObjectSpace has no set statements
        Seed();
        using var space = OpenAs(GuardedBelow());

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgCredit>().Where(c => c.Points > 1).ExecuteUpdate(s => s.Set(c => c.Title, "probed")));
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgCredit>().Where(c => c.Points > 1).ExecuteDelete());
        var denied = Assert.Throws<SpoAccessDeniedException>(() => space.Query<FgCredit>().ExecuteUpdate(s => s.Set(c => c.Points, 1)));
        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, denied.ReasonCode);

        Assert.Equal(1, space.Query<FgCredit>().ExecuteUpdate(s => s.Set(c => c.Title, "open")));
        using var check = OpenAs(Plain());
        var stored = check.GetObjectByKey<FgPartial>(1)!;
        Assert.Equal(("open", 4711), (stored.Title, stored.Points));
    }

    [ConformanceFact]
    public void ACommitOfSuchAnObjectKeepsTheFieldWithheldAndTheStoredValue()
    {
        Seed();
        var model = Guarded();
        using (var space = OpenAs(model))
        {
            var partial = space.GetObjectByKey<FgPartial>(1)!;
            partial.Title = "changed";
            space.CommitChanges();
            AssertWithheld(partial);
        }

        using var check = OpenAs(Plain());
        var stored = check.GetObjectByKey<FgPartial>(1)!;
        Assert.Equal(("changed", 4711), (stored.Title, stored.Points));
    }

    // A context restricts the property, as it is declared; the members are the columns the ORM reads and writes.
    private sealed class NoPlace : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(FgSite.Place) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void AComplexValueDeniedAsAPropertyIsWithheldWithAllItsMembers()
    {
        using (var space = OpenAs(new SpoModelBuilder().AddModule<FieldGrantValueModule>().Build(NewProvider())))
        {
            var branch = space.CreateObject<FgBranch>(1);
            (branch.Title, branch.Place, branch.Staff) = ("b", new FgPlace("hidden", 7), 3);
            space.CommitChanges();
        }
        var model = new SpoModelBuilder().AddModule<FieldGrantValueModule>().UseFieldAccess(new NoPlace()).Build(NewProvider());
        using (var space = OpenAs(model))
        {
            Assert.Throws<SpoFieldNotGrantedException>(() => space.GetObjectByKey<FgSite>(1)!.Place);
            var branch = space.Query<FgBranch>().Single();
            Assert.Throws<SpoFieldNotGrantedException>(() => branch.Place);
            Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgSite>().Select(s => s.Place.City).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgSite>().Count(s => s.Place.City == "hidden"));
            Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FgSite>().OrderBy(s => s.Place.Floor).ToList());
            (branch.Title, branch.Staff) = ("changed", 4);
            space.CommitChanges();
            Assert.Throws<SpoFieldNotGrantedException>(() => branch.Place);
        }
        using (var space = OpenAs(model))
        {
            space.Query<FgBranch>().Single().Place = new FgPlace("set", 1);
            var denied = Assert.Throws<SpoAccessDeniedException>(() => space.CommitChanges());
            Assert.Equal(SpoAccessDeniedException.FieldNotGranted, denied.ReasonCode);
        }
        using var check = OpenAs(new SpoModelBuilder().AddModule<FieldGrantValueModule>().Build(NewProvider()));
        var stored = check.Query<FgBranch>().Single();
        Assert.Equal(("changed", new FgPlace("hidden", 7), 4), (stored.Title, stored.Place, stored.Staff));
    }
}
