using Xunit;

namespace Frelis.SPO.Tests.Generators.Security;

// Generated metadata carries names as string literals. A legal C# identifier that SQL does not accept (here a non-ASCII
// letter) is passed through as data and rejected later, when the model is activated (SPO1003, tested in the SQLite suite).
public sealed class IdentifierGenerationTests
{
    private const string Source =
        "using Frelis.SPO.Abstractions.Metadata;\n" +
        "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public string Größe { get; set; } = \"\"; }";

    [Fact]
    public void NonAsciiPropertyNameIsEmittedAsStringLiteralWithoutDiagnostic()
    {
        var run = GeneratorHarness.Run(Source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("\"Größe\"", generated);
    }
}
