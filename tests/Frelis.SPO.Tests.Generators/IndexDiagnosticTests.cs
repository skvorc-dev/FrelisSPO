using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Declared indexes (card P1.F8.7, D-130): <c>[SpoIndex]</c> on an entity class becomes <c>EntityMetadata.Indexes</c>, by field
/// number, and each rule about it is a generator error at the attribute.
/// </summary>
public sealed class IndexDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    private const string Fields = """
        [SpoField(1)] public int Company { get => field; set => SetPropertyValue(nameof(Company), ref field, value); }
        [SpoField(2), SpoMaxLength(20)] public string Series { get => field; set => SetPropertyValue(nameof(Series), ref field, value); } = "";
        [SpoField(3)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
        [SpoField(4)] public long? Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
        [SpoField(7), SpoAssociation("Invoice-Customer")] public partial Customer? Customer { get; set; }
        public string Shown => Series;
        """;

    private static string Entity(string attributes, string baseClass = "SPOBaseObject", string classAttributes = "") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        {{attributes}}
        {{classAttributes}}[SpoEntity("{{Id1}}")]
        public partial class Invoice : {{baseClass}}
        {
            {{Fields}}
        }
        [SpoEntity("{{Id2}}")]
        public partial class Customer : SPOBaseObject
        {
            [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
        }
        public static class Probe { public static EntityMetadata Get() => Invoice.SpoMetadata; }
        """;

    private static EntityMetadata Probe(GeneratorRun run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    private static IReadOnlyList<IndexMetadata> Indexes(string attributes, string baseClass = "SPOBaseObject")
    {
        var run = GeneratorHarness.Run(Entity(attributes, baseClass));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        return Probe(run).Indexes;
    }

    [Fact]
    public void WithoutTheAttributeThereIsNoIndexAndNothingIsGeneratedForIt()
    {
        var run = GeneratorHarness.Run(Entity(""));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(Probe(run).Indexes);
        Assert.DoesNotContain("IndexMetadata", string.Concat(run.GeneratedTrees.Select(t => t.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public void ASingleColumnIndexIsRecordedByFieldNumber()
    {
        var index = Assert.Single(Indexes("[SpoIndex(nameof(Invoice.Series))]"));

        Assert.Equal([2], index.FieldNumbers);
        Assert.Equal((false, null, SpoIndexCondition.None), (index.IsUnique, index.Name, index.Condition));
    }

    [Fact]
    public void AMultiColumnUniqueIndexKeepsTheOrderOfTheNames()
    {
        var index = Assert.Single(Indexes("[SpoIndex(nameof(Invoice.Year), nameof(Invoice.Company), nameof(Invoice.Series), nameof(Invoice.Number), Unique = true, Name = \"ux_invoice_number\")]"));

        Assert.Equal([3, 1, 2, 4], index.FieldNumbers);
        Assert.Equal((true, "ux_invoice_number", SpoIndexCondition.None), (index.IsUnique, index.Name, index.Condition));
    }

    [Theory]
    [InlineData("SpoIndexCondition.NotDeleted", SpoIndexCondition.NotDeleted)]
    [InlineData("SpoIndexCondition.NotNull", SpoIndexCondition.NotNull)]
    [InlineData("SpoIndexCondition.None", SpoIndexCondition.None)]
    public void AConditionalIndexCarriesItsCondition(string written, SpoIndexCondition expected)
    {
        var index = Assert.Single(Indexes($"[SpoIndex(\"Number\", Unique = true, Condition = {written})]"));

        Assert.Equal(expected, index.Condition);
        Assert.True(index.IsUnique);
    }

    [Fact]
    public void ReferencesAndInheritedSystemPropertiesCanBeIndexedAndSeveralIndexesKeepTheirOrder()
    {
        var indexes = Indexes("""
            [SpoIndex(nameof(Invoice.Customer), nameof(Invoice.Year))]
            [SpoIndex(nameof(Invoice.CreatedAt))]
            [SpoIndex("Id", "IsDeleted", Name = "")]
            """);

        // The reference is its field (7); CreatedAt, Id and IsDeleted are the reserved numbers of the base class.
        Assert.Equal(3, indexes.Count);
        Assert.Equal([7, 3], indexes[0].FieldNumbers);
        Assert.Equal([1000002], indexes[1].FieldNumbers);
        Assert.Equal([1000001, 1000004], indexes[2].FieldNumbers);
        // An empty name is no name.
        Assert.Null(indexes[2].Name);
    }

    [Fact]
    public void TheGeneratedSourceCarriesLiteralsAndReadsNoAttributeAtRunTime()
    {
        var generated = string.Concat(GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", \"Number\", Unique = true, Name = \"ux_n\", Condition = SpoIndexCondition.NotDeleted)]"))
            .GeneratedTrees.Select(t => t.ToString()));

        Assert.Contains("new global::Frelis.SPO.Abstractions.Metadata.IndexMetadata(new int[] { 3, 4 }, true, \"ux_n\", global::Frelis.SPO.Abstractions.Metadata.SpoIndexCondition.NotDeleted),",
            generated, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoIndexAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetCustomAttribute", generated, StringComparison.Ordinal);
    }

    // ---- errors: one per rule, reported at the attribute (the fourth line of the source) ----

    private static Diagnostic Only(string attributes, string baseClass = "SPOBaseObject", string classAttributes = "")
    {
        var run = GeneratorHarness.Run(Entity(attributes, baseClass, classAttributes));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(3, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        return diagnostic;
    }

    [Theory]
    [InlineData("Shown")] // a property without [SpoField]
    [InlineData("Missing")]
    [InlineData("series")] // names are case-sensitive
    [InlineData("")]
    public void ANameThatIsNotAPersistentPropertyIsSpo0055(string name)
    {
        var diagnostic = Only($"[SpoIndex(\"Year\", \"{name}\")]");

        Assert.Equal("SPO0055", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Shop.Model.Invoice'", message, StringComparison.Ordinal);
        Assert.Contains($"'{name}'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePropertyTwiceInOneIndexIsSpo0056()
    {
        var diagnostic = Only("[SpoIndex(\"Year\", \"Series\", \"Year\")]");

        Assert.Equal("SPO0056", diagnostic.Id);
        Assert.Contains("'Year'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void TwoIndexesWithTheSameExplicitNameAreSpo0057()
    {
        var run = GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", Name = \"by_period\")]\n[SpoIndex(\"Series\", Name = \"by_period\")]"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0057", diagnostic.Id);
        Assert.Contains("'by_period'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        // Reported at the second attribute; the first index stays.
        Assert.Equal(4, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData("[SpoIndex]")]
    [InlineData("[SpoIndex()]")]
    [InlineData("[SpoIndex(Unique = true)]")]
    [InlineData("[SpoIndex(new string[0])]")]
    [InlineData("[SpoIndex((string[])null!)]")]
    public void AnEmptyListIsSpo0058(string attribute)
    {
        var diagnostic = Only(attribute);

        Assert.Equal("SPO0058", diagnostic.Id);
        Assert.Contains("'Shop.Model.Invoice'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void NotDeletedOnALiteClassIsSpo0059()
    {
        // A lite class has no system fields, so its own fields are indexed and the condition has nothing to test.
        var run = GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", "SPOLiteObject<System.Guid>"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0059", diagnostic.Id);
        Assert.Contains("'Shop.Model.Invoice'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void NotDeletedOnAClassThatSwitchesSoftDeleteOffIsSpo0059()
    {
        var run = GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", classAttributes: "[SpoSoftDelete(false)]\n"));

        Assert.Equal("SPO0059", Assert.Single(run.GeneratorDiagnostics).Id);
        // With soft delete written as on, or left to the model, the generator has nothing to say: the model decides (SPO1119).
        Assert.Empty(GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", classAttributes: "[SpoSoftDelete]\n")).GeneratorDiagnostics);
        Assert.Empty(GeneratorHarness.Run(Entity("[SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]")).GeneratorDiagnostics);
    }

    [Fact]
    public void OneMistakeGivesOneErrorAndEachWrongIndexItsOwn()
    {
        Assert.Equal("SPO0055", Assert.Single(GeneratorHarness.Run(Entity("[SpoIndex(\"Missing\")]\n[SpoIndex(\"Year\")]")).GeneratorDiagnostics).Id);
        Assert.Equal(["SPO0055", "SPO0056", "SPO0058"],
            GeneratorHarness.Run(Entity("[SpoIndex(\"Missing\")]\n[SpoIndex(\"Year\", \"Year\")]\n[SpoIndex]")).GeneratorDiagnostics.Select(d => d.Id).Order());
    }

    [Theory]
    [InlineData("SPO0055", "[SpoIndex(\"Missing\")]", "en", "which is not a persistent property of the class or its base classes")]
    [InlineData("SPO0055", "[SpoIndex(\"Missing\")]", "de", "das keine persistente Eigenschaft der Klasse oder ihrer Basisklassen ist")]
    [InlineData("SPO0055", "[SpoIndex(\"Missing\")]", "es", "que no es una propiedad persistente de la clase ni de sus clases base")]
    [InlineData("SPO0055", "[SpoIndex(\"Missing\")]", "hr", "što nije perzistentno svojstvo klase ni njezinih baznih klasa")]
    [InlineData("SPO0056", "[SpoIndex(\"Year\", \"Year\")]", "en", "a column can be in an index once")]
    [InlineData("SPO0056", "[SpoIndex(\"Year\", \"Year\")]", "de", "eine Spalte kann nur einmal in einem Index stehen")]
    [InlineData("SPO0056", "[SpoIndex(\"Year\", \"Year\")]", "es", "una columna solo puede estar una vez en un índice")]
    [InlineData("SPO0056", "[SpoIndex(\"Year\", \"Year\")]", "hr", "stupac može biti u indeksu samo jednom")]
    [InlineData("SPO0057", "[SpoIndex(\"Year\", Name = \"n\")][SpoIndex(\"Series\", Name = \"n\")]", "en", "declares two indexes with the name")]
    [InlineData("SPO0057", "[SpoIndex(\"Year\", Name = \"n\")][SpoIndex(\"Series\", Name = \"n\")]", "de", "deklariert zwei Indizes mit dem Namen")]
    [InlineData("SPO0057", "[SpoIndex(\"Year\", Name = \"n\")][SpoIndex(\"Series\", Name = \"n\")]", "es", "declara dos índices con el nombre")]
    [InlineData("SPO0057", "[SpoIndex(\"Year\", Name = \"n\")][SpoIndex(\"Series\", Name = \"n\")]", "hr", "deklarira dva indeksa s imenom")]
    [InlineData("SPO0058", "[SpoIndex]", "en", "names no property")]
    [InlineData("SPO0058", "[SpoIndex]", "de", "nennt keine Eigenschaft")]
    [InlineData("SPO0058", "[SpoIndex]", "es", "no nombra ninguna propiedad")]
    [InlineData("SPO0058", "[SpoIndex]", "hr", "ne navodi nijedno svojstvo")]
    [InlineData("SPO0059", "[SpoSoftDelete(false)][SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", "en", "but the class has no soft delete")]
    [InlineData("SPO0059", "[SpoSoftDelete(false)][SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", "de", "aber die Klasse hat kein Soft Delete")]
    [InlineData("SPO0059", "[SpoSoftDelete(false)][SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", "es", "pero la clase no tiene borrado lógico")]
    [InlineData("SPO0059", "[SpoSoftDelete(false)][SpoIndex(\"Year\", Condition = SpoIndexCondition.NotDeleted)]", "hr", "ali klasa nema meko brisanje")]
    public void EachMessageIsTranslated(string id, string attributes, string culture, string expected)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Entity(attributes)).GeneratorDiagnostics);

        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }
}
