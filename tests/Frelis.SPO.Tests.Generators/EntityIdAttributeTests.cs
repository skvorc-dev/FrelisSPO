using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class EntityIdAttributeTests
{
    private const string Sources = """
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Lib;
        [SpoEntity("11111111-1111-1111-1111-111111111111")]
        public partial class PublicThing : SPOLiteObject<System.Guid> { }
        public static partial class Outer {
            [SpoEntity("22222222-2222-2222-2222-222222222222")]
            internal partial class InternalThing : SPOLiteObject<System.Guid> { }
        }
        """;

    [Fact]
    public void AttributeIsEmittedForPublicAndInternalEntity()
    {
        var run = GeneratorHarness.Run(Sources);
        var text = string.Join("\n", run.EntityIdTrees.Select(t => t.ToString()));
        Assert.Contains("SpoEntityIdAttribute(\"Lib.PublicThing\", \"11111111-1111-1111-1111-111111111111\")", text);
        Assert.Contains("SpoEntityIdAttribute(\"Lib.Outer.InternalThing\", \"22222222-2222-2222-2222-222222222222\")", text);
    }

    [Fact]
    public void AttributesSurviveInAMetadataOnlyReferenceImage()
    {
        var reference = GeneratorHarness.ReferenceOf(Sources);
        var consumer = GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText("class C {}")).AddReferences(reference);
        var assembly = (IAssemblySymbol)consumer.GetAssemblyOrModuleSymbol(reference)!;
        var pairs = assembly.GetAttributes()
            .Where(a => a.AttributeClass?.Name == "SpoEntityIdAttribute")
            .Select(a => ((string)a.ConstructorArguments[0].Value!, (string)a.ConstructorArguments[1].Value!))
            .ToList();
        Assert.Contains(("Lib.PublicThing", "11111111-1111-1111-1111-111111111111"), pairs);
        Assert.Contains(("Lib.Outer.InternalThing", "22222222-2222-2222-2222-222222222222"), pairs);
    }

    [Fact]
    public void AssemblyWithoutEntitiesGetsNoAttribute()
    {
        var run = GeneratorHarness.Run("class Plain {}");
        Assert.Empty(run.EntityIdTrees);
    }
}
