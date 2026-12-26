using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary><c>[SpoSecurityRelevant]</c> in the generator (card P1.F10.10): the flag in the metadata, set for a marked class and the classes derived from it.</summary>
public sealed class SecurityRelevantGeneratorTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";

    [Fact]
    public void TheMetadataOfAMarkedClassSaysSoAndAnUnmarkedOneDoesNot()
    {
        var run = GeneratorHarness.Run(Usings
            + "[SpoSecurityRelevant] [SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3321\")] public partial class Role : SPOBaseObject { [SpoField(1)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); } }\n"
            + "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3322\")] public partial class Note : SPOBaseObject { [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("SecurityRelevant = true,", Generated(run, "Role"), StringComparison.Ordinal);
        Assert.DoesNotContain("SecurityRelevant", Generated(run, "Note"), StringComparison.Ordinal);
    }

    [Fact]
    public void AClassDerivedFromAMarkedClassIsMarkedAsWell()
    {
        var run = GeneratorHarness.Run(Usings
            + "[SpoSecurityRelevant] [SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3321\")] public partial class Role : SPOBaseObject { [SpoField(1)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); } }\n"
            + "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3323\"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class Special : Role { [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }");

        Assert.Empty(run.CompilationErrors);
        Assert.Contains("SecurityRelevant = true,", Generated(run, "Special"), StringComparison.Ordinal);
    }

    private static string Generated(GeneratorRun run, string type) =>
        run.GeneratedTrees.Single(t => t.FilePath.Contains(type, StringComparison.Ordinal)).ToString();
}
