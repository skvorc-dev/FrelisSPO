using System.Globalization;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The errors of the descriptions of personal data (card P1.F17.1, SPO0170 to SPO0179), in four languages, and what a valid description records.</summary>
public sealed class RetentionDiagnosticTests
{
    private const string Usings = """
        using System;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;

        """;

    private static string Id(int n) => $"3f2504e0-4f89-11d3-9a0c-0305e82c3b{n:d2}";

    private const string ToCustomer = "[SpoField(1), SpoAssociation(\"Of\")] public partial Customer? Customer { get; set; }\n[SpoField(9)] public partial DateOnly Billed { get; set; }\n";

    private static string Source(string members, string others = "") => Usings + $$"""
        [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
        [SpoEntity("{{Id(2)}}")]
        public partial class Invoice : SPOBaseObject
        {
            {{ToCustomer}}
            {{members}}
        }
        {{others}}
        """;

    private static IReadOnlyList<Diagnostic> Run(string source) => GeneratorHarness.Run(source).GeneratorDiagnostics;

    private static Diagnostic Single(string source, string id) => Assert.Single(Run(source), d => d.Id == id);

    private static string Case(string id) => id switch
    {
        "SPO0170" => Source("[SpoField(2), SpoGdpr(Purpose = \"Bad purpose\")] public partial string? Note { get; set; }"),
        "SPO0171" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P0D\")] public partial string? Note { get; set; }"),
        "SPO0172" => Source("[SpoField(2), SpoGdpr(Retention = \"P1Y\")] public partial string? Note { get; set; }"),
        "SPO0173" => Usings + $$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Invoice : SPOLiteObject<Guid> { [SpoField(2), SpoGdpr(Purpose = "Billing")] public partial string? Note { get; set; } }
            """,
        "SPO0174" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = \"Nowhere\")] public partial string? Note { get; set; }"),
        "SPO0175" => Source("[SpoField(2), SpoPrivacy(Purpose = \"Payroll\", RetentionFrom = nameof(Billed))] public partial string? Note { get; set; }"),
        "SPO0176" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\")] public partial string? Note { get; set; }\n"
            + "[SpoField(3), SpoGdpr(Purpose = \"Billing\", Retention = \"P2Y\")] public partial string? Other { get; set; }"),
        "SPO0177" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\")] public partial string? Note { get; set; }\n"
            + "[SpoField(3), SpoGdpr(Purpose = \"billing\")] public partial string? Other { get; set; }"),
        "SPO0178" => Source("[SpoField(2), SpoGdpr(LegalBasis = (SpoLegalBasis)99)] public partial string? Note { get; set; }"),
        "SPO0179" => Source("[SpoField(2), SpoExportExclude] public partial string? Note { get; set; }"),
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    public static TheoryData<string> Ids => ["SPO0170", "SPO0171", "SPO0172", "SPO0173", "SPO0174", "SPO0175", "SPO0176", "SPO0177", "SPO0178", "SPO0179"];

    private static string[] Messages(string id)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            return [.. new[] { "en", "de", "es", "hr" }.Select(culture =>
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                var found = Single(Case(id), id);
                return found.Descriptor.Title.ToString(CultureInfo.CurrentUICulture) + "|" + found.GetMessage(CultureInfo.CurrentUICulture);
            })];
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void EveryErrorHasItsOwnTextInFourLanguages(string id)
    {
        Assert.Equal(DiagnosticSeverity.Error, Single(Case(id), id).Severity);

        var texts = Messages(id);

        Assert.Equal(4, texts.Distinct(StringComparer.Ordinal).Count());
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain("{0}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{1}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{2}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{3}", text, StringComparison.Ordinal);
            Assert.Contains("Invoice", text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void ACaseReportsOnlyItsOwnDescriptionError(string id)
    {
        var mine = Run(Case(id)).Select(d => d.Id).Where(d => string.CompareOrdinal(d, "SPO0170") >= 0 && string.CompareOrdinal(d, "SPO0180") < 0).ToList();

        Assert.Equal([id], mine);
    }

    [Theory]
    [InlineData("Billing")]
    [InlineData("Billing.Invoices.2026")]
    public void ARetentionSourceOfTheSameClassIsResolvedToItsFieldNumber(string purpose)
    {
        var run = GeneratorHarness.Run(Source(
            $"[SpoField(2), SpoGdpr(Purpose = \"{purpose}\", Retention = \"P10Y\", RetentionFrom = nameof(Billed), LegalBasis = SpoLegalBasis.LegalObligation, ExportExclude = true)] public partial string? Note {{ get; set; }}"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single(t => t.ToString().Contains("Invoice", StringComparison.Ordinal)).ToString();
        Assert.Contains($"purpose: \"{purpose}\"", code, StringComparison.Ordinal);
        Assert.Contains("retention: \"P10Y\"", code, StringComparison.Ordinal);
        Assert.Contains("retentionFrom: \"Billed\"", code, StringComparison.Ordinal);
        Assert.Contains("retentionFromField: 9", code, StringComparison.Ordinal);
        Assert.Contains("legalBasis: (global::Frelis.SPO.Abstractions.Metadata.SpoLegalBasis)3", code, StringComparison.Ordinal);
        Assert.Contains("exportExclude: true", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ALiteClassMayNameItsSourceAndTheCreationTimeOfAFullClassIsTheDefault()
    {
        var lite = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Tag : SPOLiteObject<Guid>
            {
                [SpoField(1)] public partial DateTime Seen { get; set; }
                [SpoField(2), SpoGdpr(Purpose = "Audit", Retention = "P1W", RetentionFrom = nameof(Seen))] public partial string? Note { get; set; }
            }
            """);
        var full = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\")] public partial string? Note { get; set; }"));

        Assert.Empty(lite.GeneratorDiagnostics);
        Assert.Empty(full.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1,", lite.GeneratedTrees.Single().ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("retentionFromField", full.GeneratedTrees.Single(t => t.ToString().Contains("Invoice", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACreationTimeCanBeNamedAsTheSourceOfAFullClass()
    {
        var run = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = nameof(CreatedAt))] public partial string? Note { get; set; }"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1000002", run.GeneratedTrees.Single(t => t.ToString().Contains("Invoice", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    // A reference, a protected date, a time of day, a number, a computed property, a dotted name and a name no property has.
    [InlineData("[SpoField(3), SpoAssociation(\"Of2\")] public partial Customer? Other { get; set; }", "Other")]
    [InlineData("[SpoField(3), SpoGdpr] public partial DateOnly Secret { get; set; }", "Secret")]
    [InlineData("[SpoField(3), SpoPrivacy] public partial DateOnly Secret { get; set; }", "Secret")]
    [InlineData("[SpoField(3)] public partial TimeOnly Opens { get; set; }", "Opens")]
    [InlineData("[SpoField(3)] public partial int Count { get; set; }", "Count")]
    [InlineData("public DateOnly Computed => Billed;", "Computed")]
    [InlineData("", "Billed.Year")]
    [InlineData("", "billed")]
    public void ARetentionSourceThatIsNoStoredDateFieldIsRefused(string members, string source)
    {
        var diagnostic = Single(Source(members + $"\n[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = \"{source}\")] public partial string? Note {{ get; set; }}"), "SPO0174");

        Assert.Contains(source, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldOfABaseClassTakesItsSourceFromTheBaseClassOnly()
    {
        var good = GeneratorHarness.Run(Usings + $$"""
            [SpoBaseClass]
            public abstract partial class Dated : SPOBaseObject
            {
                [SpoField(1)] public partial DateOnly Opened { get; set; }
                [SpoField(2), SpoGdpr(Purpose = "Billing", RetentionFrom = nameof(Opened))] public partial string? Note { get; set; }
            }
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Person : Dated { [SpoField(3)] public partial DateOnly Closed { get; set; } }
            """);
        var bad = GeneratorHarness.Run(Usings + $$"""
            [SpoBaseClass]
            public abstract partial class Dated : SPOBaseObject
            {
                [SpoField(2), SpoGdpr(Purpose = "Billing", RetentionFrom = "Closed")] public partial string? Note { get; set; }
            }
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Person : Dated { [SpoField(3)] public partial DateOnly Closed { get; set; } }
            """);

        Assert.Empty(good.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1", good.GeneratedTrees.Single(t => t.ToString().Contains("Person", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
        Assert.Equal("SPO0174", Assert.Single(bad.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void ThePurposeRulesHoldAcrossClassesOfTheAssembly()
    {
        var run = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\", LegalBasis = SpoLegalBasis.Contract)] public partial string? Note { get; set; }",
            $$"""
            [SpoEntity("{{Id(3)}}")]
            public partial class Quote : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Of3")] public partial Customer? Customer { get; set; }
                [SpoField(2), SpoGdpr(Purpose = "Billing", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)] public partial string? Remark { get; set; }
            }
            """));

        var clash = Assert.Single(run.GeneratorDiagnostics);

        Assert.Equal("SPO0176", clash.Id);
        Assert.Contains("Quote.Remark", clash.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("Invoice.Note", clash.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePurposeAndRetentionGrammarsOfTheGeneratorAndOfTheModelAgree()
    {
        // Every string of up to five characters over an alphabet that holds each kind of boundary: valid and invalid forms land on both sides.
        foreach (var text in Strings("P01YMDWTy.- ١", 5).Concat(Corpus))
            Assert.Equal(SpoRetentionPeriod.TryParse(text, out _), SpoMetadataGenerator.IsRetention(text));
        foreach (var text in Strings("aZ0.-_ é", 5).Concat(Corpus).Append(new string('a', 64)).Append(new string('a', 65)).Append("a." + new string('b', 62)).Append(""))
            Assert.Equal(AcceptedByModel(text), SpoMetadataGenerator.IsPurpose(text));
        Assert.False(SpoMetadataGenerator.IsPurpose(null));
        Assert.False(SpoMetadataGenerator.IsRetention(null));
    }

    private static readonly string[] Corpus =
    [
        "P10Y", "P1Y6M", "P1Y2M3D", "P2W", "P0D", "P0W", "P1W1D", "PT1H", "P1D1M", "P9999Y", "P10000Y", "Billing", "Billing.Invoices", ".x", "x.", "a..b", "a b", "P1Y\n",
    ];

    // The model's own check, seen through the metadata constructor, which refuses an invalid purpose.
    private static bool AcceptedByModel(string text)
    {
        try
        {
            _ = new ProtectionMetadata(true, purpose: text);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static IEnumerable<string> Strings(string alphabet, int maxLength)
    {
        var current = new List<string> { string.Empty };
        for (var length = 1; length <= maxLength; length++)
        {
            current = [.. current.SelectMany(prefix => alphabet.Select(c => prefix + c))];
            foreach (var text in current)
                yield return text;
        }
    }
}
