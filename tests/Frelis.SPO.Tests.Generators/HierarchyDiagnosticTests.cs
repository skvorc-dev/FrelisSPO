using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The diagnostics of declaring a hierarchy (card P1.F2b.1, D-84).</summary>
public sealed class HierarchyDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string RootId = "3f2504e0-4f89-11d3-9a0c-0305e82c3601";
    private const string ChildId = "3f2504e0-4f89-11d3-9a0c-0305e82c3602";

    private static string Root(string body = "") => $"[SpoEntity(\"{RootId}\")] public partial class Root : SPOBaseObject {{ [SpoField(1)] public int A {{ get => field; set => SetPropertyValue(nameof(A), ref field, value); }} {body} }}\n";

    [Fact]
    public void ADerivedClassWithoutAMappingModeIsReportedAndNothingIsGeneratedForIt()
    {
        var run = GeneratorHarness.Run(Usings + Root() + $"[SpoEntity(\"{ChildId}\")] public partial class Child : Root {{ }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0078", diagnostic.Id);
        Assert.Single(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("SpoSoftDelete(false)", "[SpoSoftDelete]")]
    [InlineData("SpoVersioning", "[SpoVersioning]")]
    [InlineData("SpoBaseObject(IdColumn = \"x\")", "[SpoBaseObject]")]
    [InlineData("SpoCompanyOwned", "[SpoCompanyOwned]")]
    public void SoftDeleteVersioningAndBaseObjectSettingsBelongToTheRoot(string attribute, string label)
    {
        var run = GeneratorHarness.Run(Usings + Root() + $"[SpoEntity(\"{ChildId}\"), SpoMapInheritance(SpoInheritance.OwnTable), {attribute}] public partial class Child : Root {{ }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0079", diagnostic.Id);
        Assert.Contains(label, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryClassOfACompanyOwnedRootIsCompanyOwnedAndMayReferToCompanyOwnedClasses()
    {
        // Card P1.F2b.10: the root decides for its hierarchy; a derived class's reference to a company-owned class is not SPO0069.
        const string grandChildId = "3f2504e0-4f89-11d3-9a0c-0305e82c3603";
        var run = GeneratorHarness.Run(Usings
            + $"[SpoCompanyOwned, SpoEntity(\"{RootId}\")] public partial class Root : SPOBaseObject {{ [SpoField(1)] public int A {{ get => field; set => SetPropertyValue(nameof(A), ref field, value); }} }}\n"
            + $"[SpoCompanyOwned, SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3604\")] public partial class Other : SPOBaseObject {{ [SpoAssociation(\"Other-Children\")] public partial SpoCollection<Child> Children {{ get; }} }}\n"
            + $"[SpoEntity(\"{ChildId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Child : Root {{ [SpoField(2), SpoAssociation(\"Other-Children\")] public partial Other? Other {{ get; set; }} }}\n"
            + $"[SpoEntity(\"{grandChildId}\"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class GrandChild : Child {{ }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        foreach (var type in new[] { "Root", "Child", "GrandChild" })
            Assert.Contains("CompanyOwned = true,", run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith(type + "_", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldNumberOfTheParentChainClashesInOneCompilation()
    {
        var run = GeneratorHarness.Run(Usings + Root() + $"[SpoEntity(\"{ChildId}\"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class Child : Root {{ [SpoField(1)] public int B {{ get => field; set => SetPropertyValue(nameof(B), ref field, value); }} }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0080", diagnostic.Id);
        Assert.Contains("'B'", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("Root", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAbstractRootWithADerivedClassInTheCompilationIsNotWarnedAbout()
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{RootId}\")] public abstract partial class Root : SPOBaseObject {{ }}\n"
            + $"[SpoEntity(\"{ChildId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Child : Root {{ }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ADerivedClassKeepsTheLevelAndTheKeyTypeOfItsRoot()
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{RootId}\")] public partial class Root : SPOLiteObject<string> {{ }}\n"
            + $"[SpoEntity(\"{ChildId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Child : Root {{ }}");

        Assert.Empty(run.GeneratorDiagnostics);
        var text = run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith("Child_", StringComparison.Ordinal)).ToString();
        Assert.Contains("const int SpoSlotEnd = 1;", text, StringComparison.Ordinal); // a lite level has Id at slot 0 only
    }

    [Fact]
    public void AClassBetweenAnEntityAndAFrameworkLevelThatIsNotAnEntityStaysUnsupported() =>
        Assert.Equal(["SPO0010"], GeneratorHarness.Run(Usings + $"public abstract class Middle : SPOBaseObject {{ }}\n[SpoEntity(\"{RootId}\")] public partial class Item : Middle {{ }}").GeneratorDiagnosticIds);
}
