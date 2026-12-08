using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>Analyzer diagnostics SPO0128–SPO0130 and generator emission for audit attributes (card P1.F15.1).</summary>
public sealed class AuditAttributeAnalyzerTests
{
    private const string Usings = """
        using Frelis.SPO.Abstractions.Audit;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(Usings + "\n" + code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(SpoAuditLevel).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new AuditAttributeAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id is "SPO0128" or "SPO0129" or "SPO0130")];
    }

    [Fact]
    public async Task ExcludeAndMaskOnOnePropertyIsErrorSpo0128()
    {
        var diagnostics = await AnalyzeAsync("""
            [SpoEntity("11111111-1111-1111-1111-111111111111")]
            public partial class Sample : SPOBaseObject
            {
                [SpoField(1), SpoAuditExclude, SpoAuditMask]
                public string Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
            }
            """);
        var d = Assert.Single(diagnostics);
        Assert.Equal("SPO0128", d.Id);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
    }

    [Theory]
    [InlineData("[SpoGdpr]")]
    [InlineData("[SpoPrivacy]")]
    public async Task MaskOnProtectedPropertyIsWarningSpo0129(string protection)
    {
        var diagnostics = await AnalyzeAsync($$"""
            [SpoEntity("11111111-1111-1111-1111-111111111112"), SpoDataSubject]
            public partial class Person : SPOBaseObject
            {
                [SpoField(1), SpoAuditMask]
                {{protection}}
                public partial string TaxId { get; set; } = "";
            }
            """);
        var d = Assert.Single(diagnostics);
        Assert.Equal("SPO0129", d.Id);
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
    }

    [Fact]
    public async Task DataSubjectWithStringKeyIsWarningSpo0130()
    {
        var diagnostics = await AnalyzeAsync("""
            [SpoEntity("11111111-1111-1111-1111-111111111113"), SpoDataSubject]
            public partial class Customer : SPOObject<string>
            {
                [SpoField(1)]
                public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
            }
            """);
        var d = Assert.Single(diagnostics);
        Assert.Equal("SPO0130", d.Id);
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
    }

    [Fact]
    public async Task DataSubjectWithGuidKeyAndValidAuditAttributesProducesNoDiagnostics()
    {
        var diagnostics = await AnalyzeAsync("""
            [SpoEntity("11111111-1111-1111-1111-111111111114"), SpoDataSubject, SpoAudit(SpoAuditLevel.Values)]
            public partial class Patient : SPOBaseObject
            {
                [SpoField(1), SpoGdpr]
                public string FullName { get => field; set => SetPropertyValue(nameof(FullName), ref field, value); } = "";

                [SpoField(2), SpoAuditMask]
                public string CardNumber { get => field; set => SetPropertyValue(nameof(CardNumber), ref field, value); } = "";

                [SpoField(3), SpoAuditExclude]
                public string InternalToken { get => field; set => SetPropertyValue(nameof(InternalToken), ref field, value); } = "";
            }
            """);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hr")]
    public async Task AllThreeDiagnosticsAreLocalizedInFourLanguages(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var diagnostics = await AnalyzeAsync("""
            [SpoEntity("11111111-1111-1111-1111-111111111115"), SpoDataSubject]
            public partial class AllThree : SPOObject<string>
            {
                [SpoField(1), SpoAuditExclude, SpoAuditMask]
                public string Conflict { get => field; set => SetPropertyValue(nameof(Conflict), ref field, value); } = "";

                [SpoField(2), SpoPrivacy, SpoAuditMask]
                public string Redundant { get => field; set => SetPropertyValue(nameof(Redundant), ref field, value); } = "";
            }
            """);
        Assert.Equal(3, diagnostics.Length);
        foreach (var d in diagnostics)
        {
            var title = d.Descriptor.Title.ToString(culture);
            var msg = d.GetMessage(culture);
            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.False(string.IsNullOrWhiteSpace(msg));
        }
    }

    [Fact]
    public void GeneratorEmitsAuditLevelAndAuditTreatmentOnMetadata()
    {
        var run = GeneratorHarness.Run(Usings + """
            namespace TestNs;

            [SpoEntity("11111111-1111-1111-1111-111111111116"), SpoAudit(SpoAuditLevel.Security)]
            public partial class AuditedDoc : SPOBaseObject
            {
                [SpoField(1), SpoAuditMask]
                public string Account { get => field; set => SetPropertyValue(nameof(Account), ref field, value); } = "";

                [SpoField(2), SpoAuditExclude]
                public string Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
            }
            """);
        var generated = string.Join("\n", run.GeneratedTrees.Select(t => t.GetText().ToString()));
        Assert.Contains("AuditLevel = global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Security", generated);
        Assert.Contains("AuditTreatment = global::Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Mask", generated);
        Assert.Contains("AuditTreatment = global::Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude", generated);
    }
}
