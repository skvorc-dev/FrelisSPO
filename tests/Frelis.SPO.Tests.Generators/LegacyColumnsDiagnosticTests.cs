using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary><c>[SpoLegacyColumns]</c> in the generator (cards P1.F20.3a and 3b, D-135): the columns in the metadata and the build errors, in four languages.</summary>
public sealed class LegacyColumnsDiagnosticTests
{
    private const string Usings = "using System;\nusing Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string RootId = "3f2504e0-4f89-11d3-9a0c-0305e82c3331";
    private const string DerivedId = "3f2504e0-4f89-11d3-9a0c-0305e82c3332";

    private static string Marker(string name) => $"[SpoLegacyColumns(SoftDeleteMarker = {SymbolDisplay.FormatLiteral(name, quote: true)})] ";

    // Card P1.F20.5: the schema of [SpoEntity] reaches the metadata as written; Core checks it as an identifier at activation.
    [Theory]
    [InlineData("sales")]
    [InlineData("x\"; DROP TABLE y;--")]
    public void TheSchemaOfTheEntityIsInTheMetadataAsALiteral(string schema)
    {
        var run = Run($"[SpoEntity(\"{RootId}\", Schema = {SymbolDisplay.FormatLiteral(schema, quote: true)})] public partial class Customer : SPOBaseObject {{ [SpoField(1)] public int Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} }}");

        Assert.Empty(run.CompilationErrors);
        Assert.Contains("Schema = " + SymbolDisplay.FormatLiteral(schema, quote: true) + ",", Generated(run), StringComparison.Ordinal);
    }

    private static string Counter(string name) => $"[SpoLegacyColumns(LockCounter = {SymbolDisplay.FormatLiteral(name, quote: true)})] ";

    [Theory]
    [InlineData("SPOBaseObject", "")]
    [InlineData("SPOObject<int>", "[SpoVersioning] ")]
    [InlineData("SPOObject<long>", "[SpoSoftDelete(false)] ")]
    public void TheCounterIsInTheMetadata(string baseClass, string more)
    {
        var run = Run(Root(Counter("LockCount") + more, baseClass));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("{ LockCounterColumn = \"LockCount\" }", Generated(run), StringComparison.Ordinal);
    }

    [Fact]
    public void BothNamesAreInTheMetadataTheMarkerFirst()
    {
        var run = Run(Root("[SpoLegacyColumns(LockCounter = \"Locks\", SoftDeleteMarker = \"Gone\")] "));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("{ SoftDeleteMarkerColumn = \"Gone\", LockCounterColumn = \"Locks\" }", Generated(run), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x\"; DROP TABLE y;--")]
    [InlineData("a;b")]
    [InlineData("a--b")]
    [InlineData("a/*b")]
    [InlineData("quo'te")]
    [InlineData("two words")]
    [InlineData("1st")]
    [InlineData("")]
    public void ACounterNameThatIsNoIdentifierIsSpo0183(string name)
    {
        var diagnostic = Assert.Single(Run(Root(Counter(name))).GeneratorDiagnostics);

        Assert.Equal(("SPO0183", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Contains("LockCounter", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "switches versioning off")]
    [InlineData("de", "schaltet die Versionierung aus")]
    [InlineData("es", "desactiva el versionado")]
    [InlineData("hr", "isključuje verzioniranje")]
    public void ACounterWithVersioningSwitchedOffIsSpo0185(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var diagnostic = Assert.Single(Run(Root(Counter("LockCount") + "[SpoVersioning(false)] ")).GeneratorDiagnostics);
            Assert.Equal("SPO0185", diagnostic.Id);
            Assert.Contains(text, diagnostic.GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void BothNamesOnALiteClassAreOneError()
    {
        var run = Run(Root("[SpoLegacyColumns(LockCounter = \"Locks\", SoftDeleteMarker = \"Gone\")] ", "SPOLiteObject<Guid>"));

        Assert.Equal("SPO0041", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    private static string Root(string attributes, string baseClass = "SPOBaseObject") =>
        $"{attributes}[SpoEntity(\"{RootId}\")] public partial class Customer : {baseClass} {{ [SpoField(1)] public int Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} }}";

    private static GeneratorRun Run(params string[] code) => GeneratorHarness.Run(Usings + string.Join("\n", code));

    private static string Generated(GeneratorRun run) => run.GeneratedTrees.Single(static t => t.FilePath.Contains("Customer", StringComparison.Ordinal)).ToString();

    [Theory]
    [InlineData("SPOBaseObject", "")]
    [InlineData("SPOObject<int>", "[SpoSoftDelete] ")]
    [InlineData("SPOObject<long>", "[SpoVersioning(false)] ")]
    public void TheMarkerIsInTheMetadata(string baseClass, string more)
    {
        var run = Run(Root(Marker("DeletedMark") + more, baseClass));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("{ SoftDeleteMarkerColumn = \"DeletedMark\" }", Generated(run), StringComparison.Ordinal);
    }

    [Fact]
    public void AClassWithoutTheAttributeOrWithoutAMarkerNameSaysNothing()
    {
        foreach (var attributes in new[] { "", "[SpoLegacyColumns] " })
            Assert.DoesNotContain("SoftDeleteMarker", Generated(Run(Root(attributes))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x\"; DROP TABLE y;--")]
    [InlineData("a;b")]
    [InlineData("a--b")]
    [InlineData("a/*b")]
    [InlineData("quo'te")]
    [InlineData("two words")]
    [InlineData("1st")]
    [InlineData("")]
    [InlineData("é")]
    public void AMarkerNameThatIsNoIdentifierIsSpo0183(string name)
    {
        var run = Run(Root(Marker(name)));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("SPO0183", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Contains("'Customer'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AMarkerWithSoftDeleteSwitchedOffIsSpo0184()
    {
        var diagnostic = Assert.Single(Run(Root(Marker("DeletedMark") + "[SpoSoftDelete(false)] ")).GeneratorDiagnostics);

        Assert.Equal("SPO0184", diagnostic.Id);
    }

    [Theory]
    [InlineData("SPOLiteObject<Guid>", "SPO0041")]
    [InlineData("SPOLiteObject<int>", "SPO0041")]
    public void TheAttributeOnALiteClassIsAnError(string baseClass, string code)
    {
        var diagnostic = Assert.Single(Run(Root(Marker("DeletedMark"), baseClass)).GeneratorDiagnostics);

        Assert.Equal(code, diagnostic.Id);
        Assert.Contains("[SpoLegacyColumns]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAttributeOnADerivedABaseAndANonPersistentClassIsRefused()
    {
        var derived = Run(Root(""), $"{Marker("DeletedMark")}[SpoMapInheritance(SpoInheritance.OwnTable)] [SpoEntity(\"{DerivedId}\")] public partial class Vip : Customer {{ [SpoField(2)] public int Rank {{ get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }} }}");
        Assert.Equal("SPO0079", Assert.Single(derived.GeneratorDiagnostics).Id);

        var shared = Run($"{Marker("DeletedMark")}[SpoBaseClass] public abstract partial class Shared : SPOBaseObject {{ [SpoField(1000)] public int Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} }}");
        Assert.Equal("SPO0083", Assert.Single(shared.GeneratorDiagnostics).Id);

        var memory = Run($"{Marker("DeletedMark")}[SpoNonPersistent] public partial class Row : SPOBaseObject {{ [SpoField(1)] public int Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} }}");
        Assert.Equal("SPO0120", Assert.Single(memory.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("de", "kein Bezeichner", "weiches Löschen")]
    [InlineData("hr", "nije identifikator", "meko brisanje")]
    [InlineData("es", "no es un identificador", "borrado lógico")]
    public void TheMessagesAreTranslated(string culture, string name, string off)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(name, Assert.Single(Run(Root(Marker("a b"))).GeneratorDiagnostics).GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
            Assert.Contains(off, Assert.Single(Run(Root(Marker("Gone") + "[SpoSoftDelete(false)] ")).GeneratorDiagnostics).GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
