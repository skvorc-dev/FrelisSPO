using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// <c>[SpoGlobalFilter]</c> in the generator (card P1.F10.7b, D-128): the metadata with a delegate to the property, and the build errors
/// for a name used twice (SPO0071), a member that is not a static <c>SpoFilter</c> property (SPO0072) and an empty name (SPO0073), in four languages.
/// </summary>
public sealed class GlobalFilterDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\nusing Frelis.SPO.Abstractions.Query;\n";
    private const string ItemId = "3f2504e0-4f89-11d3-9a0c-0305e82c3321";
    private const string Active = "[SpoGlobalFilter(\"active\", CanIgnore = true)] public static SpoFilter ActiveOnly { get; } = SpoFilter.True;";

    private static string Item(params string[] members) =>
        $"[SpoEntity(\"{ItemId}\")] public partial class Item : SPOBaseObject {{ [SpoField(1)] public bool IsActive {{ get => field; set => SetPropertyValue(nameof(IsActive), ref field, value); }} {string.Join(" ", members)} }}";

    private static GeneratorRun Run(string code) => GeneratorHarness.Run(Usings + code);

    private static string Generated(GeneratorRun run) =>
        run.GeneratedTrees.Single(t => t.FilePath.Contains("Item", StringComparison.Ordinal)).ToString();

    [Fact]
    public void ADeclaredFilterIsInTheMetadataWithADelegateToItsProperty()
    {
        var run = Run(Item(Active, "[SpoGlobalFilter(\"locked\")] private static SpoFilter Locked => SpoFilter.False;"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = Generated(run);
        Assert.Contains("GlobalFilterMetadata(\"active\", true, static () => Item.ActiveOnly)", generated, StringComparison.Ordinal);
        Assert.Contains("GlobalFilterMetadata(\"locked\", false, static () => Item.Locked)", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassWithoutAGlobalFilterHasNoGlobalFilterMetadata()
    {
        var run = Run(Item());

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("GlobalFilter", Generated(run), StringComparison.Ordinal);
    }

    [Fact]
    public void ANameUsedTwiceOnAClassIsSpo0071AtTheSecondUse()
    {
        var run = Run(Item(Active, "[SpoGlobalFilter(\"active\")] public static SpoFilter Other { get; } = SpoFilter.False;"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0071", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'active'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[SpoGlobalFilter(\"active\")] public SpoFilter Instance { get; } = SpoFilter.True;")]
    [InlineData("[SpoGlobalFilter(\"active\")] public static bool Flag { get; } = true;")]
    [InlineData("[SpoGlobalFilter(\"active\")] public static SpoFilter WriteOnly { set { } }")]
    public void AMemberThatIsNotAStaticSpoFilterPropertyIsSpo0072(string member)
    {
        var run = Run(Item(member));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0072", diagnostic.Id);
    }

    [Fact]
    public void AnEmptyNameIsSpo0073()
    {
        var run = Run(Item("[SpoGlobalFilter(\" \")] public static SpoFilter Blank { get; } = SpoFilter.True;"));

        Assert.Equal("SPO0073", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("de", "doppelt", "statische", "Namen")]
    [InlineData("hr", "dvaput", "statičko", "ime")]
    [InlineData("es", "dos veces", "estática", "nombre")]
    public void TheMessagesAreTranslated(string culture, string twice, string notStatic, string noName)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(twice, Assert.Single(Run(Item(Active, "[SpoGlobalFilter(\"active\")] public static SpoFilter Other { get; } = SpoFilter.True;")).GeneratorDiagnostics)
                .GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
            Assert.Contains(notStatic, Assert.Single(Run(Item("[SpoGlobalFilter(\"a\")] public SpoFilter I { get; } = SpoFilter.True;")).GeneratorDiagnostics)
                .GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
            Assert.Contains(noName, Assert.Single(Run(Item("[SpoGlobalFilter(\"\")] public static SpoFilter B { get; } = SpoFilter.True;")).GeneratorDiagnostics)
                .GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
