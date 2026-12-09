using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class UntrackedSetterAnalyzerTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string EntityId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private const string Address = "[SpoValueType] public readonly record struct Address([property: SpoField(1)] int Number);";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(Usings + code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(SPOLiteObject<>).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new UntrackedSetterAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id is "SPO0042" or "SPO0193")];
    }

    private static string Entity(string property, bool persistent = true) =>
        $"{(persistent ? $"[SpoEntity(\"{EntityId}\")] " : "")}public partial class Customer : SPOLiteObject<int> {{ private string _name = \"\"; {property} }}";

    private static string Field(string setter) =>
        $"[SpoField(1)] public string Name {{ get => _name; set {{ {setter} }} }}";

    [Theory]
    [InlineData("[SpoField(1)] public Address ShipTo { get; set; }")]
    [InlineData("[SpoField(1)] public Address ShipTo { get => GetPropertyValue<Address>(nameof(ShipTo)); set => SetPropertyValue(nameof(ShipTo), value); }")]
    public async Task ComplexSetterWithoutAFieldUsesTheMigrationDiagnostic(string property)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Address + Entity(property)));

        Assert.Equal("SPO0193", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("SetPropertyValue(nameof(ShipTo), ref field, value)", diagnostic.GetMessage());
    }

    [Fact]
    public async Task FieldBackedComplexSetterIsAccepted() =>
        Assert.Empty(await AnalyzeAsync(Address + Entity(
            "[SpoField(1)] public Address? ShipTo { get => field; set => SetPropertyValue(ref field, value); }")));

    [Fact]
    public async Task SetterWithoutCallIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Entity(Field("_name = value;"))));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'Customer.Name'", diagnostic.GetMessage());
    }

    [Fact]
    public async Task SetterWithWrongNameIsReported() =>
        Assert.Single(await AnalyzeAsync(Entity(Field("SetPropertyValue(\"Other\", ref _name, value);"))));

    [Fact]
    public async Task SetterWithWrongNameofIsReported() =>
        Assert.Single(await AnalyzeAsync(Entity(Field("SetPropertyValue(nameof(Id), ref _name, value);"))));

    [Fact]
    public async Task NameofWithFieldFormIsAccepted() =>
        Assert.Empty(await AnalyzeAsync(Entity(Field("SetPropertyValue(nameof(Name), ref _name, value);"))));

    [Fact]
    public async Task StringNameWithFieldFormIsAccepted() =>
        Assert.Empty(await AnalyzeAsync(Entity(Field("SetPropertyValue(\"Name\", ref _name, value);"))));

    [Fact]
    public async Task CallerMemberNameFormIsAccepted() =>
        Assert.Empty(await AnalyzeAsync(Entity(Field("SetPropertyValue(ref _name, value);"))));

    [Fact]
    public async Task NoBackingFieldFormIsAccepted() =>
        Assert.Empty(await AnalyzeAsync(Entity(Field("SetPropertyValue(nameof(Name), value);"))));

    [Fact]
    public async Task ExpressionBodiedSetterWithoutCallIsReported() =>
        Assert.Single(await AnalyzeAsync(Entity("[SpoField(1)] public string Name { get => _name; set => _name = value; }")));

    [Fact]
    public async Task PartialPropertyIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("[SpoField(1)] public partial string Name { get; set; }")));

    [Fact]
    public async Task GetOnlyPropertyIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("[SpoField(1)] public string Name => _name;")));

    [Fact]
    public async Task AutoPropertyIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Entity("[SpoField(1)] public string Name { get; set; } = \"\";")));
        Assert.Contains("'Customer.Name'", diagnostic.GetMessage());
        Assert.Contains("SetPropertyValue", diagnostic.GetMessage());
    }

    [Fact]
    public async Task InitOnlyAutoPropertyIsReported() =>
        Assert.Single(await AnalyzeAsync(Entity("[SpoField(1)] public string Name { get; init; } = \"\";")));

    [Fact]
    public async Task PartialAutoPropertyWithInitializerIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("[SpoField(1)] public partial string Name { get; set; } = \"\";")));

    [Fact]
    public async Task AutoPropertyWithoutSpoFieldIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("public string Name { get; set; } = \"\";")));

    [Fact]
    public async Task AutoPropertyOfAClassThatIsNotPersistentIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("[SpoField(1)] public string Name { get; set; } = \"\";", persistent: false)));

    [Fact]
    public async Task PropertyWithoutSpoFieldIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity("public string Name { get => _name; set { _name = value; } }")));

    [Fact]
    public async Task ClassThatIsNotPersistentIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Entity(Field("_name = value;"), persistent: false)));

    [Theory]
    [InlineData("de", "werden nicht verfolgt")]
    [InlineData("hr", "se ne prate")]
    [InlineData("es", "no se registran")]
    public async Task MessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var diagnostic = Assert.Single(await AnalyzeAsync(Entity(Field("_name = value;"))));
            Assert.Contains(expected, diagnostic.GetMessage());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
