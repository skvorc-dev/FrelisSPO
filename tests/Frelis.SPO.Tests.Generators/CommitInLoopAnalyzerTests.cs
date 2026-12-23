using System.Globalization;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0090: CommitChanges on every pass of a loop (card P1.F18.8, D-105 (5)).</summary>
public sealed class CommitInLoopAnalyzerTests
{
    private const string Usings = "using System;\nusing System.Collections.Generic;\nusing System.Threading.Tasks;\nusing Frelis.SPO.Abstractions.ObjectSpace;\n";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string body, string members = "")
    {
        var code = Usings + "public class C { private ISpoObjectSpace field = null!; public ISpoObjectSpace Prop => field;\n" + members +
            "public async Task M(ISpoObjectSpace space, IEnumerable<int> items, IAsyncEnumerable<int> stream, Func<ISpoObjectSpace> make, int n) {\n" + body + "\nawait Task.CompletedTask; } }";
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(ISpoObjectSpace).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new CommitInLoopAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return [.. diagnostics.Where(d => d.Id == "SPO0090")];
    }

    [Theory]
    [InlineData("for (var i = 0; i < n; i++) { space.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { space.CommitChanges(); }")]
    [InlineData("while (n-- > 0) { space.CommitChanges(); }")]
    [InlineData("do { space.CommitChanges(); } while (n-- > 0);")]
    [InlineData("await foreach (var i in stream) { await space.CommitChangesAsync(); }")]
    [InlineData("foreach (var i in items) { await space.CommitChangesAsync(default); }")]
    [InlineData("foreach (var i in items) space.CommitChanges();")]
    [InlineData("foreach (var i in items) { foreach (var j in items) { space.CommitChanges(); } }")]
    [InlineData("foreach (var i in items) { try { space.CommitChanges(); } catch (InvalidOperationException) { } }")]
    [InlineData("foreach (var i in items) { var result = space.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { field.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { Prop.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { this.field.CommitChanges(); }")]
    [InlineData("var outer = make(); foreach (var i in items) { outer.CommitChanges(); }")]
    [InlineData("for (var i = 0; i < n; i++) { using var other = make(); } foreach (var i in items) { space.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { using (var other = make()) { } space.CommitChanges(); }")]
    public async Task ACommitInTheBodyOfALoopIsReported(string body)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(body));
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData("foreach (var i in items) { } space.CommitChanges();")]
    [InlineData("foreach (var i in items) { n += i; } await space.CommitChangesAsync();")]
    [InlineData("space.CommitChanges();")]
    [InlineData("space.CommitChanges(); foreach (var i in items) { n += i; }")]
    [InlineData("for (var i = 0; i < n; i++) { } space.CommitChanges();")]
    // A loop that makes its ObjectSpace on every pass commits each one once.
    [InlineData("foreach (var i in items) { using var own = make(); own.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { var own = make(); own.CommitChanges(); }")]
    [InlineData("foreach (var own in new[] { make() }) { own.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { using (var own = make()) { own.CommitChanges(); } }")]
    // A commit under an if is batching: every N objects.
    [InlineData("foreach (var i in items) { if (i % 100 == 0) { space.CommitChanges(); } }")]
    [InlineData("foreach (var i in items) { if (i > 1) space.CommitChanges(); }")]
    [InlineData("foreach (var i in items) { if (i > 1) { n++; } else { space.CommitChanges(); } }")]
    [InlineData("foreach (var i in items) { _ = i > 1 ? space.CommitChanges() : null; }")]
    [InlineData("foreach (var i in items) { switch (i) { case 1: space.CommitChanges(); break; } }")]
    // A retry loop commits once and leaves.
    [InlineData("for (var attempt = 0; attempt < 3; attempt++) { try { space.CommitChanges(); break; } catch (InvalidOperationException) { } }")]
    [InlineData("while (true) { space.CommitChanges(); break; }")]
    [InlineData("while (true) { await space.CommitChangesAsync(); return; }")]
    [InlineData("foreach (var i in items) { if (i > 1) { space.CommitChanges(); throw new InvalidOperationException(); } }")]
    public async Task ACommitAfterTheLoopOrBatchedOrInAnObjectSpaceOfThePassOrBeforeALeaveIsNotReported(string body) =>
        Assert.Empty(await AnalyzeAsync(body));

    [Theory]
    // The search stops at a local function or a lambda: a commit in a local function that a loop calls is a documented limit.
    [InlineData("void Save() { space.CommitChanges(); } foreach (var i in items) { Save(); }")]
    [InlineData("void Save() { space.CommitChanges(); } Save(); foreach (var i in items) { n += i; }")]
    [InlineData("Action save = () => space.CommitChanges(); foreach (var i in items) { save(); }")]
    [InlineData("foreach (var i in items) { Action save = () => space.CommitChanges(); n++; }")]
    [InlineData("foreach (var i in items) { void Save() { space.CommitChanges(); } n++; }")]
    // A call result cannot be followed.
    [InlineData("foreach (var i in items) { make().CommitChanges(); }")]
    public async Task ACommitInALocalFunctionOrALambdaOrOnACallResultIsNotSeen(string body) =>
        Assert.Empty(await AnalyzeAsync(body));

    [Fact]
    public async Task ALoopInsideALocalFunctionIsStillSeen() =>
        Assert.Single(await AnalyzeAsync("void Save() { foreach (var i in items) { space.CommitChanges(); } } Save();"));

    [Fact]
    public async Task ALoopInsideALambdaIsStillSeen() =>
        Assert.Single(await AnalyzeAsync("Action save = () => { foreach (var i in items) { space.CommitChanges(); } }; save();"));

    [Fact]
    public async Task AnotherCommitChangesMethodIsNotChecked() =>
        Assert.Empty(await AnalyzeAsync("var other = new Other(); foreach (var i in items) { other.CommitChanges(); }", "private sealed class Other { public void CommitChanges() { } }"));

    [Fact]
    public async Task EachCommitInTheLoopIsReportedAndTheMessageNamesTheCall()
    {
        var found = await AnalyzeAsync("foreach (var i in items) { space.CommitChanges(); await space.CommitChangesAsync(); }");
        Assert.Equal(2, found.Length);
        var message = found[0].GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("CommitChanges", message, StringComparison.Ordinal);
        Assert.Contains("once after", message, StringComparison.Ordinal);
        Assert.Contains("ExecuteInTransaction", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheWarningIsSuppressibleInTheUsualWay()
    {
        var code = Usings + "public class C { public void M(ISpoObjectSpace space, int[] items) {\n#pragma warning disable SPO0090\nforeach (var i in items) { space.CommitChanges(); }\n#pragma warning restore SPO0090\n} }";
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree).AddReferences(MetadataReference.CreateFromFile(typeof(ISpoObjectSpace).Assembly.Location));
        Assert.Empty((await compilation.WithAnalyzers([new CommitInLoopAnalyzer()]).GetAnalyzerDiagnosticsAsync()).Where(d => d.Id == "SPO0090"));
    }
}
