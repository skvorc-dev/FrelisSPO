using System.Collections.Immutable;
using Frelis.SPO.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

internal static class CodeFixHarness
{
    public const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    public const string AssemblyName = "TestModel";
    public const string ExistingId = "e51bf44a-3713-47e7-9cbd-f47dc5c440e9";
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp14);

    public static Document AddDocument(AdhocWorkspace workspace, string source, string assembly = AssemblyName)
    {
        var baseline = GeneratorHarness.CreateCompilation();
        var project = workspace.AddProject(assembly, LanguageNames.CSharp)
            .WithParseOptions(ParseOptions).WithCompilationOptions(baseline.Options).WithMetadataReferences(baseline.References);
        var document = project.AddDocument("Model.cs", SourceText.From(Usings + source), filePath: $"/consumer/{assembly}/Model.cs");
        Assert.True(workspace.TryApplyChanges(document.Project.Solution));
        return document;
    }

    public static async Task<ImmutableArray<Diagnostic>> DiagnosticsAsync(Document document)
    {
        var compilation = Assert.IsAssignableFrom<Compilation>(await document.Project.GetCompilationAsync());
        var analyzers = await compilation.WithAnalyzers([new UntrackedSetterAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        var additional = new List<AdditionalText>();
        foreach (var file in document.Project.AdditionalDocuments)
            additional.Add(new InMemoryAdditionalText(file.FilePath ?? file.Name, (await file.GetTextAsync()).ToString()));
        CSharpGeneratorDriver.Create([new SpoMetadataGenerator().AsSourceGenerator()], additional, parseOptions: ParseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generated);
        return [.. analyzers, .. generated, .. updated.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
    }

    public static async Task<IReadOnlyList<CodeAction>> ActionsAsync(CodeFixProvider provider, TextDocument document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic.Location.SourceSpan, [diagnostic],
            (action, _) => actions.Add(action), CancellationToken.None));
        return actions;
    }

    public static async Task<Solution> ApplyAsync(CodeAction action) =>
        Assert.Single((await action.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>()).ChangedSolution;
}
