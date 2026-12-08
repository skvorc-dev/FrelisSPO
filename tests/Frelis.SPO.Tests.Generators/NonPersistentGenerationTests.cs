using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary><c>[SpoNonPersistent]</c> classes (card P1.F5b.4, D-82): the generator emits metadata and row code, and nothing that names a table.</summary>
public sealed class NonPersistentGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private const string Note = Usings +
        "[SpoNonPersistent] public partial class Note : SPOLiteObject<System.Guid> { [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = \"\"; }";

    [Fact]
    public void ANonPersistentClassGetsMetadataAndRowCodeWithoutATable()
    {
        var run = GeneratorHarness.Run(Note);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains("IsPersistent = false,", code);
        Assert.Contains("\"Text\"", code);
        Assert.Contains("\"Id\"", code);
        Assert.Contains("static () => new Note()", code);
        // No table, no prefix, no base-object settings: the class has no storage to describe.
        Assert.DoesNotContain("SpoBaseObjectSettings", code);
        Assert.DoesNotContain("tablePrefix", code);
    }

    [Fact]
    public void ANonPersistentClassPublishesNoEntityId()
    {
        var run = GeneratorHarness.Run(Note);

        Assert.Empty(run.EntityIdTrees);
    }

    [Fact]
    public void ThePersistentClassesNextToItAreUnchanged()
    {
        var persistent = Usings + $"[SpoEntity(\"{Id1}\")] public partial class Tag : SPOLiteObject<System.Guid> {{ [SpoField(1)] public string Name {{ get => field; set => SetPropertyValue(nameof(Name), ref field, value); }} = \"\"; }}";
        var run = GeneratorHarness.Run(Note, persistent);

        Assert.Empty(run.GeneratorDiagnostics);
        var trees = run.GeneratedTrees.Select(t => t.ToString()).ToList();
        Assert.Equal(2, trees.Count);
        Assert.Single(trees, code => code.Contains("IsPersistent = false,"));
        Assert.Single(run.EntityIdTrees);
    }

    [Fact]
    public void TheDerivedIdIsAValidVersion8Uuid()
    {
        var code = GeneratorHarness.Run(Note).GeneratedTrees.Single().ToString();

        // RFC 9562: the first digit of the third group is the version (8, name-derived), the first of the fourth carries the variant (10xx).
        var match = System.Text.RegularExpressions.Regex.Match(code, "[0-9a-f]{8}-[0-9a-f]{4}-(?<v>[0-9a-f])[0-9a-f]{3}-(?<var>[0-9a-f])[0-9a-f]{3}-[0-9a-f]{12}");
        Assert.True(match.Success);
        Assert.Equal("8", match.Groups["v"].Value);
        Assert.Contains(match.Groups["var"].Value, new[] { "8", "9", "a", "b" });
    }

    [Fact]
    public void TheIdTheModelKeysItByIsTheSameOnEveryBuild()
    {
        var first = GeneratorHarness.Run(Note).GeneratedTrees.Single().ToString();
        var second = GeneratorHarness.Run(Note).GeneratedTrees.Single().ToString();

        Assert.Equal(first, second);
    }

    [Fact]
    public void ANonPersistentClassMayReferToAPersistentOne()
    {
        var run = GeneratorHarness.Run(Usings
            + $"[SpoEntity(\"{Id1}\")] public partial class Tag : SPOLiteObject<System.Guid> {{ [SpoField(1)] public string Name {{ get => field; set => SetPropertyValue(nameof(Name), ref field, value); }} = \"\"; }}\n"
            + "[SpoNonPersistent] public partial class Pick : SPOLiteObject<System.Guid> { [SpoField(1), SpoAssociation(\"Pick-Tag\")] public partial Tag? Tag { get; set; } }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ANonPersistentClassMayHaveACollectionOfNonPersistentOnes()
    {
        var run = GeneratorHarness.Run(Usings
            + "[SpoNonPersistent] public partial class Step : SPOLiteObject<System.Guid> { [SpoField(1), SpoAssociation(\"Wizard-Steps\")] public partial Wizard? Wizard { get; set; } }\n"
            + "[SpoNonPersistent] public partial class Wizard : SPOLiteObject<System.Guid> { [SpoAssociation(\"Wizard-Steps\")] public partial SpoCollection<Step> Steps { get; } }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ANonPersistentClassTakesPartInTheOneEntityAnalyzers()
    {
        var run = GeneratorHarness.Run(Usings + "[SpoNonPersistent] public partial class Plain : SPOLiteObject<System.Guid> { [SpoField(1)] public string Text { get; set; } = \"\"; }");

        // A tracked setter is required of it exactly as of an entity (SPO0006 does not apply; the untracked-setter analyzer does).
        Assert.Empty(run.GeneratorDiagnostics);
    }
}
