using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// The default property (card P1.F5.1c, D-74): <c>[System.ComponentModel.DefaultProperty]</c> on an entity class becomes
/// <c>EntityMetadata.DefaultProperty</c>, as a literal in the generated source.
/// </summary>
public sealed class DefaultPropertyTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static string Entity(string attribute, string body = "[SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = \"\"; [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); } public string Shown => Name; [SpoAlias] public bool IsLong => Rank > 5;") => $$"""
        using System.ComponentModel;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        {{attribute}}
        [SpoEntity("{{Id1}}")]
        public partial class Customer : SPOBaseObject
        {
            {{body}}
        }
        public static class Probe { public static EntityMetadata Get() => Customer.SpoMetadata; }
        """;

    private static EntityMetadata Probe(GeneratorRun run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    [Theory]
    [InlineData("[DefaultProperty(nameof(Customer.Name))]", "Name")]
    [InlineData("[DefaultProperty(\"Rank\")]", "Rank")]
    [InlineData("[System.ComponentModel.DefaultPropertyAttribute(\"Name\")]", "Name")]
    // A property of the base chain is a persistent property of the class too.
    [InlineData("[DefaultProperty(\"Id\")]", "Id")]
    [InlineData("[DefaultProperty(nameof(Customer.CreatedAt))]", "CreatedAt")]
    public void TheNameOfTheAttributeIsInTheMetadata(string attribute, string expected)
    {
        var run = GeneratorHarness.Run(Entity(attribute));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Equal(expected, Probe(run).DefaultProperty);
    }

    [Theory]
    [InlineData("")]
    // The attribute's own "none": a null or empty name declares no default property.
    [InlineData("[DefaultProperty(null)]")]
    [InlineData("[DefaultProperty(\"\")]")]
    public void WithoutTheAttributeOrWithoutANameItIsNull(string attribute)
    {
        var run = GeneratorHarness.Run(Entity(attribute));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Null(Probe(run).DefaultProperty);
        Assert.DoesNotContain("DefaultProperty", Assert.Single(run.GeneratedTrees).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheGeneratedSourceCarriesTheLiteralNameAndReadsNoAttributeAtRunTime()
    {
        var generated = Assert.Single(GeneratorHarness.Run(Entity("[DefaultProperty(nameof(Customer.Name))]")).GeneratedTrees).ToString();

        Assert.Contains("DefaultProperty = \"Name\",", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("DefaultPropertyAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetCustomAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Reflection", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Shown")] // a property without [SpoField]
    [InlineData("IsLong")] // a boolean alias: a label needs a value, which only a later alias subset gives
    [InlineData("Missing")]
    [InlineData("name")] // names are case-sensitive
    public void ANameThatIsNotAPersistentPropertyIsAnError(string name)
    {
        var run = GeneratorHarness.Run(Entity($"[DefaultProperty(\"{name}\")]"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0046", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Shop.Model.Customer'", message, StringComparison.Ordinal);
        Assert.Contains($"'{name}'", message, StringComparison.Ordinal);
        // Reported at the attribute: the fifth line of the source, in front of [SpoEntity].
        Assert.Equal(4, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData("en", "which is not a persistent property of the class or its base classes")]
    [InlineData("de", "das keine persistente Eigenschaft der Klasse oder ihrer Basisklassen ist")]
    [InlineData("es", "que no es una propiedad persistente de la clase ni de sus clases base")]
    [InlineData("hr", "što nije perzistentno svojstvo klase ni njezinih baznih klasa")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Entity("[DefaultProperty(\"Missing\")]")).GeneratorDiagnostics);

        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }

    // An entity cannot have a persistent parent before step F2b, so the walk along the base chain is tested on the symbols themselves.
    private static (string? Name, AttributeData? Attribute) Resolve(string source, string type)
    {
        var compilation = GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText(
            "using System.ComponentModel;\nusing Frelis.SPO.Abstractions.Entities;\n" + source, new CSharpParseOptions(LanguageVersion.Latest)));
        return SpoMetadataGenerator.DefaultPropertyOf(compilation.GetTypeByMetadataName(type)!);
    }

    [Fact]
    public void TheNameIsInheritedFromTheNearestParentThatDeclaresOne()
    {
        const string Source = """
            [DefaultProperty("Title")] public class Root : SPOBaseObject { }
            public class Middle : Root { }
            public class Leaf : Middle { }
            """;

        Assert.Equal("Title", Resolve(Source, "Root").Name);
        Assert.Equal("Title", Resolve(Source, "Middle").Name);
        Assert.Equal("Title", Resolve(Source, "Leaf").Name);
        // The attribute found is the parent's, so an error would be reported where it is written.
        Assert.Equal("Root", Resolve(Source, "Leaf").Attribute!.ApplicationSyntaxReference!.GetSyntax().FirstAncestorOrSelf<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()!.Identifier.Text);
    }

    [Fact]
    public void AClassesOwnAttributeWinsOverItsParents()
    {
        const string Source = """
            [DefaultProperty("Title")] public class Root : SPOBaseObject { }
            [DefaultProperty("Code")] public class Middle : Root { }
            public class Leaf : Middle { }
            [DefaultProperty("")] public class Silent : Middle { }
            public class Plain : SPOBaseObject { }
            """;

        Assert.Equal("Code", Resolve(Source, "Middle").Name);
        Assert.Equal("Code", Resolve(Source, "Leaf").Name);
        Assert.Equal("Title", Resolve(Source, "Root").Name);
        // An own attribute without a name declares "none" and still wins.
        Assert.Null(Resolve(Source, "Silent").Name);
        Assert.NotNull(Resolve(Source, "Silent").Attribute);
        Assert.Equal((null, null), Resolve(Source, "Plain"));
    }
}
