using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class HookAnalyzerTests
{
    private const string Usings = "using System.Threading.Tasks;\nusing Frelis.SPO.Abstractions.Entities;\n";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(Usings + code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(SPOLiteObject<>).Assembly.Location));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await compilation.WithAnalyzers([new AsyncOnlyHookAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id == "SPO0044")];
    }

    private static string Order(string members) => $"public class Order : SPOObject<int> {{ {members} }}";

    [Fact]
    public async Task AsyncOnlyOverrideWarns()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Order("protected override ValueTask OnSavingAsync(SpoSavingContext save) => default;")));
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'OnSavingAsync'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("'OnSaving'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("protected override ValueTask OnDeletingAsync(SpoDeletingContext delete) => default;")]
    [InlineData("protected override ValueTask OnSavedAsync() => default;")]
    [InlineData("protected override ValueTask OnDeletedAsync() => default;")]
    [InlineData("protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => default;")]
    public async Task EveryAsyncOnlyHookWarns(string member) =>
        Assert.Single(await AnalyzeAsync(Order(member)));

    [Theory]
    [InlineData("protected override void OnSaving(SpoSavingContext save) { }")]
    [InlineData("protected override void OnSaving(SpoSavingContext save) { } protected override ValueTask OnSavingAsync(SpoSavingContext save) => default;")]
    [InlineData("protected override void OnLoaded() { } protected override void AfterConstruction() { }")]
    [InlineData("")]
    public async Task SyncBothOrNoOverrideDoesNotWarn(string members) =>
        Assert.Empty(await AnalyzeAsync(Order(members)));

    [Fact]
    public async Task SyncFormInAParentSatisfiesTheAsyncOverride() =>
        Assert.Empty(await AnalyzeAsync("""
            public abstract class Audited : SPOLiteObject<int> { protected override void OnSaved() { } }
            public class Invoice : Audited { protected override ValueTask OnSavedAsync() => default; }
            """));

    [Fact]
    public async Task AsyncOnlyOverrideInAParentWarnsOnceOnTheParent()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""
            public abstract class Audited : SPOLiteObject<int> { protected override ValueTask OnSavedAsync() => default; }
            public class Invoice : Audited { }
            """));
        Assert.Contains("'Audited'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---- SPO0054 (D-86, card P1.F7.4): Lock on a hook for which no lock is ever taken

    private const string LockUsings = "using System.Threading.Tasks;\nusing Frelis.SPO.Abstractions.Entities;\nusing Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.ObjectSpace;\n";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeLocksAsync(string members)
    {
        var tree = CSharpSyntaxTree.ParseText(LockUsings + Order(members), new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(SPOLiteObject<>).Assembly.Location));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await compilation.WithAnalyzers([new HookLockAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id == "SPO0054")];
    }

    [Theory]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)] protected override void OnSaving(SpoSavingContext save) { }", "OnSaving")]
    [InlineData("[SpoHook(SpoHookSide.Both, Lock = SpoLockMode.Shared)] protected override void OnSaved() { }", "OnSaved")]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)] protected override ValueTask OnSavingAsync(SpoSavingContext save) => default; protected override void OnSaving(SpoSavingContext save) { }", "OnSavingAsync")]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)] protected override void OnDeleting(SpoDeletingContext delete) { }", "OnDeleting")]
    [InlineData("[SpoHook(SpoHookSide.Client, Lock = SpoLockMode.Exclusive)] protected override void OnSavingServer(SpoSavingContext save) { }", "OnSavingServer")]
    public async Task LockOnAHookThatIsNotAServerSavingHookIsAnError(string members, string hook)
    {
        var diagnostic = Assert.Single(await AnalyzeLocksAsync(members));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains($"'Order.{hook}'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)] protected override void OnSavingServer(SpoSavingContext save) { }")]
    [InlineData("[SpoHook(SpoHookSide.Both, Lock = SpoLockMode.Shared)] protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => default; protected override void OnSavingServer(SpoSavingContext save) { }")]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.None)] protected override void OnSaving(SpoSavingContext save) { }")]
    [InlineData("[SpoHook(SpoHookSide.Client)] protected override void OnSaved() { }")]
    public async Task LockOnTheServerSavingHookAndNoLockElsewhereAreFine(string members)
    {
        Assert.Empty(await AnalyzeLocksAsync(members));
    }

    [Theory]
    [InlineData("en", "but a lock is only taken for OnSavingServer or OnSavingServerAsync")]
    [InlineData("de", "aber eine Sperre wird nur für OnSavingServer oder OnSavingServerAsync")]
    [InlineData("es", "pero un bloqueo solo se toma para OnSavingServer u OnSavingServerAsync")]
    [InlineData("hr", "ali zaključavanje se uzima samo za OnSavingServer ili OnSavingServerAsync")]
    public async Task TheLockErrorIsTranslated(string culture, string expected)
    {
        var diagnostic = Assert.Single(await AnalyzeLocksAsync("[SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)] protected override void OnSaved() { }"));
        Assert.Contains(expected, diagnostic.GetMessage(new System.Globalization.CultureInfo(culture)), StringComparison.Ordinal);
    }
}
