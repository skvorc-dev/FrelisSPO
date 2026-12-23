using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class MigrationGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Migrations;\n";

    private static string Migration(string attribute, string name = "First", string modifiers = "public sealed", string body = "protected override void Up(SpoMigrationBuilder m) { }") =>
        $"{attribute} {modifiers} class {name} : SpoMigration {{ {body} }}\n";

    private static GeneratorRun Run(params string[] declarations) => GeneratorHarness.Run(Usings + string.Concat(declarations));

    // SPO0036 and SPO0037 carry a reason the generator words while it runs, in the compiler's UI language.
    private static GeneratorRun RunInEnglish(params string[] declarations)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return Run(declarations);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void AMigrationIsListedWithItsAttributeFacts()
    {
        var run = Run(Migration("[SpoMigration(\"app\", 2026110501, \"AddDueDate\", After = \"crm:2026110401\", AllowDataLoss = true)]", "AddDueDate"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var text = run.GeneratedTrees.Single().ToString();
        Assert.Contains("GeneratorTestAssemblyMigrations", text);
        Assert.Contains("(\"app\", 2026110501L, \"AddDueDate\", new global::AddDueDate(), \"crm:2026110401\", true)", text);
    }

    [Fact]
    public void MigrationsAreOrderedByStreamThenVersionWhateverTheSourceOrder()
    {
        var run = Run(
            Migration("[SpoMigration(\"b\", 1, \"B1\")]", "B1"),
            Migration("[SpoMigration(\"a\", 2, \"A2\")]", "A2"),
            Migration("[SpoMigration(\"a\", 1, \"A1\")]", "A1"));
        Assert.Empty(run.GeneratorDiagnostics);
        var text = run.GeneratedTrees.Single().ToString();
        Assert.True(text.IndexOf("\"A1\"", StringComparison.Ordinal) < text.IndexOf("\"A2\"", StringComparison.Ordinal));
        Assert.True(text.IndexOf("\"A2\"", StringComparison.Ordinal) < text.IndexOf("\"B1\"", StringComparison.Ordinal));
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void NamesWithQuotesAreEscapedInTheGeneratedCode()
    {
        var run = Run(Migration("[SpoMigration(\"a\\\"b\", 1, \"x\\\\y\")]"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void NothingIsEmittedWithoutMigrations()
    {
        var run = Run("public class Unrelated { }");
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("public class First { }", "does not derive from SpoMigration")]
    [InlineData("public abstract class First : SpoMigration { }", "abstract, static or generic")]
    [InlineData("public sealed class First<T> : SpoMigration { protected override void Up(SpoMigrationBuilder m) { } }", "abstract, static or generic")]
    [InlineData("public sealed class First : SpoMigration { public First(int x) { } protected override void Up(SpoMigrationBuilder m) { } }", "parameterless constructor")]
    [InlineData("public sealed class First : SpoMigration { private First() { } protected override void Up(SpoMigrationBuilder m) { } }", "parameterless constructor")]
    public void AnInvalidMigrationClassIsReportedAndNothingIsEmitted(string declaration, string expected)
    {
        var run = RunInEnglish("[SpoMigration(\"app\", 1, \"First\")] " + declaration + "\n");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0036", diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("First", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void ANestedPrivateMigrationIsReportedBecauseGeneratedCodeCannotCreateIt()
    {
        var run = Run("public static class Holder { [SpoMigration(\"app\", 1, \"Inner\")] private sealed class Inner : SpoMigration { protected override void Up(SpoMigrationBuilder m) { } } }\n");
        Assert.Equal("SPO0036", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("\"\", 1, \"n\"", "stream must not be empty")]
    [InlineData("\"app\", 0, \"n\"", "version must be positive")]
    [InlineData("\"app\", -5, \"n\"", "version must be positive")]
    [InlineData("\"app\", 1, \" \"", "name must not be empty")]
    [InlineData("\"app\", 1, \"n\", After = \"crm\"", "stream:version")]
    [InlineData("\"app\", 1, \"n\", After = \":5\"", "stream:version")]
    [InlineData("\"app\", 1, \"n\", After = \"crm:0\"", "stream:version")]
    [InlineData("\"app\", 1, \"n\", After = \"crm:x\"", "stream:version")]
    public void InvalidAttributeArgumentsAreReported(string arguments, string expected)
    {
        var run = RunInEnglish(Migration($"[SpoMigration({arguments})]"));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0037", diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void ADependencyOnAStreamWithAColonInItsNameIsAccepted()
    {
        var run = Run(Migration("[SpoMigration(\"app\", 1, \"n\", After = \"Acme.Crm:Core:7\")]"));
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void TwoMigrationsWithTheSameStreamAndVersionAreBothReported()
    {
        var run = Run(
            Migration("[SpoMigration(\"app\", 1, \"One\")]", "One"),
            Migration("[SpoMigration(\"app\", 1, \"Two\")]", "Two"),
            Migration("[SpoMigration(\"app\", 2, \"Three\")]", "Three"));
        Assert.Equal(["SPO0038", "SPO0038"], run.GeneratorDiagnosticIds);
        var text = run.GeneratedTrees.Single().ToString();
        Assert.DoesNotContain("\"One\"", text);
        Assert.DoesNotContain("\"Two\"", text);
        Assert.Contains("\"Three\"", text);
    }

    [Fact]
    public void TheSameVersionInAnotherStreamIsNotADuplicate()
    {
        var run = Run(
            Migration("[SpoMigration(\"app\", 1, \"One\")]", "One"),
            Migration("[SpoMigration(\"crm\", 1, \"Two\")]", "Two"));
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void TheListIsStableWhenUnrelatedCodeChanges()
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var source = CSharpSyntaxTree.ParseText(Usings + Migration("[SpoMigration(\"app\", 1, \"One\")]", "One"), options);
        var compilation = GeneratorHarness.CreateCompilation(source);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpoMetadataGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }", options)));

        var step = driver.GetRunResult().Results[0].TrackedSteps["SpoMigrations"];
        var reason = Assert.Single(Assert.Single(step).Outputs).Reason;
        Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, reason.ToString());
    }
}

public sealed class MigrationLocalizationTests
{
    [Theory]
    [InlineData("de", "leitet nicht von SpoMigration ab")]
    [InlineData("hr", "ne nasljeđuje SpoMigration")]
    [InlineData("es", "no deriva de SpoMigration")]
    [InlineData("ja-JP", "does not derive from SpoMigration")]
    public void TheClassReasonIsTranslated(string culture, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
            var run = GeneratorHarness.Run("using Frelis.SPO.Abstractions.Migrations;\n[SpoMigration(\"app\", 1, \"n\")] public class Plain { }");
            Assert.Contains(expected, Assert.Single(run.GeneratorDiagnostics).GetMessage());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
