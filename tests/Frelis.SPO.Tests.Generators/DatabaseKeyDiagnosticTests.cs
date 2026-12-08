using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// <c>[SpoDatabaseKey]</c> in the generator (card P1.F20.1, D-135): the key generation in the metadata, and the build errors for a key type
/// a database cannot generate (SPO0182) and for the attribute where it does not belong, in four languages.
/// </summary>
public sealed class DatabaseKeyDiagnosticTests
{
    private const string Usings = "using System;\nusing Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string RootId = "3f2504e0-4f89-11d3-9a0c-0305e82c3321";
    private const string DerivedId = "3f2504e0-4f89-11d3-9a0c-0305e82c3322";
    private const string Marker = "KeyGeneration = global::Frelis.SPO.Abstractions.Metadata.SpoKeyGeneration.Database,";

    private static string Root(string baseClass, string attributes = "[SpoDatabaseKey] ") =>
        $"{attributes}[SpoEntity(\"{RootId}\")] public partial class Customer : {baseClass} {{ [SpoField(1)] public int Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} }}";

    private static GeneratorRun Run(params string[] code) => GeneratorHarness.Run(Usings + string.Join("\n", code));

    private static string Generated(GeneratorRun run, string type) =>
        run.GeneratedTrees.Single(t => t.FilePath.Contains(type, StringComparison.Ordinal)).ToString();

    [Theory]
    [InlineData("SPOObject<int>")]
    [InlineData("SPOObject<long>")]
    [InlineData("SPOLiteObject<int>")]
    [InlineData("SPOLiteObject<long>")]
    public void AnIntegerKeyClassWithTheAttributeSaysSoInItsMetadata(string baseClass)
    {
        var run = Run(Root(baseClass));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains(Marker, Generated(run, "Customer"), StringComparison.Ordinal);
    }

    [Fact]
    public void AClassWithoutTheAttributeSaysNothingAboutItsKey()
    {
        var run = Run(Root("SPOObject<int>", ""));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("KeyGeneration", Generated(run, "Customer"), StringComparison.Ordinal);
    }

    private static string Derived(string attributes = "") =>
        $"{attributes}[SpoMapInheritance(SpoInheritance.OwnTable)] [SpoEntity(\"{DerivedId}\")] public partial class Vip : Customer {{ [SpoField(2)] public int Rank {{ get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }} }}";

    [Fact]
    public void ADerivedClassTakesTheKeyGenerationOfItsRoot()
    {
        var run = Run(Root("SPOObject<long>"), Derived());

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains(Marker, Generated(run, "Vip"), StringComparison.Ordinal);
    }

    [Fact]
    public void ADerivedClassTakesTheKeyGenerationOfARootInAnotherAssembly()
    {
        var library = GeneratorHarness.NamedReferenceOf("Shop.Base", Usings + Root("SPOObject<long>"));
        var run = GeneratorHarness.RunAs("Shop.App", [library], Usings + Derived());

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains(Marker, Generated(run, "Vip"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPOBaseObject", "System.Guid")]
    [InlineData("SPOObject<Guid>", "System.Guid")]
    [InlineData("SPOObject<string>", "string")]
    [InlineData("SPOLiteObject<string>", "string")]
    public void AKeyTheDatabaseCannotGenerateIsSpo0182(string baseClass, string type)
    {
        var run = Run(Root(baseClass));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0182", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Customer'", message, StringComparison.Ordinal);
        Assert.Contains($"'{type}'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAttributeOnADerivedClassIsSpo0079()
    {
        var run = Run(Root("SPOObject<int>", ""), Derived("[SpoDatabaseKey] "));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0079", diagnostic.Id);
        Assert.Contains("[SpoDatabaseKey]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAttributeOnABaseClassWithoutATableIsSpo0083()
    {
        var run = Run("[SpoDatabaseKey] [SpoBaseClass] public abstract partial class Shared : SPOObject<int> { [SpoField(1000)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0083", diagnostic.Id);
        Assert.Contains("[SpoDatabaseKey]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAttributeOnANonPersistentClassIsSpo0120()
    {
        var run = Run("[SpoDatabaseKey] [SpoNonPersistent] public partial class Row : SPOLiteObject<int> { [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0120", diagnostic.Id);
        Assert.Contains("[SpoDatabaseKey]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "generates only int and long")]
    [InlineData("de", "erzeugt nur Schlüssel")]
    [InlineData("hr", "generira samo ključeve")]
    [InlineData("es", "solo genera claves")]
    public void TheMessageIsTranslated(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(text, Assert.Single(Run(Root("SPOObject<string>")).GeneratorDiagnostics).GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
