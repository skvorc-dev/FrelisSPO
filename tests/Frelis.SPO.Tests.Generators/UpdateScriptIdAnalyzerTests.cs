using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0124: the id of an update script must be a constant (card P1.F9.7, D-187).</summary>
public sealed class UpdateScriptIdAnalyzerTests
{
    private const string Usings = "using System;\nusing Frelis.SPO.Abstractions.Updates;\n";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string idMember)
    {
        var code = Usings + "public sealed class FixScript : ISpoUpdateScript { private const string Name = \"fix-1\"; private static int counter;\n" + idMember +
            "\npublic string Description => \"d\"; public int Order => 1; public SpoUpdatePhase Phase => SpoUpdatePhase.AfterSchema;\npublic void Run(SpoUpdateContext context) { } }";
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(ISpoUpdateScript).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new UpdateScriptIdAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return [.. diagnostics.Where(d => d.Id == "SPO0124")];
    }

    [Theory]
    [InlineData("public string Id => Guid.NewGuid().ToString();")]
    [InlineData("public string Id => \"fix-\" + DateTime.UtcNow.Ticks;")]
    [InlineData("public string Id => \"fix-\" + (++counter);")]
    [InlineData("public string Id { get { return Guid.NewGuid().ToString(); } }")]
    [InlineData("public string Id { get { var id = \"fix\"; return id; } }")]
    [InlineData("public string Id { get; } = Guid.NewGuid().ToString();")]
    [InlineData("public string Id { get => Environment.MachineName; }")]
    public async Task ANonConstantIdIsReported(string member)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(member));
        Assert.Contains("'FixScript'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("public string Id => \"fix-1\";")]
    [InlineData("public string Id => Name;")]
    [InlineData("public string Id => \"fix-\" + \"1\";")]
    [InlineData("public string Id { get { return \"fix-1\"; } }")]
    [InlineData("public string Id { get; } = \"fix-1\";")]
    [InlineData("string ISpoUpdateScript.Id => \"fix-1\";")]
    public async Task AConstantIdIsAccepted(string member) => Assert.Empty(await AnalyzeAsync(member));

    [Fact]
    public async Task AnExplicitInterfaceIdThatIsNotConstantIsReported() =>
        Assert.Single(await AnalyzeAsync("string ISpoUpdateScript.Id => Guid.NewGuid().ToString();"));
}
