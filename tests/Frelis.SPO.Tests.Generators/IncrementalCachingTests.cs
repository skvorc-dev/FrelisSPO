using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class IncrementalCachingTests
{
    [Fact]
    public void AnUnchangedRegistryKeepsItsChecksCachedForAnUnrelatedSourceEdit()
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var entity = CSharpSyntaxTree.ParseText("""
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            [SpoEntity("01a2e628-c609-77c1-bc13-70194e212005")] public partial class Order : SPOBaseObject { }
            """, options);
        var compilation = GeneratorHarness.CreateCompilation(entity);
        const string text = "{\"version\":1,\"records\":[]}";
        var file = new InMemoryAdditionalText("spo-ids.json", text);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new SpoMetadataGenerator().AsSourceGenerator()],
            additionalTexts: [file], parseOptions: options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        Assert.Contains(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id == "SPO0194");

        driver = driver.ReplaceAdditionalText(file, new InMemoryAdditionalText("spo-ids.json", text));
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }", options)));

        var step = Assert.Single(driver.GetRunResult().Results[0].TrackedSteps[SpoMetadataGenerator.RegistryChecksTrackingName]);
        Assert.Equal(IncrementalStepRunReason.Cached, Assert.Single(step.Outputs).Reason);
    }

    [Theory]
    [InlineData("[SpoEntity(\"bad\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }")] // SPO0002
    [InlineData("[SpoEntity(\"bad\")] public partial class Customer { }")] // SPO0010 (a class on object): rejected before the fields are read
    public void InvalidEntityModelStaysEqualAfterUnrelatedChange(string source)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var entity = CSharpSyntaxTree.ParseText("using Frelis.SPO.Abstractions.Metadata;\n" + source, options);
        var compilation = GeneratorHarness.CreateCompilation(entity);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpoMetadataGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);

        var changed = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }", options));
        driver = driver.RunGenerators(changed);

        var step = driver.GetRunResult().Results[0].TrackedSteps["SpoEntities"];
        var reason = Assert.Single(Assert.Single(step).Outputs).Reason;
        Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, reason.ToString());
    }

    [Fact]
    public void EmissionStaysCachedWhenOnlyALocalFileChanges()
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var library = GeneratorHarness.NamedReferenceOf("Sales.Module", """
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Sales;
            [SpoEntity("66666666-6666-6666-6666-666666666666")]
            public partial class Invoice : SPOLiteObject<System.Guid> { }
            """);
        var entity = CSharpSyntaxTree.ParseText("""
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace App;
            [SpoEntity("77777777-7777-7777-7777-777777777777")]
            public partial class Order : SPOLiteObject<System.Guid> { }
            """, options);
        var compilation = GeneratorHarness.CreateCompilation("App", [library], [entity]);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpoMetadataGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Unrelated { }", options)));

        var result = driver.GetRunResult().Results[0];
        var referenced = Assert.Single(Assert.Single(result.TrackedSteps[SpoMetadataGenerator.ReferencedIdsTrackingName]).Outputs);
        Assert.Equal(IncrementalStepRunReason.Unchanged, referenced.Reason);
        var outputs = result.TrackedOutputSteps["SourceOutput"].SelectMany(s => s.Outputs).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o => Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, o.Reason.ToString()));
    }
}
