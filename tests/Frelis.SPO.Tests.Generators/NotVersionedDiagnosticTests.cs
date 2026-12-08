using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// <c>[SpoNotVersioned]</c> (card P1.F5b.9, D-183): on a stored scalar field it becomes <c>PropertyMetadata.IsNotVersioned</c>; on a system
/// property (SPO0188) or anything not stored in one column (SPO0189) it is a generator error, in four languages.
/// </summary>
public sealed class NotVersionedDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3511";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3512";

    private static string Source(string members, string baseClass = "SPOLiteObject<int>", string attribute = $"SpoEntity(\"{Id1}\")") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        [{{attribute}}]
        public partial class Page : {{baseClass}}
        {
            {{members}}
        }
        [SpoEntity("{{Id2}}")]
        public partial class Maker : SPOLiteObject<int>
        {
            [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
        }
        """;

    [Fact]
    public void TheGeneratedMetadataMarksTheProperty()
    {
        var run = GeneratorHarness.Run(Source("""
            [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
            [SpoField(2), SpoNotVersioned] public int Views { get => field; set => SetPropertyValue(nameof(Views), ref field, value); }
            """, "SPOBaseObject"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Equal(1, generated.Split("IsNotVersioned = true").Length - 1);
        Assert.DoesNotContain("SpoNotVersionedAttribute", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[SpoNotVersioned] public new partial System.DateTime CreatedAt { get; set; }", "SPOBaseObject", "SPO0188")]
    [InlineData("[SpoNotVersioned] public new int Id => 0;", "SPOLiteObject<int>", "SPO0188")]
    [InlineData("[SpoNotVersioned] public int Plain { get; set; }", "SPOLiteObject<int>", "SPO0189")]
    [InlineData("[SpoField(1), SpoAssociation(\"Page-Maker\"), SpoNotVersioned] public partial Maker? Maker { get; set; }", "SPOLiteObject<int>", "SPO0189")]
    [InlineData("[SpoField(1), SpoSequential, SpoNotVersioned] public int? Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }", "SPOBaseObject", "SPO0189")]
    public void TheAttributeAnywhereElseIsAnErrorInFourLanguages(string members, string baseClass, string id)
    {
        var run = GeneratorHarness.Run(Source(members, baseClass));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var texts = new[] { "en", "hr", "de", "es" }.Select(l => diagnostic.GetMessage(CultureInfo.GetCultureInfo(l))).ToList();
        Assert.Equal(4, texts.Distinct().Count());
        Assert.All(texts, t => Assert.Contains("[SpoNotVersioned]", t, StringComparison.Ordinal));
    }

    [Fact]
    public void ANonPersistentClassRefusesIt()
    {
        var run = GeneratorHarness.Run(Source("[SpoField(1), SpoNotVersioned] public int Views { get => field; set => SetPropertyValue(nameof(Views), ref field, value); }", attribute: "SpoNonPersistent"));

        Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0189");
    }

    [Fact]
    public void AMemberOfAComplexValueTypeRefusesIt()
    {
        var run = GeneratorHarness.Run($$"""
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            [SpoValueType]
            public readonly record struct Counter
            {
                [SpoField(1), SpoNotVersioned] public int Count { get; init; }
            }
            [SpoEntity("{{Id1}}")]
            public partial class Page : SPOLiteObject<int>
            {
                [SpoField(1)] public Counter Hits { get => field; set => SetPropertyValue(nameof(Hits), ref field, value); }
            }
            """);

        Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0189");
    }
}
