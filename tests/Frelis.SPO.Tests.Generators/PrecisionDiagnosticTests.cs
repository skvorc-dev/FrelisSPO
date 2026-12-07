using Xunit;
namespace Frelis.SPO.Tests.Generators;

public sealed class PrecisionDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static GeneratorRun Run(string property) =>
        GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ {property} }}");

    [Theory]
    [InlineData("decimal", "18, 2")]
    [InlineData("decimal?", "10, 4")]
    [InlineData("decimal", "1, 0")]
    [InlineData("decimal", "29, 28")]
    public void ADeclaredSizeOnADecimalIsAcceptedAndEmittedIntoTheMetadata(string type, string size)
    {
        var run = Run($"[SpoField(1)][SpoPrecision({size})] public {type} Amount {{ get; set; }}");
        Assert.Empty(run.GeneratorDiagnostics);
        var parts = size.Split(", ");
        Assert.Contains($"{{ Precision = {parts[0]}, Scale = {parts[1]} }}", run.GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void ADecimalWithoutADeclaredSizeEmitsNone()
    {
        var run = Run("[SpoField(1)] public decimal Amount { get; set; }");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("Precision =", run.GeneratedTrees.Single().ToString());
    }

    [Theory]
    [InlineData("int")]
    [InlineData("double")]
    [InlineData("string")]
    public void ASizeOnAPropertyThatIsNotADecimalIsReported(string type)
    {
        var run = Run($"[SpoField(1)][SpoPrecision(10, 2)] public {type} Amount {{ get; set; }}");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0034", diagnostic.Id);
        Assert.Contains("'Amount'", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("2, 3")]
    [InlineData("0, 0")]
    [InlineData("30, 2")]
    [InlineData("10, -1")]
    [InlineData("29, 29")]
    public void AScaleAbovePrecisionOrAnOutOfRangeSizeIsReported(string size)
    {
        var run = Run($"[SpoField(1)][SpoPrecision({size})] public decimal Amount {{ get; set; }}");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0035", diagnostic.Id);
        Assert.Contains("'Amount'", diagnostic.GetMessage());
    }
}
