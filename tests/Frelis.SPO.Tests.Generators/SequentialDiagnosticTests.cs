using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The generator errors of <c>[SpoSequential]</c> (card P1.F8.1, D-87): one per rule, at the property, in four languages.</summary>
public sealed class SequentialDiagnosticTests
{
    private const string Fields = """
        [SpoField(1)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
        [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
        [SpoField(3)] public int? Month { get => field; set => SetPropertyValue(nameof(Month), ref field, value); }
        [SpoField(5)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
        [SpoField(6)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
        [SpoField(7)] public string? Tag { get => field; set => SetPropertyValue(nameof(Tag), ref field, value); }
        [SpoField(8)] public byte[]? Hash { get => field; set => SetPropertyValue(nameof(Hash), ref field, value); }
        [SpoField(9)] public long A { get => field; set => SetPropertyValue(nameof(A), ref field, value); }
        [SpoField(10)] public long B { get => field; set => SetPropertyValue(nameof(B), ref field, value); }
        [SpoField(11)] public long C { get => field; set => SetPropertyValue(nameof(C), ref field, value); }
        public string Shown => DeviceCode;
        public bool Ready => Year > 0;
        public int Count => 1;
        public bool? Maybe => null;
        public static bool Always => true;
        """;

    private static Diagnostic Only(string member, string fields = Fields)
    {
        var run = GeneratorHarness.Run(SequentialGenerationTests.Source(fields + "\n" + member));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'Shop.Model.Invoice.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return diagnostic;
    }

    private static string Number(string arguments = "", string type = "long") =>
        $"[SpoField(4), SpoSequential{(arguments.Length == 0 ? "" : "(" + arguments + ")")}] public {type} Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }}{(type.StartsWith("string", StringComparison.Ordinal) ? " = \"\";" : "")}";

    [Theory]
    [InlineData("string")]
    [InlineData("decimal")]
    [InlineData("bool")]
    [InlineData("Guid")]
    [InlineData("Kind")]
    [InlineData("double")]
    public void AWrongPropertyTypeIsSpo0062(string type)
    {
        var diagnostic = Only(Number(type: type));

        Assert.Equal("SPO0062", diagnostic.Id);
        Assert.Contains("Number", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[SpoSequential] public long Loose { get; set; }", "Loose")] // not stored
    [InlineData("[SpoSequential] public long Computed => 1;", "Computed")]
    public void APropertyThatIsNotAStoredFieldIsSpo0063(string member, string name)
    {
        var diagnostic = Only(member);

        Assert.Equal("SPO0063", diagnostic.Id);
        Assert.Contains($".{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void OnAKeyViewOfAReferenceItIsSpo0063()
    {
        const string source = """
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
            public partial class Invoice : SPOLiteObject<System.Guid>
            {
                [SpoField(1), SpoAssociation("Invoice-Maker")] public partial Maker? Maker { get; set; }
                [SpoKeyOf(nameof(Maker)), SpoSequential] public partial long? MakerId { get; }
            }
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3302")]
            public partial class Maker : SPOLiteObject<long>
            {
                [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
            }
            """;

        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);

        Assert.Equal("SPO0063", diagnostic.Id);
        Assert.Contains(".MakerId'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Shown")] // a property without [SpoField]
    [InlineData("year")] // names are case-sensitive
    [InlineData("")]
    public void ASeriesFieldThatIsUnknownOrNotStoredIsSpo0064(string name)
    {
        var diagnostic = Only(Number($"SeriesBy = new[] {{ \"Year\", \"{name}\" }}"));

        Assert.Equal("SPO0064", diagnostic.Id);
        Assert.Contains($"'{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Month")] // nullable
    [InlineData("Tag")] // nullable text
    [InlineData("Total")] // decimal
    [InlineData("At")] // DateTime
    [InlineData("Hash")] // bytes
    public void ASeriesFieldThatIsNullableOrOfAnUnsupportedTypeIsSpo0065(string name)
    {
        var diagnostic = Only(Number($"SeriesBy = new[] {{ \"{name}\" }}"));

        Assert.Equal("SPO0065", diagnostic.Id);
        Assert.Contains($"'{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"Year\", \"DeviceCode\", \"Year\"", "Year")] // a name twice
    [InlineData("\"Number\"", "Number")] // the sequential property itself
    public void ASeriesFieldTwiceOrTheNumberItselfIsSpo0066(string names, string reported)
    {
        var diagnostic = Only(Number($"SeriesBy = new[] {{ {names} }}"));

        Assert.Equal("SPO0066", diagnostic.Id);
        Assert.Contains($"'{reported}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void MoreThanFourSeriesFieldsAreSpo0067()
    {
        var diagnostic = Only(Number("SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\", \"C\" }"));

        Assert.Equal("SPO0067", diagnostic.Id);
        Assert.Contains("5", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        // Four are the most, and four are accepted.
        Assert.Empty(GeneratorHarness.Run(SequentialGenerationTests.Source(Fields + "\n" + Number("SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\" }"))).GeneratorDiagnostics);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Count")] // an int
    [InlineData("Maybe")] // a nullable bool
    [InlineData("Always")] // static
    [InlineData("DeviceCode")]
    public void AssignWhenThatIsNotABoolPropertyOfTheClassIsSpo0068(string name)
    {
        var diagnostic = Only(Number($"AssignWhen = \"{name}\""));

        Assert.Equal("SPO0068", diagnostic.Id);
        Assert.Contains($"'{name}'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void EachWrongPropertyGetsItsOwnErrorAndTheRightOnesAreUntouched()
    {
        var run = GeneratorHarness.Run(SequentialGenerationTests.Source(Fields + """

            [SpoField(4), SpoSequential(SeriesBy = new[] { "Missing" })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            [SpoField(12), SpoSequential(AssignWhen = "Count")] public int Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
            [SpoField(13), SpoSequential] public decimal Wrong { get => field; set => SetPropertyValue(nameof(Wrong), ref field, value); }
            """));

        Assert.Equal(["SPO0062", "SPO0064", "SPO0068"], run.GeneratorDiagnostics.Select(d => d.Id).Order());
    }

    [Theory]
    [InlineData("SPO0062", "TYPE", "en", "needs an int, a long or the nullable form of one")]
    [InlineData("SPO0062", "TYPE", "de", "braucht ein int, ein long oder deren Nullable-Form")]
    [InlineData("SPO0062", "TYPE", "es", "necesita un int, un long o su forma anulable")]
    [InlineData("SPO0062", "TYPE", "hr", "treba int, long ili njihov nullable oblik")]
    [InlineData("SPO0063", "LOOSE", "en", "is a stored field of the class with [SpoField]")]
    [InlineData("SPO0063", "LOOSE", "de", "ist ein gespeichertes Feld der Klasse mit [SpoField]")]
    [InlineData("SPO0063", "LOOSE", "es", "es un campo almacenado de la clase con [SpoField]")]
    [InlineData("SPO0063", "LOOSE", "hr", "je pohranjeno polje klase s [SpoField]")]
    [InlineData("SPO0064", "SeriesBy = new[] { \"Missing\" }", "en", "which is not a stored field of the class")]
    [InlineData("SPO0064", "SeriesBy = new[] { \"Missing\" }", "de", "das kein gespeichertes Feld der Klasse ist")]
    [InlineData("SPO0064", "SeriesBy = new[] { \"Missing\" }", "es", "que no es un campo almacenado de la clase")]
    [InlineData("SPO0064", "SeriesBy = new[] { \"Missing\" }", "hr", "što nije pohranjeno polje klase")]
    [InlineData("SPO0065", "SeriesBy = new[] { \"Month\" }", "en", "which is nullable or of a type a series cannot use")]
    [InlineData("SPO0065", "SeriesBy = new[] { \"Month\" }", "de", "das Nullable ist oder einen Typ hat, den eine Serie nicht verwenden kann")]
    [InlineData("SPO0065", "SeriesBy = new[] { \"Month\" }", "es", "que es anulable o de un tipo que una serie no puede usar")]
    [InlineData("SPO0065", "SeriesBy = new[] { \"Month\" }", "hr", "koje je nullable ili je tipa koji serija ne može koristiti")]
    [InlineData("SPO0066", "SeriesBy = new[] { \"Year\", \"Year\" }", "en", "name each series field once")]
    [InlineData("SPO0066", "SeriesBy = new[] { \"Year\", \"Year\" }", "de", "nennen Sie jedes Serienfeld einmal")]
    [InlineData("SPO0066", "SeriesBy = new[] { \"Year\", \"Year\" }", "es", "nombre cada campo de serie una vez")]
    [InlineData("SPO0066", "SeriesBy = new[] { \"Year\", \"Year\" }", "hr", "navedite svako polje serije jednom")]
    [InlineData("SPO0067", "SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\", \"C\" }", "en", "a series has at most four fields")]
    [InlineData("SPO0067", "SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\", \"C\" }", "de", "eine Serie hat höchstens vier Felder")]
    [InlineData("SPO0067", "SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\", \"C\" }", "es", "una serie tiene como máximo cuatro campos")]
    [InlineData("SPO0067", "SeriesBy = new[] { \"DeviceCode\", \"Year\", \"A\", \"B\", \"C\" }", "hr", "serija ima najviše četiri polja")]
    [InlineData("SPO0068", "AssignWhen = \"Count\"", "en", "which is not a readable bool property of the class")]
    [InlineData("SPO0068", "AssignWhen = \"Count\"", "de", "das keine lesbare bool-Eigenschaft der Klasse ist")]
    [InlineData("SPO0068", "AssignWhen = \"Count\"", "es", "que no es una propiedad bool legible de la clase")]
    [InlineData("SPO0068", "AssignWhen = \"Count\"", "hr", "što nije čitljivo bool svojstvo klase")]
    public void EachMessageIsTranslated(string id, string what, string culture, string expected)
    {
        var member = what switch
        {
            "TYPE" => Number(type: "decimal"),
            "LOOSE" => "[SpoSequential] public long Loose { get; set; }",
            _ => Number(what),
        };
        var diagnostic = Only(member);

        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }

    // A hierarchy (D-84): Doc is the root, Sub is derived with the given mapping; the number sits on Sub.
    private static string Hierarchy(string mapping, string seriesBy) => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3311")]
        public partial class Doc : SPOObject<System.Guid>
        {
            [SpoField(1)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
        }
        [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3312"), SpoMapInheritance(SpoInheritance.{{mapping}})]
        public partial class Sub : Doc
        {
            [SpoField(2)] public string Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); } = "";
            [SpoField(3), SpoSequential(SeriesBy = new[] { {{seriesBy}} })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
        }
        """;

    [Theory]
    [InlineData("\"Year\"", "Year")] // stored in the root's table
    [InlineData("\"Branch\", \"Year\"", "Year")]
    public void ASeriesFieldInAnotherTableOfTheHierarchyIsSpo0086(string seriesBy, string reported)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Hierarchy("OwnTable", seriesBy)).GeneratorDiagnostics);

        Assert.Equal("SPO0086", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($"names '{reported}', which is stored in the table of 'Shop.Model.Doc'", message, StringComparison.Ordinal);
        Assert.Contains("the number is stored in the table of 'Shop.Model.Sub'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OwnTable", "\"Branch\"")] // own table, own field
    [InlineData("OwnTable", "\"Id\"")] // the key is in every table
    [InlineData("ParentTable", "\"Year\", \"Branch\"")] // everything in the root's table
    public void ASeriesInTheNumbersOwnTableIsAccepted(string mapping, string seriesBy) =>
        Assert.Empty(GeneratorHarness.Run(Hierarchy(mapping, seriesBy)).GeneratorDiagnostics);

    [Theory]
    [InlineData("en", "a number and its series fields are stored in one table")]
    [InlineData("de", "eine Nummer und ihre Serienfelder liegen in einer Tabelle")]
    [InlineData("es", "un número y sus campos de serie se almacenan en una sola tabla")]
    [InlineData("hr", "broj i njegova polja serije spremaju se u jednu tablicu")]
    public void TheSpo0086MessageIsTranslated(string culture, string expected)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Hierarchy("OwnTable", "\"Year\"")).GeneratorDiagnostics);

        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }

    [Fact]
    public void AParentsNumberIsThePropertyEntryOfTheDeclaringClass()
    {
        // Card P1.F2b.10: Sub reuses Doc's metadata entry of Number, so both count under Doc's series.
        const string source = """
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3321")]
            public partial class Doc : SPOObject<System.Guid>
            {
                [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            }
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3322"), SpoMapInheritance(SpoInheritance.OwnTable)]
            public partial class Sub : Doc
            {
                [SpoField(2)] public string Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); } = "";
            }
            """;

        var run = GeneratorHarness.Run(source);

        Assert.Empty(run.GeneratorDiagnostics);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("global::System.Linq.Enumerable.First(global::Shop.Model.Doc.SpoMetadata.Properties, static p => p.Number == 1)", generated, StringComparison.Ordinal);
    }
}
