using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0092 (card P1.F12.22): an index with a string column that has no length, reported on every provider because SQL Server cannot index it.</summary>
public sealed class IndexOnUnboundedTextTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string EntityId = "3f2504e0-4f89-11d3-9a0c-0305e82c3801";

    private static GeneratorRun Run(string indexes, string members, string valueType = "") =>
        GeneratorHarness.Run(Usings + valueType + $"\n{indexes}[SpoEntity(\"{EntityId}\")] public partial class Holder : SPOLiteObject<System.Guid> {{ {members} }}\n");

    private const string ValueMember = "[SpoField(1)] public V Place { get => field; set => SetPropertyValue(nameof(Place), ref field, value); }";

    [Theory]
    [InlineData("[SpoIndex(\"Code\")]")]
    [InlineData("[SpoIndex(\"Code\", Unique = true)]")]
    [InlineData("[SpoIndex(\"Count\", \"Code\")]")]
    public void AnIndexOnAStringWithoutALengthIsReported(string index)
    {
        var run = Run(index, "[SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\"; [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0092", diagnostic.Id);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'Code'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("SQL Server", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void TheWarningHasASyntaxTreeSoThatAPragmaCanSuppressIt()
    {
        var run = Run("[SpoIndex(\"Code\")]", "[SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\";");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.NotNull(diagnostic.Location.SourceTree);
        // The index attribute is where the warning is reported, so a pragma around that line applies.
        Assert.Contains("SpoIndex", diagnostic.Location.SourceTree.GetText().ToString(diagnostic.Location.SourceSpan), StringComparison.Ordinal);
    }

    [Fact]
    public void AnIndexOnAValueTypeMemberWithoutALengthIsReported()
    {
        var run = Run("[SpoIndex(\"Place.City\")]", ValueMember,
            "[SpoValueType] public readonly record struct V([property: SpoField(1)] string City);");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0092", diagnostic.Id);
        Assert.Contains("'Place.City'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AnIndexOnAValueTypeMemberWithALengthIsNotReported()
    {
        var run = Run("[SpoIndex(\"Place.City\")]", ValueMember,
            "[SpoValueType] public readonly record struct V([property: SpoField(1), SpoMaxLength(40)] string City);");

        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Theory]
    [InlineData("[SpoIndex(\"Code\")]", "[SpoField(1), SpoMaxLength(30)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\";")]
    [InlineData("[SpoIndex(\"Code\", Unique = true)]", "[SpoField(1), SpoMaxLength(30)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\";")]
    [InlineData("[SpoIndex(\"Code\")]", "[SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }")]
    [InlineData("", "[SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\";")]
    public void ALengthAnotherTypeOrNoIndexIsNotReported(string index, string members)
    {
        Assert.Empty(Run(index, members).GeneratorDiagnostics);
    }

    [Theory]
    [InlineData("en", "cannot index it")]
    [InlineData("de", "nicht indizieren")]
    [InlineData("es", "no puede indexarla")]
    [InlineData("hr", "ne može ga indeksirati")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var run = Run("[SpoIndex(\"Code\")]", "[SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = \"\";");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }
}
