using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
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
}
