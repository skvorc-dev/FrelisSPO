using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class EntityIdClashTests
{
    private const string SharedId = "33333333-3333-3333-3333-333333333333";

    private static string Library(string ns, string type, string id, string accessibility = "public") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace {{ns}};
        [SpoEntity("{{id}}")]
        {{accessibility}} partial class {{type}} : SPOLiteObject<System.Guid> { }
        """;

    private const string LocalEntity = $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace App;
        [SpoEntity("{{SharedId}}")]
        public partial class Order : SPOLiteObject<System.Guid> { }
        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void LocalIdUsedByReferenceIsAnErrorAtTheLocalAttribute(string lineEnding)
    {
        var library = GeneratorHarness.NamedReferenceOf("Sales.Module", Library("Sales", "Invoice", SharedId));

        var source = LocalEntity.ReplaceLineEndings(lineEnding);
        var run = GeneratorHarness.RunAs("App", [library], source);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0043");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var span = diagnostic.Location.SourceSpan;
        Assert.Equal("SpoEntity(\"" + SharedId + "\")", source.Substring(span.Start, span.Length));
        var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("App.Order", message, StringComparison.Ordinal);
        Assert.Contains("Sales.Invoice", message, StringComparison.Ordinal);
        Assert.Contains("Sales.Module", message, StringComparison.Ordinal);
    }

    [Fact]
    public void InternalEntityInAReferenceImageIsDetected()
    {
        var library = GeneratorHarness.NamedReferenceOf("Sales.Module", Library("Sales", "Invoice", SharedId, "internal"));

        var run = GeneratorHarness.RunAs("App", [library], LocalEntity);

        Assert.Contains("SPO0043", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void TwoReferencesSharingAnIdGiveOneWarningNamingBoth()
    {
        var sales = GeneratorHarness.NamedReferenceOf("Sales.Module", Library("Sales", "Invoice", SharedId));
        var stock = GeneratorHarness.NamedReferenceOf("Stock.Module", Library("Stock", "Item", SharedId));

        var run = GeneratorHarness.RunAs("App", [sales, stock], "public class Program { }");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0045", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(Location.None, diagnostic.Location);
        var message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var part in new[] { SharedId, "Sales.Invoice", "Sales.Module", "Stock.Item", "Stock.Module" })
            Assert.Contains(part, message, StringComparison.Ordinal);
    }

    [Fact]
    public void DistinctIdsGiveNoDiagnostic()
    {
        var sales = GeneratorHarness.NamedReferenceOf("Sales.Module", Library("Sales", "Invoice", "44444444-4444-4444-4444-444444444444"));
        var stock = GeneratorHarness.NamedReferenceOf("Stock.Module", Library("Stock", "Item", "55555555-5555-5555-5555-555555555555"));

        var run = GeneratorHarness.RunAs("App", [sales, stock], LocalEntity);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ApplicationReferencingTwoBuiltEntityLibrariesReportsTheClash()
    {
        // Complete images, as two built entity libraries are on disk; the application runs the generator as it does
        // when it references the Core package, which carries the generator.
        var sales = GeneratorHarness.BuiltLibraryOf("Sales.Module", Library("Sales", "Invoice", SharedId));
        var stock = GeneratorHarness.BuiltLibraryOf("Stock.Module", Library("Stock", "Item", SharedId));

        var run = GeneratorHarness.RunAs("App", [sales, stock], LocalEntity);

        Assert.Equal(["SPO0043", "SPO0045"], run.GeneratorDiagnosticIds.Order(StringComparer.Ordinal));
    }
}
