using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0047 (card P1.F5.10, D-80): <c>new</c> on an entity class outside generated code.</summary>
public sealed class NewEntityAnalyzerTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";

    // An entity, a shared base with an entity under it, a plain class, and a class that only looks like the base by name.
    private const string Model = """
        [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3301")] public class Invoice : SPOLiteObject<int> { public string Number { get; set; } = ""; }
        public abstract class Document : SPOLiteObject<int> { }
        [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3302")] public class Offer : Document { }
        public class Plain { public string Number { get; set; } = ""; }
        namespace Other { public abstract class SPOLiteObject { } public class LookAlike : SPOLiteObject { } }

        """;

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code) => AnalyzeFilesAsync(("Program.cs", Usings + Model + code));

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeFilesAsync(params (string Path, string Code)[] files)
    {
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Code, new CSharpParseOptions(LanguageVersion.Latest), f.Path)).ToArray();
        var compilation = GeneratorHarness.CreateCompilation(trees)
            .AddReferences(MetadataReference.CreateFromFile(typeof(SPOLiteObject<>).Assembly.Location));
        // The sources must compile: a test that does not would prove nothing about the analyzer.
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new NewEntityAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id == "SPO0047").OrderBy(d => d.Location.SourceSpan.Start)];
    }

    private static string Method(string body) => $"public static class Program {{ public static object? Run() {{ {body} }} }}";

    private static string TextOf(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);

    [Fact]
    public async Task NewOnAnEntityClassIsAWarningThatNamesCreateObject()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Method("return new Invoice();")));

        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("new Invoice", TextOf(diagnostic));
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Invoice'", message, StringComparison.Ordinal);
        Assert.Contains("CreateObject<Invoice>()", message, StringComparison.Ordinal);
        Assert.Contains("never tracked", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetTypedNewIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Method("Invoice invoice = new(); return invoice;")));

        Assert.Equal("new", TextOf(diagnostic));
        Assert.Contains("'Invoice'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewWithAnInitializerIsReportedOnNewAndTheTypeOnly()
    {
        var explicitNew = Assert.Single(await AnalyzeAsync(Method("return new Invoice { Number = \"A-1\" };")));
        Assert.Equal("new Invoice", TextOf(explicitNew));

        var targetTyped = Assert.Single(await AnalyzeAsync(Method("Invoice invoice = new() { Number = \"A-1\" }; return invoice;")));
        Assert.Equal("new", TextOf(targetTyped));
    }

    [Fact]
    public async Task AClassThatDerivesThroughASharedBaseClassIsReported()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Method("return new Offer();")));

        Assert.Contains("'Offer'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryCreationIsReportedWhereverItStands()
    {
        var diagnostics = await AnalyzeAsync("""
            public static class Program
            {
                private static readonly Invoice Field = new();
                public static Invoice Property => new Invoice();
                public static System.Func<Invoice> Factory = () => new Invoice();
                public static Invoice[] Many() => [new Invoice(), new() { Number = "2" }];
            }
            """);

        Assert.Equal(5, diagnostics.Length);
    }

    [Fact]
    public async Task NewOnATypeParameterConstrainedToAnEntityClassIsReported()
    {
        var diagnostics = await AnalyzeAsync("""
            public static class Program
            {
                public static T Make<T>() where T : Invoice, new() => new T();
                public static T Any<T>() where T : new() => new T();
                public static T Lite<T>() where T : SPOLiteObject, new() => new T();
            }
            """);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, d => Assert.Equal("new T", TextOf(d)));
    }

    [Fact]
    public async Task AClassThatIsNotAnEntityIsNotReported() =>
        Assert.Empty(await AnalyzeAsync(Method("var list = new System.Collections.Generic.List<Invoice>(); return new object[] { new Plain(), new Plain { Number = \"1\" }, new Other.LookAlike(), list };")));

    [Fact]
    public async Task ArraysAndOtherUsesOfTheTypeAreNotReported() =>
        Assert.Empty(await AnalyzeAsync(Method("var many = new Invoice[3]; Invoice? none = null; return many.Length == 3 ? typeof(Invoice) : none;")));

    [Theory]
    [InlineData("Invoice.g.cs")]
    [InlineData("Invoice.generated.cs")]
    [InlineData("Invoice.designer.cs")]
    public async Task AGeneratedFileIsNotAnalyzed(string path)
    {
        var diagnostics = await AnalyzeFilesAsync(
            ("Model.cs", Usings + Model),
            (path, "public static class Generated { public static object Make() => new Invoice(); }"));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AFileWithTheAutoGeneratedHeaderIsNotAnalyzed()
    {
        var diagnostics = await AnalyzeFilesAsync(
            ("Model.cs", Usings + Model),
            ("Factory.cs", "// <auto-generated/>\npublic static class Generated { public static object Make() => new Invoice(); }"));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AMemberMarkedGeneratedCodeIsNotAnalyzedAndItsNeighbourIs()
    {
        var diagnostics = await AnalyzeAsync("""
            public static class Program
            {
                [System.CodeDom.Compiler.GeneratedCode("tool", "1.0")]
                public static object Generated() => new Invoice();

                public static object Written() => new Offer();
            }

            [System.CodeDom.Compiler.GeneratedCode("tool", "1.0")]
            public static class GeneratedType
            {
                public static object Make() => new Invoice();
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("'Offer'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReflectionIsNotCaught() =>
        // Documented limit: only a creation expression is seen.
        Assert.Empty(await AnalyzeAsync(Method("return System.Activator.CreateInstance(typeof(Invoice));")));

    [Fact]
    public async Task APragmaWithAReasonSuppressesItForItsLinesOnly()
    {
        var diagnostics = await AnalyzeAsync("""
            public static class Program
            {
            #pragma warning disable SPO0047 // on purpose
                public static object A() => new Invoice();
            #pragma warning restore SPO0047
                public static object B() => new Offer();
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("'Offer'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "never tracked")]
    [InlineData("de", "nie verfolgt")]
    [InlineData("es", "nunca se rastrea")]
    [InlineData("hr", "nikad se ne prati")]
    public async Task TheMessageIsLocalized(string culture, string expected)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(Method("return new Invoice();")));

        var message = diagnostic.GetMessage(CultureInfo.GetCultureInfo(culture));
        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Contains("CreateObject<Invoice>()", message, StringComparison.Ordinal);
    }
}
