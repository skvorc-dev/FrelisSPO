using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The generated slot copy a nested ObjectSpace makes its copies with (card P1.F5b.1, D-82).</summary>
public sealed class CopyOwnGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3901";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3902";

    private static string TreeOf(GeneratorRun run, string name) =>
        run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith(name + "_", StringComparison.Ordinal)).ToString();

    private static GeneratorRun Compiled(string source)
    {
        var run = GeneratorHarness.Run(Usings + source);
        Assert.Empty(run.GeneratorDiagnostics.Select(d => d.ToString()));
        Assert.Empty(run.CompilationErrors.Select(d => d.ToString()));
        return run;
    }

    [Fact]
    public void EveryPropertyStyleIsCopiedBehindAGrantedCheckAndTheBaseFirst()
    {
        var code = TreeOf(Compiled($$"""
            [SpoEntity("{{Id1}}")] public partial class Item : SPOBaseObject
            {
                private string code = "";
                [SpoField(5)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
                [SpoField(1)] public string Code { get => code; set => SetPropertyValue(nameof(Code), ref code, value); }
                [SpoField(2)] public int? Count { get => GetPropertyValue<int?>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }
                [SpoField(3)] public decimal Price { get; set => SetPropertyValue(ref field, value); }
            }
            """), "Item");

        Assert.Contains("protected override void CopyOwn(global::Frelis.SPO.Abstractions.Entities.SPOLiteObject source)", code);
        Assert.True(code.IndexOf("base.CopyOwn(source);", StringComparison.Ordinal) < code.IndexOf("SpoCanCopy(source, 15)", StringComparison.Ordinal));
        Assert.Contains("var copyOf = (Item)source;", code);
        Assert.Contains("if (SpoCanCopy(source, 15)) this.Name = copyOf.Name;", code);
        Assert.Contains("if (SpoCanCopy(source, 12)) this.code = copyOf.code;", code);
        Assert.Contains("if (SpoCanCopy(source, 13)) this.Count = copyOf.Count;", code);
        Assert.Contains("if (SpoCanCopy(source, 14)) this.Price = copyOf.Price;", code);
    }

    [Fact]
    public void AReferenceIsCopiedAsItsKeyAndACollectionNotAtAll()
    {
        var run = Compiled($$"""
            [SpoEntity("{{Id1}}")] public partial class Owner : SPOLiteObject<System.Guid>
            {
                [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
                [SpoAssociation("Pet-Owner")] public partial SpoCollection<Pet> Pets { get; }
            }
            [SpoEntity("{{Id2}}")] public partial class Pet : SPOLiteObject<System.Guid>
            {
                [SpoField(1), SpoAssociation("Pet-Owner")] public partial Owner? Owner { get; set; }
            }
            """);
        var pet = TreeOf(run, "Pet");
        var owner = TreeOf(run, "Owner");

        Assert.Contains("SpoCopyReference(ref __spoRef_Owner, in copyOf.__spoRef_Owner);", pet);
        Assert.DoesNotContain("__spoNav_Pets", owner[owner.IndexOf("CopyOwn", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void AValueTypeIsCopiedAsOneSlotRange()
    {
        var code = TreeOf(Compiled($$"""
            [SpoValueType] public readonly record struct Address([property: SpoField(1), SpoMaxLength(60)] string Street, [property: SpoField(2), SpoMaxLength(40)] string City);
            [SpoEntity("{{Id1}}")] public partial class Customer : SPOLiteObject<System.Guid>
            {
                [SpoField(1)] public Address ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
            }
            """), "Customer");

        Assert.Contains("if (SpoCanCopy(source, 1)) this.ShipTo = copyOf.ShipTo;", code);
    }

    [Fact]
    public void AClassBelowAPersistentParentChainsToTheParentsCopyAndASealedClassCompiles()
    {
        var run = Compiled($$"""
            [SpoEntity("{{Id1}}")] public partial class Parent : SPOBaseObject { [SpoField(1)] public int A { get => field; set => SetPropertyValue(nameof(A), ref field, value); } }
            [SpoEntity("{{Id2}}"), SpoMapInheritance(SpoInheritance.ParentTable)] public sealed partial class Child : Parent { [SpoField(2)] public int B { get => field; set => SetPropertyValue(nameof(B), ref field, value); } }
            """);

        Assert.Contains("base.CopyOwn(source);", TreeOf(run, "Child"));
        Assert.Contains("this.B = copyOf.B;", TreeOf(run, "Child"));
    }

    [Fact]
    public void AClassWithoutOwnFieldsStillOverridesCopyOwn()
    {
        var code = TreeOf(Compiled($$"""
            [SpoEntity("{{Id1}}")] public partial class Empty : SPOLiteObject<int> { }
            """), "Empty");

        Assert.Contains("protected override void CopyOwn(", code);
        Assert.DoesNotContain("copyOf", code);
    }

    [Fact]
    public void CopyOwnIsAGeneratedMemberNameAnEntityMayNotDeclare()
    {
        var run = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id1}}")] public partial class Item : SPOLiteObject<int> { protected void CopyOwn() { } }
            """);

        Assert.Contains(run.GeneratorDiagnostics, d => d.Id == "SPO0013");
    }
}
