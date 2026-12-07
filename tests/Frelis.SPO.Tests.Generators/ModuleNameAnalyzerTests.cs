using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ModuleNameAnalyzerTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Modules;\n";
    private const string Members = "public IEnumerable<EntityMetadata> Entities => [];";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(Usings + code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(ISpoModule).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new ModuleNameAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id == "SPO0014")];
    }

    [Fact]
    public async Task ModuleWithSuffixIsAccepted() =>
        Assert.Empty(await AnalyzeAsync($"public sealed class CustomerModule : ISpoModule {{ {Members} }}"));

    [Fact]
    public async Task ModuleWithoutSuffixIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync($"public sealed class Customers : ISpoModule {{ {Members} }}"));
        Assert.Equal("SPO0014", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'Customers'", diagnostic.GetMessage());
    }

    [Fact]
    public async Task AbstractBaseImplementingModuleIsReported() =>
        Assert.Single(await AnalyzeAsync($"public abstract class FeatureBase : ISpoModule {{ {Members} }}"));

    [Fact]
    public async Task ClassWithoutModuleInterfaceIsNotChecked() =>
        Assert.Empty(await AnalyzeAsync("public sealed class Customers { }"));

    [Fact]
    public async Task ClassInheritingModuleThroughBaseIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(
            $"public abstract class SalesModule : ISpoModule {{ {Members} }} public sealed class Shop : SalesModule {{ }}"));
        Assert.Contains("'Shop'", diagnostic.GetMessage());
    }
}
