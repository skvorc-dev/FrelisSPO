using System.Globalization;
using Frelis.SPO.Abstractions.Localization;
using Frelis.SPO.CodeFixes.Resources;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

// CurrentUICulture is per-thread state; the class runs its tests serially and restores the culture.
public sealed class LocalizationTests
{
    private const string Source =
        "using Frelis.SPO.Abstractions.Metadata;\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }";

    private const string AbstractSource =
        "using Frelis.SPO.Abstractions.Metadata;\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public abstract partial class Shape : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }";

    private const string InitOnlySource =
        "using Frelis.SPO.Abstractions.Metadata;\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public int X { get; init; } }";

    private static string MessageIn(string culture, string source = Source)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            return Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics).GetMessage();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void UnsupportedCultureReportsEnglish() =>
        Assert.Equal("Entity 'Customer' and every class containing it must be declared 'partial'", MessageIn("ja-JP"));

    [Fact]
    public void ApplicationCatalogIsSeparateFromCompilerResources()
    {
        var culture = CultureInfo.GetCultureInfo("fr-CA");
        SpoLocalization.RegisterCulture(culture, new Dictionary<string, string>
        {
            ["CoreMessages.SqlIdentifierInvalid"] = "Identifiant SQL non valide.",
        });
        Assert.Throws<ArgumentException>("translations", () => SpoLocalization.RegisterCulture(culture,
            new Dictionary<string, string> { ["CodeFixMessages.NewEntityId"] = "Attribuer un nouvel identifiant d’entité" }));
        Assert.Equal("Entity 'Customer' and every class containing it must be declared 'partial'", MessageIn(culture.Name));

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            Assert.Equal("Assign a new entity ID", CodeFixMessages.Get("NewEntityId"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("de", "muss als 'partial' deklariert sein")]
    [InlineData("hr", "moraju biti deklarirani kao 'partial'")]
    [InlineData("es", "deben declararse como 'partial'")]
    public void SupportedCultureReportsTranslatedText(string culture, string expected) =>
        Assert.Contains(expected, MessageIn(culture));

    [Theory]
    [InlineData("de", "abstrakte")]
    [InlineData("hr", "apstraktna")]
    [InlineData("es", "abstracta")]
    public void AbstractEntityMessageIsTranslated(string culture, string expected) =>
        Assert.Contains(expected, MessageIn(culture, AbstractSource));

    [Theory]
    [InlineData("en", "init-only")]
    [InlineData("de", "init")]
    [InlineData("hr", "init")]
    [InlineData("es", "init")]
    public void MissingAccessorMessageNamesInitOnlySetter(string culture, string expected) =>
        Assert.Contains(expected, MessageIn(culture, InitOnlySource));

    [Fact]
    public void FieldNumberReasonIsTranslated()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("de");
            var run = GeneratorHarness.Run(
                "using Frelis.SPO.Abstractions.Metadata;\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(0)] public int X { get; set; } }");
            Assert.Contains("positiv", Assert.Single(run.GeneratorDiagnostics).GetMessage());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private const string Parent = "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public partial class Doc : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public int A { get; set; } }\n";

    // The hierarchy messages of card P1.F2b.1 exist in every language.
    [Theory]
    [InlineData("de", "muss angeben", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\")] public partial class Sub : Doc { }")]
    [InlineData("hr", "mora reći", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\")] public partial class Sub : Doc { }")]
    [InlineData("es", "debe decir", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\")] public partial class Sub : Doc { }")]
    [InlineData("de", "Wurzel", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable), SpoVersioning] public partial class Sub : Doc { }")]
    [InlineData("hr", "korijenu", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable), SpoVersioning] public partial class Sub : Doc { }")]
    [InlineData("es", "raíz", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable), SpoVersioning] public partial class Sub : Doc { }")]
    [InlineData("de", "Elternkette", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Sub : Doc { [SpoField(1)] public int B { get; set; } }")]
    [InlineData("hr", "roditelja", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Sub : Doc { [SpoField(1)] public int B { get; set; } }")]
    [InlineData("es", "padres", "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Sub : Doc { [SpoField(1)] public int B { get; set; } }")]
    public void HierarchyMessagesAreTranslated(string culture, string expected, string derived) =>
        Assert.Contains(expected, MessageIn(culture, "using Frelis.SPO.Abstractions.Metadata;\n" + Parent + derived));

    private const string BaseUsings = "using Frelis.SPO.Abstractions.Metadata;\n";

    [Theory]
    [InlineData("de", "abstrakte", "[SpoBaseClass] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    [InlineData("hr", "apstraktna", "[SpoBaseClass] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    [InlineData("es", "abstracta", "[SpoBaseClass] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    [InlineData("de", "Tabelle", "[SpoBaseClass, SpoVersioning] public abstract partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    [InlineData("hr", "tablice", "[SpoBaseClass, SpoVersioning] public abstract partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    [InlineData("es", "tabla", "[SpoBaseClass, SpoVersioning] public abstract partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")]
    public void BaseClassMessagesAreTranslated(string culture, string expected, string source) =>
        Assert.Contains(expected, MessageIn(culture, BaseUsings + source));
}
