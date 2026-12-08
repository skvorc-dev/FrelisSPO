using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The errors of <c>[SpoNonPersistent]</c> classes (card P1.F5b.4, D-82): SPO0120 to SPO0123, each in four languages.</summary>
public sealed class NonPersistentDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    private static string Np(string attributes = "", string members = "") =>
        Usings + $"{attributes} [SpoNonPersistent] public partial class Draft : SPOLiteObject<System.Guid> {{ [SpoField(1)] public string Text {{ get => field; set => SetPropertyValue(nameof(Text), ref field, value); }} = \"\"; {members} }}";

    [Theory]
    [InlineData("[SpoSoftDelete]", "[SpoSoftDelete]")]
    [InlineData("[SpoVersioning]", "[SpoVersioning]")]
    [InlineData("[SpoBaseObject(IdColumn = \"x\")]", "[SpoBaseObject]")]
    [InlineData("[SpoCompanyOwned]", "[SpoCompanyOwned]")]
    [InlineData("[SpoIndex(\"Text\")]", "[SpoIndex]")]
    public void AStorageAttributeOnAClassIsReportedOnTheAttribute(string attribute, string label)
    {
        var source = Np(attribute);
        var run = GeneratorHarness.Run(source);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics.Where(d => d.Id == "SPO0120"));
        Assert.Contains("'Draft'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains(label, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void SpoMapInheritanceOnAClassIsReported()
    {
        var run = GeneratorHarness.Run(Np("[SpoMapInheritance(SpoInheritance.OwnTable)]"));

        Assert.Contains("SPO0120", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void ASequentialPropertyIsReported()
    {
        var run = GeneratorHarness.Run(Np(members: "[SpoField(2), SpoSequential] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics.Where(d => d.Id == "SPO0120"));
        Assert.Contains("Draft.Number", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("[SpoSequential]", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("SpoGdpr")]
    [InlineData("SpoPrivacy")]
    [InlineData("SpoDataSubject")]
    public void APrivacyAttributeOnAPropertyIsReported(string name)
    {
        // The step F16 attributes are matched by name (that step is not in this branch), so a stand-in with the same name is enough.
        var attribute = $"[System.AttributeUsage(System.AttributeTargets.Property)] public sealed class {name}Attribute : System.Attribute {{ }}\n";
        var run = GeneratorHarness.Run(Np(members: $"[SpoField(2), {name}] public string Owner {{ get => field; set => SetPropertyValue(nameof(Owner), ref field, value); }} = \"\";") + "\n" + attribute);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics.Where(d => d.Id == "SPO0120"));
        Assert.Contains("Draft.Owner", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains($"[{name}]", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AClassThatDerivesFromANonPersistentOneIsReported()
    {
        var run = GeneratorHarness.Run(Np() + "\n[SpoNonPersistent] public partial class Sub : Draft { }");

        Assert.Contains("SPO0121", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void ANonPersistentClassBelowAPersistentOneIsReported()
    {
        var run = GeneratorHarness.Run(Usings
            + $"[SpoEntity(\"{Id1}\")] public partial class Doc : SPOLiteObject<System.Guid> {{ [SpoField(1)] public string A {{ get => field; set => SetPropertyValue(nameof(A), ref field, value); }} = \"\"; }}\n"
            + "[SpoNonPersistent] public partial class Sub : Doc { }");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics.Where(d => d.Id == "SPO0121"));
        Assert.Contains("'Sub'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("'Doc'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void APersistentClassBelowANonPersistentOneIsReported()
    {
        var run = GeneratorHarness.Run(Np() + $"\n[SpoEntity(\"{Id2}\")] public partial class Sub : Draft {{ }}");

        Assert.Contains("SPO0121", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void APersistentReferenceToANonPersistentClassIsReported()
    {
        var run = GeneratorHarness.Run(Usings
            + "[SpoNonPersistent] public partial class Pick : SPOLiteObject<System.Guid> { [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = \"\"; }\n"
            + $"[SpoEntity(\"{Id1}\")] public partial class Doc : SPOLiteObject<System.Guid> {{ [SpoField(1), SpoAssociation(\"Doc-Pick\")] public partial Pick? Pick {{ get; set; }} }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics.Where(d => d.Id == "SPO0122"));
        Assert.Contains("'Doc.Pick'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("'Pick'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void APersistentCollectionOfANonPersistentClassIsReported()
    {
        var run = GeneratorHarness.Run(Usings
            + "[SpoNonPersistent] public partial class Pick : SPOLiteObject<System.Guid> { [SpoField(1), SpoAssociation(\"Doc-Picks\")] public partial Doc? Doc { get; set; } }\n"
            + $"[SpoEntity(\"{Id1}\")] public partial class Doc : SPOLiteObject<System.Guid> {{ [SpoAssociation(\"Doc-Picks\")] public partial SpoCollection<Pick> Picks {{ get; }} }}");

        Assert.Contains("SPO0122", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void ABothAttributesClassIsReportedOnce()
    {
        var run = GeneratorHarness.Run(Np($"[SpoEntity(\"{Id1}\")]"));

        Assert.Equal(["SPO0123"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("en", "SPO0120", "describes storage")]
    [InlineData("de", "SPO0120", "die Speicherung beschreibt")]
    [InlineData("es", "SPO0120", "describe el almacenamiento")]
    [InlineData("hr", "SPO0120", "opisuje pohranu")]
    [InlineData("en", "SPO0121", "cannot derive from one another")]
    [InlineData("de", "SPO0121", "nicht voneinander erben")]
    [InlineData("es", "SPO0121", "no pueden derivar una de otra")]
    [InlineData("hr", "SPO0121", "ne mogu nasljeđivati jedna drugu")]
    [InlineData("en", "SPO0122", "never stored")]
    [InlineData("de", "SPO0122", "nie gespeichert")]
    [InlineData("es", "SPO0122", "nunca se almacena")]
    [InlineData("hr", "SPO0122", "nikad ne pohranjuje")]
    [InlineData("en", "SPO0123", "one or the other")]
    [InlineData("de", "SPO0123", "das eine oder das andere")]
    [InlineData("es", "SPO0123", "una cosa o la otra")]
    [InlineData("hr", "SPO0123", "jedno ili drugo")]
    public void EveryMessageExistsInFourLanguages(string culture, string id, string expected)
    {
        var source = id switch
        {
            "SPO0120" => Np("[SpoSoftDelete]"),
            "SPO0121" => Np() + "\n[SpoNonPersistent] public partial class Sub : Draft { }",
            "SPO0122" => Usings + "[SpoNonPersistent] public partial class Pick : SPOLiteObject<System.Guid> { [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = \"\"; }\n"
                + $"[SpoEntity(\"{Id1}\")] public partial class Doc : SPOLiteObject<System.Guid> {{ [SpoField(1), SpoAssociation(\"Doc-Pick\")] public partial Pick? Pick {{ get; set; }} }}",
            _ => Np($"[SpoEntity(\"{Id1}\")]"),
        };
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var diagnostic = GeneratorHarness.Run(source).GeneratorDiagnostics.First(d => d.Id == id);
            Assert.Contains(expected, diagnostic.GetMessage());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
