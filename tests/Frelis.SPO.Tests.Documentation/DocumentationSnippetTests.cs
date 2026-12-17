using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Frelis.SPO.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Documentation;

public sealed class DocumentationSnippetTests(ITestOutputHelper output)
{
    private static readonly string Pages = Path.Combine(AppContext.BaseDirectory, "Pages");
    private static readonly string Inputs = Path.Combine(AppContext.BaseDirectory, "Inputs");
    private static readonly CSharpParseOptions Language = new(LanguageVersion.Latest);
    private static readonly Regex OpeningFence = new(@"^[ \t]*(?<fence>`{3,}|~{3,})(?<info>.*)$");
    private static readonly Regex BlockMarker = new(@"(?m)^\s*// block (?<index>current|\d+)[ \t]*$");

    [Fact]
    public void EveryCSharpBlockCompilesAgainstTheCurrentPackages()
    {
        var assemblies = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = assemblies.Split(Path.PathSeparator).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();
        var usings = File.ReadAllText(Path.Combine(Inputs, "GlobalUsings.txt"));
        using var exampleImage = new MemoryStream();
        var fixture = Compile("DocumentationExamples", usings + File.ReadAllText(Path.Combine(Inputs, "Examples.txt")), references, exampleImage);
        Assert.Empty(fixture);
        references = references.Add(MetadataReference.CreateFromImage(exampleImage.ToArray()));

        var context = File.ReadAllText(Path.Combine(Inputs, "Context.txt"));
        var failures = new List<string>();
        var count = 0;
        foreach (var path in Directory.EnumerateFiles(Pages, "*.md", SearchOption.AllDirectories).Order())
        {
            var relative = Path.GetRelativePath(Pages, path);
            var snippets = Extract(File.ReadAllLines(path), relative).ToArray();
            foreach (var snippet in snippets)
            {
                count++;
                var body = Wrap(snippet, snippets);
                var source = usings + "\nusing DocsExamples;\n" + context + "\nnamespace Snippet\n{\n" + body + "\n}\n";
                var diagnostics = Compile($"DocumentationSnippet{count}", source, references, Stream.Null);
                if (diagnostics.Length != 0)
                    failures.Add($"{snippet.Path}:{snippet.Line} (block {snippet.Ordinal})\n  " + string.Join("\n  ", diagnostics));
            }
        }

        Assert.True(count > 0, "The test output contains no C# documentation snippets.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} C# blocks did not compile.\n\n" + string.Join("\n\n", failures));
        output.WriteLine($"Compiled {count} C# documentation blocks.");
    }

    [Fact]
    public void FindsCSharpFencesIndentedInsideLists()
    {
        string[] lines = ["1. Back up the database.", "   - Use a snapshot.", "     ```csharp", "     var count = 1;", "     ```"];

        var snippet = Assert.Single(Extract(lines, "list.md"));

        Assert.Equal(4, snippet.Line);
        Assert.Equal("     var count = 1;", snippet.Source);
    }

    [Theory]
    [InlineData("page.md")]
    [InlineData("folder\\page.md")]
    public void WrapsCSharpBlocksInWindowsContextFiles(string relative)
    {
        var name = Guid.NewGuid().ToString("N");
        relative = relative.Replace("page", name, StringComparison.Ordinal);
        var context = Path.Combine(Inputs, "Contexts", $"{name}-1.txt");
        File.WriteAllText(context, "class Example\r\n{\r\n    // block current\r\n}\r\n");
        try
        {
            var snippet = Assert.Single(Extract(["```csharp", "int number = 1;", "```"], relative));
            var result = Wrap(snippet, [snippet]);
            Assert.Contains("class Example", result, StringComparison.Ordinal);
            Assert.Contains("int number = 1;", result, StringComparison.Ordinal);
            Assert.Contains(relative.Replace('\\', '/'), result, StringComparison.Ordinal);
            Assert.DoesNotContain("// block current", result, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(context);
        }
    }

    private static string[] Compile(string assembly, string source, IEnumerable<MetadataReference> references, Stream output)
    {
        var tree = CSharpSyntaxTree.ParseText(source, Language, "documentation-context.cs");
        var compilation = CSharpCompilation.Create(assembly, [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([new SpoMetadataGenerator().AsSourceGenerator()], parseOptions: Language)
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var generatorDiagnostics);
        return [.. generatorDiagnostics.Concat(generated.Emit(output).Diagnostics)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString()).Distinct(StringComparer.Ordinal)];
    }

    private static IEnumerable<Snippet> Extract(string[] lines, string relative)
    {
        relative = relative.Replace('\\', '/');
        var ordinal = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var open = OpeningFence.Match(lines[index]);
            if (!open.Success)
                continue;
            var marker = open.Groups["fence"].Value;
            var info = open.Groups["info"].Value.Trim().Split([' ', '\t'], 2)[0];
            var first = index + 1;
            while (++index < lines.Length && !Closes(lines[index], marker))
            {
            }
            if (info.Equals("csharp", StringComparison.OrdinalIgnoreCase) || info.Equals("cs", StringComparison.OrdinalIgnoreCase)
                || info.Equals("c#", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(index < lines.Length, $"{relative}:{first} has an unclosed C# block.");
                yield return new Snippet(relative, ++ordinal, first + 1, string.Join('\n', lines[first..index]));
            }
        }
    }

    private static bool Closes(string line, string marker)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= marker.Length && trimmed.All(character => character == marker[0]);
    }

    private static string Wrap(Snippet current, Snippet[] snippets)
    {
        var contextFile = Path.Combine(Inputs, "Contexts", $"{Path.GetFileNameWithoutExtension(current.Path)}-{current.Ordinal}.txt");
        if (File.Exists(contextFile))
        {
            var template = File.ReadAllText(contextFile).ReplaceLineEndings("\n");
            Assert.Single(BlockMarker.Matches(template), match => match.Groups["index"].Value == "current");
            return BlockMarker.Replace(template, match =>
            {
                var index = match.Groups["index"].Value;
                var snippet = index == "current" ? current : snippets[int.Parse(index, System.Globalization.CultureInfo.InvariantCulture) - 1];
                return snippet.Map(snippet.Source, snippet.Line);
            });
        }

        var syntax = CSharpSyntaxTree.ParseText(current.Source, Language).GetCompilationUnitRoot();
        var statements = syntax.Members.OfType<GlobalStatementSyntax>().ToArray();
        var types = syntax.Members.Where(member => member is BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax or DelegateDeclarationSyntax);
        var members = syntax.Members.Except(types).Except(statements);
        var usings = string.Concat(syntax.Usings);
        var declarations = string.Concat(types.Select(Map));
        var body = string.Concat(members.Select(Map));
        if (statements.Length > 0)
        {
            var executable = string.Concat(statements.Select(Map));
            return $"{usings}\n{declarations}\ninternal class Exercise : ExampleContext {{ {body} private async Task RunAsync() {{ {executable} }} }}";
        }
        return body.Length > 0 ? $"{usings}\n{declarations}\ninternal partial class Fragment : SPOBaseObject {{ {body} }}" : usings + declarations;

        string Map(MemberDeclarationSyntax member) => current.Map(member.ToFullString(), current.Line + syntax.SyntaxTree.GetLineSpan(member.FullSpan).StartLinePosition.Line);
    }

    private sealed record Snippet(string Path, int Ordinal, int Line, string Source)
    {
        public string Map(string code, int line) => $"\n#line {line} \"{Path}\"\n{code}\n#line default\n";
    }
}
