using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Declared string length (card P1.F8.8, D-130): <c>[SpoMaxLength]</c> on a string property, or on a class for its string
/// <c>Id</c>, becomes <c>PropertyMetadata.MaxLength</c>; anything else is a generator error.
/// </summary>
public sealed class MaxLengthDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    private static string Source(string members, string classAttribute = "", string baseClass = "SPOLiteObject<string>") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        {{classAttribute}}
        [SpoEntity("{{Id1}}")]
        public partial class Product : {{baseClass}}
        {
            {{members}}
        }
        [SpoEntity("{{Id2}}")]
        public partial class Maker : SPOLiteObject<string>
        {
            [SpoField(1)] public partial string Name { get; set; } = "";
        }
        public static class Probe { public static EntityMetadata Get() => Product.SpoMetadata; }
        """;

    private static EntityMetadata Probe(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(stream.ToArray()).GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    private const string Members = """
        [SpoField(1), SpoMaxLength(40)] public partial string Name { get; set; } = "";
        [SpoField(2), SpoMaxLength(1)] public partial string? Grade { get; set; }
        [SpoField(3), SpoMaxLength(1073741823)] public partial string Text { get; set; } = "";
        [SpoField(4)] public partial string Free { get; set; } = "";
        [SpoField(5)] public partial int Stock { get; set; }
        [SpoField(6), SpoAssociation("Product-Maker")] public partial Maker? Maker { get; set; }
        """;

    [Fact]
    public void TheMetadataCarriesTheLengthOfEachPropertyThatDeclaresOne()
    {
        var properties = Probe(Source(Members)).Properties.ToDictionary(p => p.ClrName, p => p.MaxLength);

        Assert.Equal((40, 1, 1073741823), (properties["Name"], properties["Grade"], properties["Text"]));
        Assert.Null(properties["Free"]);
        Assert.Null(properties["Stock"]);
        Assert.Null(properties["Maker"]);
        // Without the attribute on the class the string Id has no length.
        Assert.Null(properties["Id"]);
    }

    [Fact]
    public void OnTheClassItIsTheLengthOfTheStringId()
    {
        var properties = Probe(Source(Members, "[SpoMaxLength(12)]")).Properties.ToDictionary(p => p.ClrName, p => p.MaxLength);

        Assert.Equal(12, properties["Id"]);
        Assert.Equal(40, properties["Name"]);
    }

    [Fact]
    public void TheGeneratedSourceCarriesTheNumberAndReadsNoAttributeAtRunTime()
    {
        var generated = string.Concat(GeneratorHarness.Run(Source(Members, "[SpoMaxLength(12)]")).GeneratedTrees.Select(t => t.ToString()));

        Assert.Contains("MaxLength = 40", generated, StringComparison.Ordinal);
        Assert.Contains("MaxLength = 12", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoMaxLengthAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetCustomAttribute", generated, StringComparison.Ordinal);
    }

    private static Diagnostic Only(string source)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        return diagnostic;
    }

    [Theory]
    [InlineData("[SpoField(1), SpoMaxLength(5)] public partial int Stock { get; set; }", "Stock")]
    [InlineData("[SpoField(1), SpoMaxLength(5)] public partial System.Guid Code { get; set; }", "Code")]
    [InlineData("[SpoField(1), SpoMaxLength(5)] public partial byte[]? Hash { get; set; }", "Hash")]
    // A reference stores a key; its length is the one its target's class declares.
    [InlineData("[SpoField(1), SpoMaxLength(5), SpoAssociation(\"Product-Maker\")] public partial Maker? Maker { get; set; }", "Maker")]
    public void OnAPropertyThatIsNotAStringItIsSpo0060(string member, string name)
    {
        var diagnostic = Only(Source(member));

        Assert.Equal("SPO0060", diagnostic.Id);
        Assert.Contains($"'{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPOLiteObject<System.Guid>")]
    [InlineData("SPOLiteObject<int>")]
    [InlineData("SPOBaseObject")]
    public void OnAClassWhoseIdIsNotAStringItIsSpo0060(string baseClass)
    {
        var diagnostic = Only(Source("[SpoField(1)] public partial string Name { get; set; } = \"\";", "[SpoMaxLength(12)]", baseClass));

        Assert.Equal("SPO0060", diagnostic.Id);
        Assert.Contains("'Id'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        // Reported at the attribute, in front of [SpoEntity].
        Assert.Equal(3, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1073741824)]
    [InlineData(int.MaxValue)]
    public void ALengthOutOfRangeIsSpo0061OnAPropertyAndOnAClass(int length)
    {
        var onProperty = Only(Source($"[SpoField(1), SpoMaxLength({length})] public partial string Name {{ get; set; }} = \"\";"));
        Assert.Equal("SPO0061", onProperty.Id);
        Assert.Contains(length.ToString(CultureInfo.InvariantCulture), onProperty.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var onClass = Only(Source("[SpoField(1)] public partial string Name { get; set; } = \"\";", $"[SpoMaxLength({length})]"));
        Assert.Equal("SPO0061", onClass.Id);
    }

    [Theory]
    [InlineData("SPO0060", "[SpoField(1), SpoMaxLength(5)] public partial int Stock { get; set; }", "en", "and not a string")]
    [InlineData("SPO0060", "[SpoField(1), SpoMaxLength(5)] public partial int Stock { get; set; }", "de", "und kein string ist")]
    [InlineData("SPO0060", "[SpoField(1), SpoMaxLength(5)] public partial int Stock { get; set; }", "es", "y no un string")]
    [InlineData("SPO0060", "[SpoField(1), SpoMaxLength(5)] public partial int Stock { get; set; }", "hr", "a ne string")]
    [InlineData("SPO0061", "[SpoField(1), SpoMaxLength(0)] public partial string Name { get; set; } = \"\";", "en", "a length is from 1 to 1073741823")]
    [InlineData("SPO0061", "[SpoField(1), SpoMaxLength(0)] public partial string Name { get; set; } = \"\";", "de", "eine Länge liegt zwischen 1 und 1073741823")]
    [InlineData("SPO0061", "[SpoField(1), SpoMaxLength(0)] public partial string Name { get; set; } = \"\";", "es", "una longitud va de 1 a 1073741823")]
    [InlineData("SPO0061", "[SpoField(1), SpoMaxLength(0)] public partial string Name { get; set; } = \"\";", "hr", "duljina je od 1 do 1073741823")]
    public void EachMessageIsTranslated(string id, string member, string culture, string expected)
    {
        var diagnostic = Only(Source(member));

        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }
}
