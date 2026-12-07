using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class EnumFormatDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Schema;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static GeneratorRun Run(string property) =>
        GeneratorHarness.Run(Usings + "public enum Shape { Triangle, Square }\n"
            + $"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ {property} }}");

    [Theory]
    [InlineData("SpoEnumFormat.TextPascalCase", "TextPascalCase")]
    [InlineData("SpoEnumFormat.TextCamelCase", "TextCamelCase")]
    [InlineData("SpoEnumFormat.Integer", "Integer")]
    public void AFormatOnAnEnumPropertyIsAcceptedAndEmittedIntoTheMetadata(string format, string name)
    {
        var run = Run($"[SpoField(1)][SpoEnumFormat({format})] public Shape Form {{ get; set; }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains($"{{ EnumFormat = global::Frelis.SPO.Abstractions.Schema.SpoEnumFormat.{name} }}", run.GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void AnEnumPropertyWithoutAFormatEmitsNone()
    {
        var run = Run("[SpoField(1)] public Shape Form { get; set; }");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("EnumFormat =", run.GeneratedTrees.Single().ToString());
    }

    [Theory]
    [InlineData("int")]
    [InlineData("string")]
    [InlineData("decimal")]
    public void AFormatOnAPropertyThatIsNotAnEnumIsReported(string type)
    {
        var run = Run($"[SpoField(1)][SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public {type} Amount {{ get; set; }}");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0039", diagnostic.Id);
        Assert.Contains("'Amount'", diagnostic.GetMessage());
    }

    [Fact]
    public void AFormatThatIsNotDefinedIsReported()
    {
        var run = Run("[SpoField(1)][SpoEnumFormat((SpoEnumFormat)7)] public Shape Form { get; set; }");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0039", diagnostic.Id);
        Assert.Contains("'Form'", diagnostic.GetMessage());
    }
}
