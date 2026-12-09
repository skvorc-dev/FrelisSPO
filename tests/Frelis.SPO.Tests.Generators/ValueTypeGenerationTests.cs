using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The metadata and slots generated for complex value types (card P1.F2b.11, D-131).</summary>
public sealed class ValueTypeGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";

    private const string Types = @"
[SpoValueType] public readonly record struct Address([property: SpoField(2), SpoMaxLength(40)] string City, [property: SpoField(1), SpoMaxLength(60)] string Street, [property: SpoField(3), SpoMaxLength(20)] string? Note);
[SpoValueType] public sealed record Geo { [SpoField(1)] public double Lat { get; init; } [SpoColumn(""Longitude""), SpoField(2)] public double Lon { get; init; } [SpoField(3), SpoPrecision(9, 2)] public decimal Alt { get; init; } }
";

    private const string Entities = @"
[SpoEntity(""3f2504e0-4f89-11d3-9a0c-0305e82c3801"")] public partial class Customer : SPOLiteObject<System.Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = """";
    [SpoField(7)] public Address ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
    [SpoField(8), SpoColumn(""Bill"")] public Address? BillTo { get => field; set => SetPropertyValue(nameof(BillTo), ref field, value); }
    [SpoField(9)] public Geo? Place { get => field; set => SetPropertyValue(nameof(Place), ref field, value); }
    [SpoField(10)] public int Last { get => field; set => SetPropertyValue(nameof(Last), ref field, value); }
}
[SpoEntity(""3f2504e0-4f89-11d3-9a0c-0305e82c3802"")] public partial class Supplier : SPOLiteObject<System.Guid>
{
    [SpoField(1)] public Address Office { get => field; set => SetPropertyValue(nameof(Office), ref field, value); }
}";

    private static string TreeOf(GeneratorRun run, string name) =>
        run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith(name + "_", StringComparison.Ordinal)).ToString();

    [Fact]
    public void AStructAndARecordClassValueTypeUsedTwiceAndByTwoEntitiesGenerateAndCompile()
    {
        var run = GeneratorHarness.Run(Usings + Types + Entities);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Equal(2, run.GeneratedTrees.Length);
    }

    [Fact]
    public void ADefiningPartialValuePropertyUsesTheMigrationDiagnostic()
    {
        var run = GeneratorHarness.Run(Usings + Types + Entities.Replace(
            "public Address ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }",
            "public partial Address ShipTo { get; set; }", StringComparison.Ordinal));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0193", diagnostic.Id);
        Assert.Contains("SetPropertyValue(nameof(ShipTo), ref field, value)", diagnostic.GetMessage());
    }

    [Fact]
    public void TheOwnersPropertyCarriesTheValueTypeAndItsMembersInFieldNumberOrder()
    {
        var customer = TreeOf(GeneratorHarness.Run(Usings + Types + Entities), "Customer");

        Assert.Contains("ValueType = new global::Frelis.SPO.Abstractions.Metadata.ValueTypeMetadata(typeof(global::Address)", customer, StringComparison.Ordinal);
        // The members are listed by number whatever the order of the declaration: Street (1), City (2), Note (3).
        var street = customer.IndexOf("PropertyMetadata(1, \"Street\"", StringComparison.Ordinal);
        var city = customer.IndexOf("PropertyMetadata(2, \"City\"", StringComparison.Ordinal);
        var note = customer.IndexOf("PropertyMetadata(3, \"Note\"", StringComparison.Ordinal);
        Assert.True(street > 0 && street < city && city < note);
        Assert.Contains("MaxLength = 20", customer, StringComparison.Ordinal);
        Assert.Contains("columnName: \"Longitude\"", customer, StringComparison.Ordinal);
        Assert.Contains("Precision = 9, Scale = 2", customer, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOwnerTakesOneSlotPerMemberAndTheNextPropertyContinuesAfterThem()
    {
        var customer = TreeOf(GeneratorHarness.Run(Usings + Types + Entities), "Customer");

        // Lite level: Id is slot 0, Name 1, ShipTo 2 to 4, BillTo 5 to 7, Place 8 to 10, Last 11; the slots after the class's own: 12.
        Assert.Contains("case nameof(Name): return 1;", customer, StringComparison.Ordinal);
        Assert.Contains("SpoValueChanging(2, nameof(ShipTo)", customer, StringComparison.Ordinal);
        Assert.Contains("SpoValueChanging(5, nameof(BillTo)", customer, StringComparison.Ordinal);
        Assert.Contains("SpoValueChanging(8, nameof(Place)", customer, StringComparison.Ordinal);
        Assert.Contains("case nameof(Last): return 11;", customer, StringComparison.Ordinal);
        Assert.Contains("const int SpoSlotEnd = 12;", customer, StringComparison.Ordinal);
        // The metadata lists the first slot of each property.
        Assert.Contains("new int[] { 0, 1, 2, 5, 8, 11 }", customer, StringComparison.Ordinal);
    }

    [Fact]
    public void ADerivedClassContinuesAfterTheSlotsOfItsParentsValueType()
    {
        var run = GeneratorHarness.Run(Usings + Types + Entities
            + "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3803\"), SpoMapInheritance(SpoInheritance.ParentTable)] public sealed partial class VipCustomer : Customer { [SpoField(20)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); } }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("case nameof(Rank): return 12;", TreeOf(run, "VipCustomer"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRowCodeReadsAndWritesEveryMemberSlotAndTheSetterTracksMembers()
    {
        var customer = TreeOf(GeneratorHarness.Run(Usings + Types + Entities), "Customer");

        Assert.Contains("reader.IsPresent(2)", customer, StringComparison.Ordinal);
        Assert.Contains("IsSlotWritten(4, changedOnly)", customer, StringComparison.Ordinal);
        Assert.Contains("SpoValueMemberChanged(3,", customer, StringComparison.Ordinal);
        Assert.Contains("SpoValueChanging(2, nameof(ShipTo)", customer, StringComparison.Ordinal);
        Assert.Contains("Create = static m =>", customer, StringComparison.Ordinal);
    }

    [Fact]
    public void AnIndexNamesAMemberByPathAndTheGeneratorChecksTheNames()
    {
        const string Indexed = "[SpoIndex(\"ShipTo.City\", nameof(Name))]\n[SpoIndex(\"ShipTo.Street\", Unique = true)]\n";
        var good = GeneratorHarness.Run(Usings + Types + Entities.Replace("[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3801\")] public partial class Customer", Indexed + "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3801\")] public partial class Customer"));
        Assert.Empty(good.GeneratorDiagnostics);
        // 2^30 + owner 7 * 1024 + member 2 (City) and 1 (Street): the number the migration snapshot gives the member column.
        var tree = TreeOf(good, "Customer");
        Assert.Contains($"new int[] {{ {(1 << 30) + 7 * 1024 + 2}, 1 }}", tree, StringComparison.Ordinal);
        Assert.Contains($"new int[] {{ {(1 << 30) + 7 * 1024 + 1} }}", tree, StringComparison.Ordinal);

        foreach (var path in new[] { "ShipTo.Missing", "Name.City", "ShipTo.City.X", "Missing.City" })
        {
            var bad = GeneratorHarness.Run(Usings + Types + Entities.Replace("[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3801\")] public partial class Customer", $"[SpoIndex(\"{path}\")]\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3801\")] public partial class Customer"));
            Assert.Equal("SPO0055", Assert.Single(bad.GeneratorDiagnostics).Id);
        }
    }
}
