using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Associations;

// Two modules that were written apart and both call an association "Shared": the generator sees one class at a time and accepts each.
[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2001")]
public partial class PairTarget : SPOLiteObject<Guid>
{
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2002")]
public partial class PairFirst : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("Shared")] public partial PairTarget? Target { get; set; }
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2003")]
public partial class PairSecond : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("Shared")] public partial PairTarget? Target { get; set; }
}

public sealed class PairFirstModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PairTarget.SpoMetadata, PairFirst.SpoMetadata];
}

public sealed class PairSecondModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PairSecond.SpoMetadata];
}

/// <summary>The pairing check of associations at activation (D-83, SPO1107): what the generator cannot see across projects.</summary>
public sealed class AssociationActivationTests
{
    private static readonly IReadOnlySet<SpoCapability> None = new HashSet<SpoCapability>();

    // A capability stub, not a database mock: activation only reads the declared limits.
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static readonly EntityId ParentId = new(Guid.Parse("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2101"));
    private static readonly EntityId ChildId = new(Guid.Parse("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2102"));
    private static readonly EntityId OtherId = new(Guid.Parse("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b2103"));

    // Hand-written metadata, as a project built against an older version of another project would bring it.
    private static EntityMetadata Entity(EntityId id, string name, params AssociationMetadata[] associations) =>
        new(id, "App." + name, [new PropertyMetadata(1, "Link", typeof(Guid), true)]) { Associations = associations };

    private static AssociationMetadata Reference(string property, string association, EntityId target, int number = 1) =>
        new(property, association, AssociationKind.Reference, target, typeof(object), [number], _ => null, (_, _) => { }, _ => true, (_, _) => { });

    private static AssociationMetadata Collection(string property, string association, EntityId target, params int[] numbers) =>
        new(property, association, AssociationKind.Collection, target, typeof(object), numbers, _ => null);

    private static SpoModelException Refused(params EntityMetadata[] entities) =>
        Assert.Throws<SpoModelException>(() => CompiledModel.Build(entities, new StubProvider(), None));

    private static void Accepted(params EntityMetadata[] entities) =>
        Assert.Equal(entities.Length, CompiledModel.Build(entities, new StubProvider(), None).Entities.Count);

    [Fact]
    public void ADuplicateAssociationNameAcrossTwoModulesIsRefusedNamingTheAssociationAndTheClasses()
    {
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<PairFirstModule>().AddModule<PairSecondModule>().Build(new StubProvider()));
        Assert.Equal("SPO1107", ex.Code);
        Assert.Equal(SpoModelException.AssociationNotPaired, ex.Code);
        Assert.Contains("'Shared'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("PairFirst.Target", ex.Message, StringComparison.Ordinal);
        Assert.Contains("PairSecond.Target", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EachModuleOnItsOwnIsAccepted()
    {
        Assert.NotNull(new SpoModelBuilder().AddModule<PairFirstModule>().Build(new StubProvider()));
        Accepted(PairTarget.SpoMetadata, PairSecond.SpoMetadata);
    }

    [Fact]
    public void AOneSidedPairWithMismatchedClassesIsRefused()
    {
        // The collection on Parent expects a reference on Child that points back; Child's reference with that name points to Other.
        var ex = Refused(
            Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 1)),
            Entity(ChildId, "Child", Reference("Parent", "Parent-Children", OtherId)),
            Entity(OtherId, "Other"));
        Assert.Equal("SPO1107", ex.Code);
        Assert.Contains("'Parent-Children'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Parent.Children", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Child.Parent", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMatchingReferenceAndCollectionAreAccepted() =>
        Accepted(
            Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 1)),
            Entity(ChildId, "Child", Reference("Parent", "Parent-Children", ParentId)));

    [Fact]
    public void ACollectionThatNamesAnotherFieldThanTheReferenceIsRefused() =>
        Assert.Equal("SPO1107", Refused(
            Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 2)), // a stale build: the reference is field 1
            Entity(ChildId, "Child", Reference("Parent", "Parent-Children", ParentId))).Code);

    [Fact]
    public void MoreThanTwoEndsAreRefused() =>
        Assert.Equal("SPO1107", Refused(
            Entity(ParentId, "Parent", Collection("Children", "N", ChildId, 1)),
            Entity(ChildId, "Child", Reference("Parent", "N", ParentId)),
            Entity(OtherId, "Other", Reference("Parent", "N", ParentId))).Code);

    [Fact]
    public void ACollectionWhoseTargetClassHasNoOtherEndIsRefused() =>
        Assert.Equal("SPO1107", Refused(
            Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 1)),
            Entity(ChildId, "Child")).Code);

    [Fact]
    public void ACollectionWhoseTargetClassIsNotInTheModelIsLeftAlone() =>
        // As a reference to a class outside the model declares nothing: the collection cannot be loaded, and that is reported when it is used.
        Accepted(Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 1)));

    [Fact]
    public void TwoCollectionsThatPointAtEachOtherAreManyToManyAndAccepted() =>
        Accepted(
            Entity(ParentId, "Parent", Collection("Children", "Many", ChildId)),
            Entity(ChildId, "Child", Collection("Parents", "Many", ParentId)));

    [Fact]
    public void TwoReferencesThatPointAtEachOtherAreAccepted() =>
        Accepted(
            Entity(ParentId, "Parent", Reference("Child", "One", ChildId)),
            Entity(ChildId, "Child", Reference("Parent", "One", ParentId)));

    [Fact]
    public void BothEndsOnOneClassAreAccepted() =>
        Accepted(Entity(ParentId, "Node", Reference("Parent", "Tree", ParentId), Collection("Children", "Tree", ParentId, 1)));

    [Theory]
    [InlineData("de", "ist kein gültiges Paar")]
    [InlineData("hr", "nije valjan par")]
    [InlineData("es", "no es un par válido")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(expected, Refused(
                Entity(ParentId, "Parent", Collection("Children", "Parent-Children", ChildId, 1)),
                Entity(ChildId, "Child")).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
