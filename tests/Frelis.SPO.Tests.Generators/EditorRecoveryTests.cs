using System.Globalization;
using Frelis.SPO.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class EditorRecoveryTests
{
    private const string EditedId = "e49e3194-a682-4d51-88c2-9fd07ced7433";
    private const string StableId = "55291c89-63bd-43c6-b5fa-7088d66ccbfd";
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    private static SyntaxTree Edit(string member = "", string id = EditedId) => CSharpSyntaxTree.ParseText($$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        [SpoEntity("{{id}}")]
        public partial class EditedOrder : SPOBaseObject
        {
            {{member}}
        }
        """, ParseOptions, path: "EditedOrder.cs");

    private static SyntaxTree Stable() => CSharpSyntaxTree.ParseText($$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        [SpoEntity("{{StableId}}")]
        public partial class StableOrder : SPOBaseObject { }
        """, ParseOptions, path: "StableOrder.cs");

    private static GeneratorDriver NewDriver() => CSharpGeneratorDriver.Create(
        [new SpoMetadataGenerator().AsSourceGenerator()], parseOptions: ParseOptions);

    private static GeneratorRunResult RunResult(GeneratorDriver driver)
    {
        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Null(result.Exception);
        return result;
    }

    private static SourceText Metadata(GeneratorRunResult result, string className) =>
        Assert.Single(result.GeneratedSources, source =>
            source.HintName.StartsWith(className + "_", StringComparison.Ordinal)
            && source.HintName.EndsWith(".SpoMetadata.g.cs", StringComparison.Ordinal)).SourceText;

    [Fact]
    public void AnUnfinishedMemberAndAnInvalidEntityIdRecoverInTheSameDriver()
    {
        var original = Edit();
        var compilation = GeneratorHarness.CreateCompilation(original, Stable());
        var driver = NewDriver().RunGenerators(compilation);
        var stable = Metadata(RunResult(driver), "StableOrder");

        var unfinished = Edit("public int Read() => ;");
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation.ReplaceSyntaxTree(original, unfinished), out var incompleteOutput, out _);
        Assert.Contains(incompleteOutput.GetDiagnostics(), diagnostic =>
            diagnostic.Id == "CS1525" && diagnostic.Location.SourceTree == unfinished);
        var incompleteResult = RunResult(driver);
        Assert.DoesNotContain(incompleteResult.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(stable.ToString(), Metadata(incompleteResult, "StableOrder").ToString());
        Metadata(incompleteResult, "EditedOrder");

        var invalid = Edit(id: "unfinished-id");
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(original, invalid));
        var invalidResult = RunResult(driver);
        var error = Assert.Single(invalidResult.Diagnostics, diagnostic => diagnostic.Id == "SPO0002");
        Assert.Contains("EditedOrder", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(invalid.FilePath, error.Location.GetLineSpan().Path);
        Assert.DoesNotContain(invalidResult.GeneratedSources, source => source.HintName.StartsWith("EditedOrder_", StringComparison.Ordinal));
        Assert.Equal(stable.ToString(), Metadata(invalidResult, "StableOrder").ToString());

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var repairedOutput, out _);
        var repaired = RunResult(driver);
        Assert.DoesNotContain(repaired.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(repairedOutput.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Metadata(repaired, "EditedOrder");
    }

    [Fact]
    public void ChangingOneMappedEntityDoesNotRenderItsUnchangedNeighborAgain()
    {
        var original = Edit();
        var compilation = GeneratorHarness.CreateCompilation(original, Stable());
        var driver = NewDriver().RunGenerators(compilation);
        var before = RunResult(driver);
        var changed = Edit("[SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }");

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation.ReplaceSyntaxTree(original, changed), out var output, out _);

        var after = RunResult(driver);
        Assert.DoesNotContain(output.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.NotEqual(Metadata(before, "EditedOrder").ToString(), Metadata(after, "EditedOrder").ToString());
        Assert.Same(Metadata(before, "StableOrder"), Metadata(after, "StableOrder"));
    }

    [Fact]
    public void IntroducingAndRemovingADuplicateIdUpdatesBothEntitiesInTheSameDriver()
    {
        var original = Edit();
        var compilation = GeneratorHarness.CreateCompilation(original, Stable());
        var driver = NewDriver().RunGenerators(compilation);
        var before = RunResult(driver);
        var edited = Metadata(before, "EditedOrder").ToString();
        var stable = Metadata(before, "StableOrder").ToString();

        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(original, Edit(id: StableId)));
        var duplicate = RunResult(driver);
        Assert.Equal(2, duplicate.Diagnostics.Count(diagnostic => diagnostic.Id == "SPO0003"));
        Assert.DoesNotContain(duplicate.GeneratedSources, source => source.HintName.EndsWith(".SpoMetadata.g.cs", StringComparison.Ordinal));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var repaired = RunResult(driver);
        Assert.DoesNotContain(output.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(edited, Metadata(repaired, "EditedOrder").ToString());
        Assert.Equal(stable, Metadata(repaired, "StableOrder").ToString());
    }
}
