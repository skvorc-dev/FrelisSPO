using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A value type whose every text member has a length, so the members can be indexed on every provider (SQL Server cannot index a text column without one).</summary>
[SpoValueType]
public readonly record struct VtPlace(
    [property: SpoField(1), SpoMaxLength(60)] string Street,
    [property: SpoField(2), SpoMaxLength(60)] string City,
    [property: SpoField(3), SpoMaxLength(20)] string? Note);

/// <summary>An entity whose declared indexes name members of a complex value type by path (card P1.F2b.12).</summary>
[SpoIndex(nameof(Name), "ShipTo.City", Name = "ix_vt_located_name_city")]
[SpoIndex("ShipTo.Street", "ShipTo.City", Unique = true, Name = "ux_vt_located_street_city")]
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a921")]
public partial class VtLocated : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)] public VtPlace ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
}

public sealed class ValueTypeIndexModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VtLocated.SpoMetadata];
}

/// <summary>Declared indexes and declared lengths on the members of a complex value type, on a real database.</summary>
public abstract class ValueTypeIndexTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<ValueTypeIndexModule>().UseSchemaMode(mode).Build(NewProvider());

    private static VtLocated Add(Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpace space, string street, string city)
    {
        var located = space.CreateObject<VtLocated>();
        (located.Name, located.ShipTo) = ("n", new VtPlace(street, city, null));
        return located;
    }

    [ConformanceFact]
    public void AnIndexNamesTheMemberColumnsOfAValueTypeByPath()
    {
        var indexes = Model().Schema.Tables.Single(t => t.Name == "VtLocated").Indexes;

        Assert.Equal(["Name", "ShipTo_City"], indexes.Single(i => i.Name == "ix_vt_located_name_city").Columns);
        var unique = indexes.Single(i => i.Name == "ux_vt_located_street_city");
        Assert.True(unique.IsUnique);
        Assert.Equal(["ShipTo_Street", "ShipTo_City"], unique.Columns);
    }

    [ConformanceFact]
    public void AUniqueIndexOnMembersIsEnforcedAndNamesColumnsNotValues()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            Add(seed, "1 Main St", "Zagreb");
            Add(seed, "1 Main St", "Split");
            seed.CommitChanges();
        }
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();

        using var space = Open(model);
        Add(space, "1 Main St", "Zagreb");
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal("ux_vt_located_street_city", error.Constraint);
        Assert.Equal(["ShipTo_Street", "ShipTo_City"], error.Columns);
        Assert.DoesNotContain("Zagreb", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ADeclaredLengthOfAMemberIsEnforcedOnWrite()
    {
        var model = Model();
        using var space = Open(model);
        Add(space, new string('x', 61), "Zagreb"); // VtPlace.Street is declared with [SpoMaxLength(60)]

        var failure = ThrowsValueError(() => space.CommitChanges());

        Assert.Equal("ShipTo_Street", failure.Column);
    }
}
