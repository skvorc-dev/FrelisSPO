using System.Globalization;
using System.Resources;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Alias properties (card P1.F5e.2a, D-83): a body outside the first subset, or <c>[SpoAlias]</c> where it cannot stand, is one generator error at the
/// construct, naming the class and the alias, in four languages.
/// </summary>
public sealed class AliasDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3611";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3612";

    private static string Source(string members) => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        public enum OrderStatus { Open, Paid, Cancelled }
        [SpoValueType] public sealed record Geo { [SpoField(1)] public double Lat { get; init; } }
        [SpoEntity("{{Id1}}")]
        public partial class Order : SPOLiteObject<int>
        {
            public const int Limit = 100;
            public static int Threshold { get; } = 1;
            public int Computed => 2;
            [SpoField(1)] public OrderStatus Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
            [SpoField(2)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
            [SpoField(3)] public bool IsActive { get => field; set => SetPropertyValue(nameof(IsActive), ref field, value); }
            [SpoField(4)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
            {{members}}
        }
        [SpoEntity("{{Id2}}")]
        public partial class Maker : SPOLiteObject<int>
        {
            [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
        }
        """;

    private const string Header = """
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        """;

    // One case per code: the source, the alias it names and, where the message carries it, the construct.
    public static TheoryData<string, string, string, string?> Cases => new()
    {
        { "SPO0150", Source("[SpoField(9)] public Geo? Place { get => field; set => SetPropertyValue(nameof(Place), ref field, value); }\n[SpoAlias] public Geo? Copy => Place;"), "Copy", "'Shop.Model.Geo?'" },
        { "SPO0151", Source("[SpoAlias] public bool IsBig { get { return Quantity > 1; } }"), "IsBig", null },
        { "SPO0151", Source("[SpoAlias] public static bool Always => Limit > 1;"), "Always", null },
        { "SPO0151", Source("[SpoAlias] public bool Flag { get; set; }"), "Flag", null },
        { "SPO0151", Source("[SpoAlias] public virtual bool IsBig => Quantity > 1;"), "IsBig", null },
        { "SPO0152", Source("[SpoField(9), SpoAlias] public bool IsBig => Quantity > 1;"), "IsBig", null },
        { "SPO0153", Header + $$"""
            [SpoNonPersistent] public partial class Draft : SPOLiteObject<int>
            {
                [SpoField(1)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
                [SpoAlias] public bool IsBig => Quantity > 1;
            }
            """, "IsBig", null },
        { "SPO0153", Header + $$"""
            [SpoBaseClass] public abstract partial class Counted : SPOLiteObject<int>
            {
                [SpoField(900001)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
                [SpoAlias] public bool IsBig => Quantity > 1;
            }
            [SpoEntity("{{Id1}}")] public partial class Order : Counted { }
            """, "IsBig", null },
        { "SPO0153", Header + """
            public partial class Plain
            {
                public int Quantity { get; set; }
                [SpoAlias] public bool IsBig => Quantity > 1;
            }
            """, "IsBig", null },
        { "SPO0154", Source("[SpoAlias] public bool IsBig => Quantity / Quantity > 1;"), "IsBig", "'/'" },
        { "SPO0154", Source("[SpoAlias] public bool HasNote => Note?.Length > 0;"), "HasNote", "'?.'" },
        { "SPO0154", Source("[SpoAlias] public bool HasNote => Note is null;"), "HasNote", "'is'" },
        { "SPO0154", Source("[SpoAlias] public bool IsBig => (long)Quantity > 1;"), "IsBig", "'(T)'" },
        { "SPO0155", Source("[SpoAlias] public bool HasNote => Note!.StartsWith(\"a\");"), "HasNote", "'StartsWith'" },
        { "SPO0155", Source("[SpoAlias] public bool Named => nameof(Note) == \"Note\";"), "Named", "'nameof'" },
        { "SPO0156", Source("[SpoAlias] public bool IsBig => Threshold < Quantity;"), "IsBig", "'Threshold'" },
        { "SPO0156", Source("[SpoAlias] public bool Long => Note!.Length > 1;"), "Long", null },
        { "SPO0156", Source("[SpoField(9), SpoAssociation(\"Order-Maker\")] public partial Maker? Maker { get; set; }\n[SpoAlias] public bool Acme => Maker!.Name == \"Acme\";"), "Acme", "'Name'" },
        { "SPO0157", Source("[SpoAlias] public bool IsBig => Computed > 1;"), "IsBig", "'Computed'" },
        { "SPO0157", Source("[SpoAlias] public bool IsSaved => Id > 0;"), "IsSaved", "'Id'" },
        { "SPO0158", Source("[SpoAlias] public bool LoopA => LoopB;\n[SpoAlias] public bool LoopB => LoopA;"), "LoopA", "'LoopA'" },
        { "SPO0159", Source("[SpoField(9), SpoAssociation(\"Order-Maker\")] public partial Maker? Maker { get; set; }\n[SpoAlias] public bool HasMaker => Maker != null;"), "HasMaker", "'Maker'" },
        { "SPO0160", Source("[SpoField(9), SpoDelayed] public partial string? Text { get; set; }\n[SpoAlias] public bool HasText => Text != null;"), "HasText", "'Text'" },
        { "SPO0161", Source("[SpoField(9), SpoPrivacy] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }\n[SpoAlias] public bool HasSecret => Secret != null;"), "HasSecret", "'Secret'" },
        { "SPO0162", Source("[SpoField(9)] public Geo? Place { get => field; set => SetPropertyValue(nameof(Place), ref field, value); }\n[SpoAlias] public bool HasPlace => Place != null;"), "HasPlace", "'Place'" },
        { "SPO0163", Source("[SpoAlias] public bool Always => Limit > 0;"), "Always", "'>'" },
        { "SPO0163", Source("[SpoAlias] public bool Same => (Quantity > 1) == IsActive;"), "Same", "'=='" },
        { "SPO0164", Source("[SpoAlias] public bool IsLate => Status > OrderStatus.Open;"), "IsLate", "'Shop.Model.OrderStatus'" },
        { "SPO0164", Source("[SpoField(9)] public System.Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }\n[SpoAlias] public bool IsHigh => Code > default(System.Guid);"), "IsHigh", "'System.Guid'" },
        { "SPO0165", Source("[SpoAlias] public bool Always => true;"), "Always", null },
        { "SPO0165", Source("[SpoAlias] public bool Live => IsActive && true;"), "Live", null },
        { "SPO0166", Source("[SpoAlias] public bool IsBig => checked(Quantity + 1) > 2;"), "IsBig", "'checked'" },
        { "SPO0166", Source("[SpoAlias] public bool IsBig => unchecked(Quantity) > 2;"), "IsBig", "'unchecked'" },
        { "SPO0167", Source("[SpoField(9)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }\n[SpoField(10)] public byte[]? Copy { get => field; set => SetPropertyValue(nameof(Copy), ref field, value); }\n[SpoAlias] public bool Same => Data == Copy;"), "Same", "'Data'" },
        { "SPO0168", Source("[SpoAlias] public int Next => Quantity + 1;"), "Next", "'+'" },
        { "SPO0168", Source("[SpoAlias] public int Neg => -Quantity;"), "Neg", "'-'" },
        { "SPO0168", Source("[SpoAlias] public int Quotient => Quantity / -1;"), "Quotient", "'/'" },
        { "SPO0168", Source("[SpoAlias] public int Quotient => Quantity / 0;"), "Quotient", "'/'" },
        { "SPO0154", Source("[SpoAlias] public decimal Quotient => Quantity / 3m;"), "Quotient", "'/'" },
        { "SPO0169", Source("[SpoField(9)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }\n[SpoAlias] public long NextBig => Big + 1L;"), "NextBig", "'+'" },
    };

    // Some sources carry an error of the compiler or of another rule too (a [SpoField] alias has no setter, SPO0006); the one asked for is the alias rule.
    private static Diagnostic Only(string source, string id)
    {
        var matches = GeneratorHarness.Run(source).GeneratorDiagnostics.Where(d => d.Id == id).ToArray();
        Diagnostic diagnostic;
        if (id == "SPO0158")
        {
            Assert.NotEmpty(matches);
            diagnostic = matches[0];
        }
        else
        {
            diagnostic = Assert.Single(matches);
        }
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        return diagnostic;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EachRuleIsOneErrorNamingTheClassAndTheAlias(string id, string source, string alias, string? construct)
    {
        var run = GeneratorHarness.Run(source);
        var diagnostic = Only(source, id);

        // One mistake, one alias error (or two for a mutual cycle LoopA <-> LoopB).
        if (id != "SPO0158")
            Assert.Single(run.GeneratorDiagnostics, d => string.CompareOrdinal(d.Id, "SPO0150") >= 0 && string.CompareOrdinal(d.Id, "SPO0169") <= 0);
        var english = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($"'Shop.Model.Order.{alias}'", english.Replace("'Shop.Model.Draft.", "'Shop.Model.Order.").Replace("'Shop.Model.Counted.", "'Shop.Model.Order.").Replace("'Shop.Model.Plain.", "'Shop.Model.Order."), StringComparison.Ordinal);
        if (construct is not null)
            Assert.Contains(construct, english, StringComparison.Ordinal);
        // Nothing is generated for a class with an error.
        Assert.DoesNotContain(run.GeneratedTrees, t => t.ToString().Contains("SpoAliasesOf", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryCodeFromSpo0150ToSpo0169HasATest()
    {
        var tested = Cases.Select(row => (string)row[0]).ToHashSet();

        Assert.Equal(Enumerable.Range(150, 20).Select(n => "SPO0" + n), tested.Order());
    }

    [Theory]
    [InlineData("Items.Count(child => child.Quantity > 0)")]
    [InlineData("Items.Sum(child => child.Quantity + 1)")]
    public void AChildAliasRequiresAnUnfilteredCountOrADirectStoredSumSelector(string body)
    {
        var source = "using System.Linq;\n" + Header + $$"""
            [SpoEntity("{{Id1}}")]
            public partial class Order : SPOLiteObject<int>
            {
                [SpoAssociation("Order-Items")] public partial SpoCollection<Item> Items { get; }
                [SpoAlias] public int Total => {{body}};
            }
            [SpoEntity("{{Id2}}")]
            public partial class Item : SPOLiteObject<int>
            {
                [SpoField(1), SpoAssociation("Order-Items")] public partial Order? Order { get; set; }
                [SpoField(2)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
            }
            """;

        var error = Only(source, "SPO0155");

        Assert.Equal(body, source.Substring(error.Location.SourceSpan.Start, error.Location.SourceSpan.Length));
    }

    [Fact]
    public void TheErrorStandsAtTheConstruct()
    {
        var source = Source("[SpoAlias] public bool IsBig => Quantity > 1 && Quantity / Quantity > 3;");
        var diagnostic = Only(source, "SPO0154");

        var span = diagnostic.Location.SourceSpan;
        Assert.Equal("Quantity / Quantity", source.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("de", "Schreiben Sie ihn mit unterstützten Operatoren und gespeicherten Feldern")]
    [InlineData("es", "Reescríbelo con operadores admitidos y campos almacenados")]
    [InlineData("hr", "Prepišite ga podržanim operatorima i pohranjenim poljima")]
    [InlineData("en", "Rewrite it using supported operators and stored fields")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var diagnostic = Only(Source("[SpoAlias] public bool IsBig => Quantity / Quantity > 2;"), "SPO0154");

        var message = diagnostic.GetMessage(new CultureInfo(culture));
        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Contains("'Shop.Model.Order.IsBig'", message, StringComparison.Ordinal);
        Assert.Contains("'/'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hr")]
    public void EveryLanguageHasItsOwnTitleAndMessageForEveryCode(string culture)
    {
        var manager = new ResourceManager("Frelis.SPO.Generators.Resources.DiagnosticMessages", typeof(SpoMetadataGenerator).Assembly);
        var english = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        var translated = manager.GetResourceSet(new CultureInfo(culture), createIfNotExists: true, tryParents: false)!;

        foreach (var code in Enumerable.Range(150, 20).Select(n => "SPO0" + n))
            foreach (var key in new[] { code + "_Title", code + "_Message" })
            {
                var text = translated.GetString(key);
                Assert.False(string.IsNullOrWhiteSpace(text), culture + " " + key);
                Assert.NotEqual(english.GetString(key), text);
            }
    }
}
