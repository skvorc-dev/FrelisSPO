using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Delayed properties (card P1.F5e.1, D-76): <c>[SpoDelayed]</c> on a generated partial property of a reference type or a nullable value type becomes
/// <c>PropertyMetadata.IsDelayed</c>; anywhere else it is a generator error, in four languages.
/// </summary>
public sealed class DelayedDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3501";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3502";

    private static string Source(string members, string baseClass = "SPOLiteObject<int>") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        [SpoEntity("{{Id1}}")]
        public partial class Page : {{baseClass}}
        {
            {{members}}
        }
        [SpoEntity("{{Id2}}")]
        public partial class Maker : SPOLiteObject<int>
        {
            [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
        }
        public static class Probe { public static EntityMetadata Get() => Page.SpoMetadata; }
        """;

    private static EntityMetadata Probe(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(stream.ToArray()).GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    private const string Members = """
        [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
        [SpoField(2), SpoDelayed] public partial byte[]? Scan { get; set; }
        [SpoField(3), SpoDelayed] public partial string Text { get; set; } = "";
        [SpoField(4), SpoDelayed] public partial int? Pages { get; set; }
        [SpoField(5)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
        """;

    [Fact]
    public void TheMetadataMarksEachDelayedProperty()
    {
        var delayed = Probe(Source(Members)).Properties.ToDictionary(p => p.ClrName, p => p.IsDelayed);

        Assert.True(delayed["Scan"]);
        Assert.True(delayed["Text"]);
        Assert.True(delayed["Pages"]);
        Assert.False(delayed["Title"]);
        Assert.False(delayed["Number"]);
        Assert.False(delayed["Id"]);
    }

    [Fact]
    public void TheGeneratedGetterAsksTheBaseClassAndTheSourceReadsNoAttributeAtRunTime()
    {
        var generated = string.Concat(GeneratorHarness.Run(Source(Members)).GeneratedTrees.Select(t => t.ToString()));

        Assert.Contains("IsDelayed = true", generated, StringComparison.Ordinal);
        Assert.Contains("SpoCheckGranted(", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoDelayedAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetCustomAttribute", generated, StringComparison.Ordinal);
    }

    // A new Id also hides the base member (SPO0013); the diagnostic asked for is the one of the attribute.
    private static Diagnostic Only(string source, string? id = null)
    {
        var all = GeneratorHarness.Run(source).GeneratorDiagnostics;
        var diagnostic = id is null ? Assert.Single(all) : Assert.Single(all, d => d.Id == id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        return diagnostic;
    }

    [Theory]
    [InlineData("SPO0145", "[SpoDelayed] public byte[]? Scan { get; set; }", "Scan")]
    [InlineData("SPO0146", "[SpoField(1), SpoDelayed, SpoAssociation(\"Page-Maker\")] public partial Maker? Maker { get; set; }", "Maker")]
    [InlineData("SPO0147", "[SpoField(1), SpoDelayed, SpoSequential] public partial int? Number { get; set; }", "Number")]
    [InlineData("SPO0148", "[SpoField(1), SpoDelayed] public partial int Pages { get; set; }", "Pages")]
    [InlineData("SPO0148", "[SpoField(1), SpoDelayed] public partial System.Guid Code { get; set; }", "Code")]
    [InlineData("SPO0148", "[SpoField(1), SpoDelayed] public partial System.DateTime Day { get; set; }", "Day")]
    [InlineData("SPO0149", "[SpoField(1), SpoDelayed] public byte[]? Scan { get => field; set => SetPropertyValue(ref field, value); }", "Scan")]
    public void EachMisplacedAttributeIsOneError(string id, string member, string name)
    {
        var diagnostic = Only(Source(member));

        Assert.Equal(id, diagnostic.Id);
        Assert.Contains($"'Shop.Model.Page.{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void OnIdItIsSpo0144()
    {
        var diagnostic = Only(Source("[SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = \"\";\n[SpoDelayed] public new int Id { get; set; }"), "SPO0144");

        Assert.Equal("SPO0144", diagnostic.Id);
        Assert.Contains("'Shop.Model.Page.Id'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPO0144", "en", "the key is always read with the row")]
    [InlineData("SPO0144", "de", "der Schlüssel wird immer mit der Zeile gelesen")]
    [InlineData("SPO0144", "es", "la clave siempre se lee con la fila")]
    [InlineData("SPO0144", "hr", "ključ se uvijek čita s retkom")]
    [InlineData("SPO0145", "en", "not a persistent [SpoField] property")]
    [InlineData("SPO0145", "de", "keine persistente [SpoField]-Eigenschaft")]
    [InlineData("SPO0145", "es", "no es una propiedad persistente [SpoField]")]
    [InlineData("SPO0145", "hr", "nije trajno svojstvo [SpoField]")]
    [InlineData("SPO0146", "en", "a reference loads through its association")]
    [InlineData("SPO0146", "de", "eine Referenz wird über ihre Assoziation geladen")]
    [InlineData("SPO0146", "es", "una referencia se carga por su asociación")]
    [InlineData("SPO0146", "hr", "referenca se učitava preko svoje asocijacije")]
    [InlineData("SPO0147", "en", "which is a sequential number")]
    [InlineData("SPO0147", "de", "das eine fortlaufende Nummer ist")]
    [InlineData("SPO0147", "es", "que es un número secuencial")]
    [InlineData("SPO0147", "hr", "koje je uzastopni broj")]
    [InlineData("SPO0148", "en", "must not look like data")]
    [InlineData("SPO0148", "de", "darf nicht wie Daten aussehen")]
    [InlineData("SPO0148", "es", "no debe parecer un dato")]
    [InlineData("SPO0148", "hr", "ne smije izgledati kao podatak")]
    [InlineData("SPO0149", "en", "declare it 'partial' without an implementation")]
    [InlineData("SPO0149", "de", "als 'partial' ohne Implementierung")]
    [InlineData("SPO0149", "es", "declárela 'partial' sin implementación")]
    [InlineData("SPO0149", "hr", "kao 'partial' bez implementacije")]
    public void EachMessageIsTranslated(string id, string culture, string expected)
    {
        var member = id switch
        {
            "SPO0144" => "[SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = \"\";\n[SpoDelayed] public new int Id { get; set; }",
            "SPO0145" => "[SpoDelayed] public byte[]? Scan { get; set; }",
            "SPO0146" => "[SpoField(1), SpoDelayed, SpoAssociation(\"Page-Maker\")] public partial Maker? Maker { get; set; }",
            "SPO0147" => "[SpoField(1), SpoDelayed, SpoSequential] public partial int? Number { get; set; }",
            "SPO0148" => "[SpoField(1), SpoDelayed] public partial int Pages { get; set; }",
            _ => "[SpoField(1), SpoDelayed] public byte[]? Scan { get => field; set => SetPropertyValue(ref field, value); }",
        };
        var diagnostic = Only(Source(member), id);

        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }

    // Card P1.F5e.8b (owner 2026-11-30): a base class has no delayed storage yet, so the attribute is an error on the base class's property.
    [Fact]
    public void DelayedOnBaseClassPropertyIsAnError()
    {
        var source = $$"""
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            [SpoBaseClass] public abstract partial class Audited : SPOBaseObject
            {
                [SpoField(900001), SpoDelayed] public partial byte[]? Scan { get; set; }
            }
            [SpoEntity("{{Id1}}")]
            public partial class Page : Audited
            {
                [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
            }
            """;

        var diagnostic = Only(source, "SPO0181");

        Assert.Equal("SPO0181", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Shop.Model.Audited.Scan'", message, StringComparison.Ordinal);
        Assert.Contains("[SpoBaseClass]", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DelayedOnThePersistentClassHasNoDiagnostic()
    {
        var run = GeneratorHarness.Run(Source(Members));

        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void AGroupOfAtLeastTwoIsCarriedInTheMetadata()
    {
        var groups = Probe(Source("""
            [SpoField(1), SpoDelayed(Group = "media")] public partial byte[]? Scan { get; set; }
            [SpoField(2), SpoDelayed(Group = "media")] public partial byte[]? Thumb { get; set; }
            [SpoField(3), SpoDelayed] public partial string? Text { get; set; }
            """)).Properties.ToDictionary(p => p.ClrName, p => p.DelayedGroup);

        Assert.Equal(("media", "media"), (groups["Scan"], groups["Thumb"]));
        Assert.Null(groups["Text"]);
    }

    [Theory]
    [InlineData("[SpoField(1), SpoDelayed(Group = \"media\")] public partial byte[]? Scan { get; set; }\n    [SpoField(2), SpoDelayed(Group = \"Media\")] public partial byte[]? Thumb { get; set; }", "SPO0190", 2)]
    [InlineData("[SpoField(1), SpoDelayed(Group = \" \")] public partial byte[]? Scan { get; set; }", "SPO0191", 1)]
    public void AGroupOfOneOrWithoutANameIsAnErrorInFourLanguages(string members, string id, int count)
    {
        var found = GeneratorHarness.Run(Source(members)).GeneratorDiagnostics.Where(d => d.Id == id).ToList();

        Assert.Equal(count, found.Count);
        var texts = new[] { "en", "hr", "de", "es" }.Select(l => found[0].GetMessage(CultureInfo.GetCultureInfo(l))).ToList();
        Assert.Equal(4, texts.Distinct().Count());
    }
}
