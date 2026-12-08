using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>Declaring a hierarchy (card P1.F2b.1, D-84): slots, row code and metadata of classes below a persistent parent.</summary>
public sealed class HierarchyGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string DocId = "3f2504e0-4f89-11d3-9a0c-0305e82c3501";
    private const string NoteId = "3f2504e0-4f89-11d3-9a0c-0305e82c3502";
    private const string PartialId = "3f2504e0-4f89-11d3-9a0c-0305e82c3503";

    // Document (root, abstract) -> CreditNote (own table) -> PartialCredit (parent table, so the credit note's table).
    private const string Hierarchy = $@"
[SpoEntity(""{DocId}"")] public abstract partial class Document : SPOBaseObject {{ [SpoField(1)] public string Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} = """"; }}
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable), SpoTypeName(""Credit note"")] public partial class CreditNote : Document {{ [SpoField(3)] public string Reason {{ get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }} = """"; }}
[SpoEntity(""{PartialId}""), SpoMapInheritance(SpoInheritance.ParentTable)] public sealed partial class PartialCredit : CreditNote {{ [SpoField(4)] public decimal Share {{ get => field; set => SetPropertyValue(nameof(Share), ref field, value); }} }}";

    private static string TreeOf(GeneratorRun run, string name) =>
        run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith(name + "_", StringComparison.Ordinal)).ToString();

    [Fact]
    public void ARootsTypeNameIsCarriedInItsMetadata()
    {
        var run = GeneratorHarness.Run(Usings + Hierarchy.Replace("[SpoEntity(\"" + DocId + "\")]", "[SpoEntity(\"" + DocId + "\"), SpoTypeName(\"Business document\")]", StringComparison.Ordinal));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("TypeName = \"Business document\",", TreeOf(run, "Document"), StringComparison.Ordinal);
        Assert.DoesNotContain("TypeName = \"Business", TreeOf(run, "CreditNote"), StringComparison.Ordinal);
    }

    [Fact]
    public void AThreeLevelMixedHierarchyGeneratesAndCompiles()
    {
        var run = GeneratorHarness.Run(Usings + Hierarchy);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        // The real build treats warnings as errors: a hidden member without `new` (CS0108, CS0114) would break it.
        Assert.Empty(run.Output.GetDiagnostics().Where(d => d.Id is "CS0108" or "CS0114" or "CS0109"));
        Assert.Equal(3, run.GeneratedTrees.Length);
    }

    [Fact]
    public void TheSlotsContinueDownTheChainAndEachLevelChainsItsRowCode()
    {
        var run = GeneratorHarness.Run(Usings + Hierarchy);

        var root = TreeOf(run, "Document");
        var middle = TreeOf(run, "CreditNote");
        var leaf = TreeOf(run, "PartialCredit");
        // The full level has slots 1 to 8 (system fields), so the root's own field takes 9.
        Assert.Contains("const int SpoSlotEnd = 13;", root, StringComparison.Ordinal);
        Assert.Contains("const int SpoSlotEnd = 14;", middle, StringComparison.Ordinal);
        Assert.Contains("const int SpoSlotEnd = 15;", leaf, StringComparison.Ordinal);
        Assert.Contains("ReadBase(reader);", root, StringComparison.Ordinal);
        Assert.DoesNotContain("base.ReadOwn", root, StringComparison.Ordinal);
        Assert.Contains("override void ReadOwn", middle, StringComparison.Ordinal);
        Assert.Contains("base.ReadOwn(reader);", middle, StringComparison.Ordinal);
        Assert.Contains("base.WriteOwn(writer, changedOnly);", leaf, StringComparison.Ordinal);
        // A level reads and writes only its own slot: the reason at 10, the share at 11.
        Assert.Contains("reader.GetString(13)", middle, StringComparison.Ordinal);
        Assert.DoesNotContain("reader.GetString(12)", middle, StringComparison.Ordinal);
        Assert.Contains("reader.GetDecimal(14)", leaf, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHierarchyMetadataNamesRootParentTableAndTheParentsFields()
    {
        var run = GeneratorHarness.Run(Usings + Hierarchy);

        var leaf = TreeOf(run, "PartialCredit");
        Assert.Contains($"new global::System.Guid(\"{DocId}\")", leaf, StringComparison.Ordinal); // the root
        Assert.Contains("SpoInheritance.ParentTable", leaf, StringComparison.Ordinal);
        // A ParentTable class lives in the table of the nearest ancestor that has one: the credit note's own table.
        Assert.Contains($"EntityId(new global::System.Guid(\"{NoteId}\")), 14, new int[]", leaf, StringComparison.Ordinal);
        var middle = TreeOf(run, "CreditNote");
        Assert.Contains("SpoInheritance.OwnTable", middle, StringComparison.Ordinal);
        Assert.Contains("\"Credit note\"", middle, StringComparison.Ordinal);
        Assert.DoesNotContain("Hierarchy = ", TreeOf(run, "Document"), StringComparison.Ordinal); // a root has none
    }

    [Fact]
    public void ADerivedClassHasTheParentsPropertiesInItsMetadataAndAbstractRootsCannotBeCreated()
    {
        var run = GeneratorHarness.Run(Usings + Hierarchy);

        var leaf = TreeOf(run, "PartialCredit");
        foreach (var name in new[] { "\"Number\"", "\"Reason\"", "\"Share\"" })
            Assert.Contains(name, leaf, StringComparison.Ordinal);
        Assert.Contains("static () => new PartialCredit()", leaf, StringComparison.Ordinal);
        Assert.DoesNotContain("static () => new Document()", TreeOf(run, "Document"), StringComparison.Ordinal);
    }

    [Fact]
    public void AParentInAnotherAssemblyContinuesTheSlotsAndItsFieldNumbersAreChecked()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Parents", Usings + $@"
[SpoEntity(""{DocId}"")] public abstract partial class Document : SPOBaseObject {{ [SpoField(1)] public string Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }} = """"; }}");

        var ok = GeneratorHarness.RunAs("Children", [reference], Usings + $@"
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class CreditNote : Document {{ [SpoField(3)] public string Reason {{ get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }} = """"; }}");
        Assert.Empty(ok.GeneratorDiagnostics);
        Assert.Empty(ok.CompilationErrors);
        Assert.Contains("reader.GetString(13)", ok.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith("CreditNote_", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);

        var clash = GeneratorHarness.RunAs("Children", [reference], Usings + $@"
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class CreditNote : Document {{ [SpoField(1)] public string Reason {{ get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }} = """"; }}");
        var diagnostic = Assert.Single(clash.GeneratorDiagnostics);
        Assert.Equal("SPO0080", diagnostic.Id);
        Assert.Contains("Document", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    private const string CustomerId = "3f2504e0-4f89-11d3-9a0c-0305e82c3504";

    // A customer with a collection of documents; the root holds the reference, a derived class has a reference typed to a derived class.
    private const string Associated = $@"
[SpoEntity(""{CustomerId}"")] public partial class Customer : SPOBaseObject {{ [SpoAssociation(""Document-Customer"")] public partial SpoCollection<Document> Documents {{ get; }} }}
[SpoEntity(""{DocId}"")] public abstract partial class Document : SPOBaseObject {{ [SpoField(1), SpoAssociation(""Document-Customer"")] public partial Customer? Customer {{ get; set; }} }}
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class CreditNote : Document {{ [SpoField(3), SpoAssociation(""CreditNote-Original"")] public partial PartialCredit? Original {{ get; set; }} }}
[SpoEntity(""{PartialId}""), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class PartialCredit : CreditNote {{ [SpoField(4)] public decimal Share {{ get => field; set => SetPropertyValue(nameof(Share), ref field, value); }} [SpoAssociation(""CreditNote-Original"")] public partial SpoCollection<CreditNote> Corrections {{ get; }} }}";

    [Fact]
    public void AParentsAssociationsAreTheDerivedClassesTooAndReuseTheParentsMetadata()
    {
        var run = GeneratorHarness.Run(Usings + Associated);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var note = TreeOf(run, "CreditNote");
        // The parent's reference: its own metadata entry (the storage is the parent's), and its ends ahead of the class's own.
        Assert.Contains("Document.SpoMetadata.Properties, static p => p.Number == 1)", note, StringComparison.Ordinal);
        Assert.Contains(".SpoMetadata.Associations, new ", note, StringComparison.Ordinal);
        // The storage of a reference is declared once, on the class that declares it.
        Assert.DoesNotContain("__spoRef_Customer;", note, StringComparison.Ordinal);
        Assert.Contains("__spoRef_Original;", note, StringComparison.Ordinal);
    }

    [Fact]
    public void AParentsReferenceInAnotherAssemblyIsCarriedAndItsFieldNumbersMatch()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Parents", Usings + $@"
[SpoEntity(""{CustomerId}"")] public partial class Customer : SPOBaseObject {{ [SpoField(1)] public string Name {{ get => field; set => SetPropertyValue(nameof(Name), ref field, value); }} = """"; }}
[SpoEntity(""{DocId}"")] public abstract partial class Document : SPOBaseObject {{ [SpoField(1), SpoAssociation(""Document-Customer"")] public partial Customer? Customer {{ get; set; }} }}");

        var run = GeneratorHarness.RunAs("Children", [reference], Usings + $@"
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class CreditNote : Document {{ [SpoField(3)] public string Reason {{ get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }} = """"; }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var note = run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith("CreditNote_", StringComparison.Ordinal)).ToString();
        Assert.Contains("Document.SpoMetadata.Properties, static p => p.Number == 1)", note, StringComparison.Ordinal);
        Assert.Contains("new int[] { 1, ", note, StringComparison.Ordinal); // the parent's field numbers name the reference
    }

    [Fact]
    public void AHookOverriddenOnlyInAParentOfAnotherAssemblyIsInTheDerivedMask()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Parents", Usings + $@"
using Frelis.SPO.Abstractions.Entities;
[SpoEntity(""{DocId}"")] public abstract partial class Document : SPOBaseObject {{ protected override void OnSaved() {{ }} }}");

        var run = GeneratorHarness.RunAs("Children", [reference], Usings + $@"
[SpoEntity(""{NoteId}""), SpoMapInheritance(SpoInheritance.OwnTable)] public partial class CreditNote : Document {{ }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("Hooks = (", run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith("CreditNote_", StringComparison.Ordinal)).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AModelWithoutADerivedClassGeneratesTheSameRowCodeAsBefore()
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{DocId}\")] public partial class Plain : SPOBaseObject {{ [SpoField(1)] public string Name {{ get => field; set => SetPropertyValue(nameof(Name), ref field, value); }} = \"\"; }}");

        var text = run.GeneratedTrees.Single().ToString();
        Assert.Contains("ReadBase(reader);", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Hierarchy", text, StringComparison.Ordinal);
        Assert.DoesNotContain("base.ReadOwn", text, StringComparison.Ordinal);
        Assert.Contains("protected const int SpoSlotEnd = 13;", text, StringComparison.Ordinal);
    }
}
