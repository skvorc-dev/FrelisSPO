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

    private const string ToCustomer = "[SpoField(1), SpoAssociation(\"Of\")] public partial Customer? Customer { get; set; }\n[SpoField(9)] public DateOnly Billed { get => field; set => SetPropertyValue(nameof(Billed), ref field, value); }\n";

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
        "SPO0170" => Source("[SpoField(2), SpoGdpr(Purpose = \"Bad purpose\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0171" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P0D\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0172" => Source("[SpoField(2), SpoGdpr(Retention = \"P1Y\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0173" => Usings + $$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Invoice : SPOLiteObject<Guid> { [SpoField(2), SpoGdpr(Purpose = "Billing")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } }
            """,
        "SPO0174" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = \"Nowhere\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0175" => Source("[SpoField(2), SpoPrivacy(Purpose = \"Payroll\", RetentionFrom = nameof(Billed))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0176" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }\n"
            + "[SpoField(3), SpoGdpr(Purpose = \"Billing\", Retention = \"P2Y\")] public string? Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }"),
        "SPO0177" => Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }\n"
            + "[SpoField(3), SpoGdpr(Purpose = \"billing\")] public string? Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }"),
        "SPO0178" => Source("[SpoField(2), SpoGdpr(LegalBasis = (SpoLegalBasis)99)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0179" => Source("[SpoField(2), SpoExportExclude] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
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

    [Fact]
    public void APlainSecurityFieldCanDeclareAnExportExclusionForDerivedSubjects()
    {
        var run = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id(1)}}"), SpoSecurityRelevant]
            public partial class Account : SPOBaseObject
            {
                [SpoField(1), SpoExportExclude, SpoAuditExclude] public Guid Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
            }
            [SpoEntity("{{Id(2)}}"), SpoMapInheritance(SpoInheritance.ParentTable), SpoDataSubject]
            public sealed partial class Person : Account;
            """);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains(run.GeneratedTrees, tree => tree.ToString().Contains("ExportExclude = true", StringComparison.Ordinal));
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
            $"[SpoField(2), SpoGdpr(Purpose = \"{purpose}\", Retention = \"P10Y\", RetentionFrom = nameof(Billed), LegalBasis = SpoLegalBasis.LegalObligation, ExportExclude = true)] public string? Note {{ get => field; set => SetPropertyValue(nameof(Note), ref field, value); }}"));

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
                [SpoField(1)] public DateTime Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
                [SpoField(2), SpoGdpr(Purpose = "Audit", Retention = "P1W", RetentionFrom = nameof(Seen))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
            }
            """);
        var full = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"));

        Assert.Empty(lite.GeneratorDiagnostics);
        Assert.Empty(full.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1,", lite.GeneratedTrees.Single().ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("retentionFromField", full.GeneratedTrees.Single(t => t.ToString().Contains("Invoice", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACreationTimeCanBeNamedAsTheSourceOfAFullClass()
    {
        var run = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = nameof(CreatedAt))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1000002", run.GeneratedTrees.Single(t => t.ToString().Contains("Invoice", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    // A reference, a protected date, a time of day, a number, a computed property, a dotted name and a name no property has.
    [InlineData("[SpoField(3), SpoAssociation(\"Of2\")] public partial Customer? Other { get; set; }", "Other")]
    [InlineData("[SpoField(3), SpoGdpr] public DateOnly Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }", "Secret")]
    [InlineData("[SpoField(3), SpoPrivacy] public DateOnly Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }", "Secret")]
    [InlineData("[SpoField(3)] public TimeOnly Opens { get => field; set => SetPropertyValue(nameof(Opens), ref field, value); }", "Opens")]
    [InlineData("[SpoField(3)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }", "Count")]
    [InlineData("public DateOnly Computed => Billed;", "Computed")]
    [InlineData("", "Billed.Year")]
    [InlineData("", "billed")]
    public void ARetentionSourceThatIsNoStoredDateFieldIsRefused(string members, string source)
    {
        var diagnostic = Single(Source(members + $"\n[SpoField(2), SpoGdpr(Purpose = \"Billing\", RetentionFrom = \"{source}\")] public string? Note {{ get => field; set => SetPropertyValue(nameof(Note), ref field, value); }}"), "SPO0174");

        Assert.Contains(source, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldOfABaseClassTakesItsSourceFromTheBaseClassOnly()
    {
        var good = GeneratorHarness.Run(Usings + $$"""
            [SpoBaseClass]
            public abstract partial class Dated : SPOBaseObject
            {
                [SpoField(1)] public DateOnly Opened { get => field; set => SetPropertyValue(nameof(Opened), ref field, value); }
                [SpoField(2), SpoGdpr(Purpose = "Billing", RetentionFrom = nameof(Opened))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
            }
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Person : Dated { [SpoField(3)] public DateOnly Closed { get => field; set => SetPropertyValue(nameof(Closed), ref field, value); } }
            """);
        var bad = GeneratorHarness.Run(Usings + $$"""
            [SpoBaseClass]
            public abstract partial class Dated : SPOBaseObject
            {
                [SpoField(2), SpoGdpr(Purpose = "Billing", RetentionFrom = "Closed")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
            }
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Person : Dated { [SpoField(3)] public DateOnly Closed { get => field; set => SetPropertyValue(nameof(Closed), ref field, value); } }
            """);

        Assert.Empty(good.GeneratorDiagnostics);
        Assert.Contains("retentionFromField: 1", good.GeneratedTrees.Single(t => t.ToString().Contains("Person", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
        Assert.Equal("SPO0174", Assert.Single(bad.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void ThePurposeRulesHoldAcrossClassesOfTheAssembly()
    {
        var run = GeneratorHarness.Run(Source("[SpoField(2), SpoGdpr(Purpose = \"Billing\", Retention = \"P1Y\", LegalBasis = SpoLegalBasis.Contract)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }",
            $$"""
            [SpoEntity("{{Id(3)}}")]
            public partial class Quote : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Of3")] public partial Customer? Customer { get; set; }
                [SpoField(2), SpoGdpr(Purpose = "Billing", Retention = "P1Y", LegalBasis = SpoLegalBasis.Consent)] public string? Remark { get => field; set => SetPropertyValue(nameof(Remark), ref field, value); }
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
