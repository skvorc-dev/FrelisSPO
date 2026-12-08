using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>[SpoBaseClass] classes (card P1.F2b.1b, D-84): shared fields above the roots, generated row code, diagnostics.</summary>
public sealed class BaseClassGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string RootId = "3f2504e0-4f89-11d3-9a0c-0305e82c3701";
    private const string OtherId = "3f2504e0-4f89-11d3-9a0c-0305e82c3702";

    private const string TwoLevels = $@"
[SpoBaseClass] public abstract partial class AuditedBase : SPOBaseObject {{ [SpoField(900001)] public string? Notes {{ get => field; set => SetPropertyValue(nameof(Notes), ref field, value); }} }}
[SpoBaseClass] public abstract partial class OwnedBase : AuditedBase {{ [SpoField(900002)] public int OwnerRank {{ get => field; set => SetPropertyValue(nameof(OwnerRank), ref field, value); }} }}
[SpoEntity(""{RootId}"")] public partial class Order : OwnedBase {{ [SpoField(1)] public string Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} = """"; }}";

    private static string Tree(GeneratorRun run, string name) =>
        run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith(name + "_", StringComparison.Ordinal)).ToString();

    [Fact]
    public void ARootUnderTwoBaseClassLevelsGeneratesAndTheSlotsContinue()
    {
        var run = GeneratorHarness.Run(Usings + TwoLevels);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Empty(run.Output.GetDiagnostics().Where(d => d.Id is "CS0108" or "CS0114" or "CS0109"));
        // The full level has slots 1 to 8, so the first base class takes 9, the second 10 and the root 11.
        Assert.Contains("const int SpoSlotEnd = 13;", Tree(run, "AuditedBase"), StringComparison.Ordinal);
        Assert.Contains("const int SpoSlotEnd = 14;", Tree(run, "OwnedBase"), StringComparison.Ordinal);
        Assert.Contains("const int SpoSlotEnd = 15;", Tree(run, "Order"), StringComparison.Ordinal);
        Assert.Contains("ReadBase(reader);", Tree(run, "AuditedBase"), StringComparison.Ordinal);
        Assert.Contains("base.ReadOwn(reader);", Tree(run, "OwnedBase"), StringComparison.Ordinal);
        Assert.Contains("base.WriteOwn(writer, changedOnly);", Tree(run, "Order"), StringComparison.Ordinal);
        Assert.Contains("reader.GetInt32(13)", Tree(run, "OwnedBase"), StringComparison.Ordinal);
        Assert.Contains("reader.GetString(14)", Tree(run, "Order"), StringComparison.Ordinal);
        // A base class has no metadata, no key reader and no entity ID.
        Assert.DoesNotContain("SpoMetadata", Tree(run, "AuditedBase"), StringComparison.Ordinal);
        Assert.DoesNotContain("ReadKey", Tree(run, "AuditedBase"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRootsMetadataListsTheBaseClassFieldsAndIsStillARoot()
    {
        var run = GeneratorHarness.Run(Usings + TwoLevels);

        var order = Tree(run, "Order");
        foreach (var name in new[] { "\"Notes\"", "\"OwnerRank\"", "\"Number\"" })
            Assert.Contains(name, order, StringComparison.Ordinal);
        Assert.DoesNotContain("Hierarchy = ", order, StringComparison.Ordinal); // no persistent parent
        Assert.Contains("900001", order, StringComparison.Ordinal);
    }

    [Fact]
    public void ABaseClassInAnotherAssemblyContinuesTheSlotsAndClashesAreReported()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Shared", Usings
            + "[SpoBaseClass] public abstract partial class AuditedBase : SPOBaseObject { [SpoField(900001)] public string? Notes { get => field; set => SetPropertyValue(nameof(Notes), ref field, value); } }");

        var ok = GeneratorHarness.RunAs("App", [reference], Usings + $"[SpoEntity(\"{RootId}\")] public partial class Order : AuditedBase {{ [SpoField(1)] public string Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} = \"\"; }}");
        Assert.Empty(ok.GeneratorDiagnostics);
        Assert.Empty(ok.CompilationErrors);
        Assert.Contains("reader.GetString(13)", Tree(ok, "Order"), StringComparison.Ordinal);

        var clash = GeneratorHarness.RunAs("App", [reference], Usings + $"[SpoEntity(\"{RootId}\")] public partial class Order : AuditedBase {{ [SpoField(900001)] public string Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} = \"\"; }}");
        var diagnostic = Assert.Single(clash.GeneratorDiagnostics);
        Assert.Equal("SPO0080", diagnostic.Id);
        Assert.Contains("AuditedBase", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ADerivedClassBelowARootWithBaseClassesChainsThroughAllOfThem()
    {
        var run = GeneratorHarness.Run(Usings + TwoLevels
            + $"\n[SpoEntity(\"{OtherId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class RushOrder : Order {{ [SpoField(2)] public int Days {{ get => field; set => SetPropertyValue(nameof(Days), ref field, value); }} }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("reader.GetInt32(15)", Tree(run, "RushOrder"), StringComparison.Ordinal);
        Assert.Contains("SpoInheritance.OwnTable", Tree(run, "RushOrder"), StringComparison.Ordinal);
    }

    [Fact]
    public void AHookOverriddenInABaseClassIsInTheRootsMask()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoBaseClass] public abstract partial class AuditedBase : SPOBaseObject {{ protected override void OnSaved() {{ }} }}
[SpoEntity(""{RootId}"")] public partial class Order : AuditedBase {{ }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("Hooks = (", Tree(run, "Order"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public partial class B : SPOBaseObject { }")] // not abstract
    [InlineData("public abstract partial class B<T> : SPOBaseObject { }")] // generic
    public void ABaseClassMustBeAbstractAndNotGeneric(string declaration)
    {
        var run = GeneratorHarness.Run(Usings + "[SpoBaseClass] " + declaration);

        Assert.Equal(["SPO0082"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("[SpoEntity(\"" + OtherId + "\")]", "[SpoEntity]")]
    [InlineData("[SpoSoftDelete(false)]", "[SpoSoftDelete]")]
    [InlineData("[SpoVersioning]", "[SpoVersioning]")]
    [InlineData("[SpoMapInheritance(SpoInheritance.OwnTable)]", "[SpoMapInheritance]")]
    public void ABaseClassCarriesNoEntityAttributeOrSetting(string attribute, string label)
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoBaseClass, {attribute.Trim('[', ']')}] public abstract partial class B : SPOBaseObject {{ }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0083");
        Assert.Contains(label, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ABaseClassCarriesNoAssociationField()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{RootId}"")] public partial class Target : SPOBaseObject {{ }}
[SpoBaseClass] public abstract partial class B : SPOBaseObject {{ [SpoField(1), SpoAssociation(""B-Target"")] public partial Target? Link {{ get; set; }} }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0083");
        Assert.Contains("Link", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ABaseClassCannotDeriveFromAnEntity()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{RootId}"")] public abstract partial class Root : SPOBaseObject {{ }}
[SpoBaseClass] public abstract partial class B : Root {{ }}");

        Assert.Contains("SPO0084", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void AFieldNumberBelow1000UnderAFrankenSpoOwnedClassIsAWarningAndTheClassStillGenerates()
    {
        var owned = GeneratorHarness.NamedReferenceOf("Frelis.SPO.Fake", Usings + $"[SpoEntity(\"{RootId}\")] public abstract partial class Party : SPOBaseObject {{ [SpoField(1)] public string Name {{ get => field; set => SetPropertyValue(nameof(Name), ref field, value); }} = \"\"; }}");

        var low = GeneratorHarness.RunAs("App", [owned], Usings + $"[SpoEntity(\"{OtherId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Customer : Party {{ [SpoField(2)] public int Rank {{ get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }} }}");
        var warning = Assert.Single(low.GeneratorDiagnostics);
        Assert.Equal(("SPO0085", DiagnosticSeverity.Warning), (warning.Id, warning.Severity));
        Assert.Contains("'Rank'", warning.GetMessage(), StringComparison.Ordinal);
        Assert.Single(low.GeneratedTrees.Where(t => Path.GetFileName(t.FilePath).StartsWith("Customer_", StringComparison.Ordinal)));

        var fine = GeneratorHarness.RunAs("App", [owned], Usings + $"[SpoEntity(\"{OtherId}\"), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class Customer : Party {{ [SpoField(1000)] public int Rank {{ get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }} }}");
        Assert.Empty(fine.GeneratorDiagnostics);
    }

    [Fact]
    public void AModelWithoutBaseClassesGeneratesNothingExtra()
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{RootId}\")] public partial class Plain : SPOBaseObject {{ }}");

        Assert.Single(run.GeneratedTrees);
        Assert.DoesNotContain(run.AllGeneratedTrees, t => t.FilePath.Contains("SpoBaseClass", StringComparison.Ordinal));
    }
}
